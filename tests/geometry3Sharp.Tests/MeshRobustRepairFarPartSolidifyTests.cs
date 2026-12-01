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

        // review B2 of #1987: an open hemisphere bowl (radius 1, the triangles below z = 0 removed) and a closed unit cube at x = 10
        internal static DMesh3 BowlAndCube()
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            foreach (int t in m.TriangleIndices().ToList())
                if (m.GetTriCentroid(t).z < 0)
                    m.RemoveTriangle(t, true, false);
            new MeshEditor(m).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(10, 0, 0), 0.5));
            return m;
        }

        // review B1 of #1987: an open rod (17.3 x 1 x 1 half extents, along (1,1,1)) and a closed cube of half size h beside the corner of the rod's
        // box (0.3 beyond its max x, at its min y and z): the cube lies in the rod's padded box, but about 25 from its surface
        internal static DMesh3 RodAndCube(double h)
        {
            DMesh3 rod = new TrivialBox3Generator { Box = new Box3d(new Vector3d(10, 10, 10), new Vector3d(17.3, 1, 1)), NoSharedVertices = false }.Generate().MakeDMesh();
            MeshTransforms.Rotate(rod, new Vector3d(10, 10, 10), new Quaterniond(Vector3d.AxisX, new Vector3d(1, 1, 1).Normalized));
            rod.RemoveTriangle(3, true, false);
            AxisAlignedBox3d b = rod.CachedBounds;
            new MeshEditor(rod).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(b.Max.x + 0.3 + h, b.Min.y + h, b.Min.z + h), h));
            return rod;
        }

        // (the guards of the repair as a whole: without the per-cluster repair of #1930, which repairs these scenes part by part,
        // MeshRobustRepairClusterRepairTests)
        internal static MeshRobustRepair Rr(DMesh3 m, int resolution) =>
            new MeshRobustRepair(m) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = resolution, NoClusterRepair = true };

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

        // the parts' own volumes, each component of the result against its nearest input part (by box centre)
        // each component of the result against the part whose centre is nearest (an open part's signed volume depends on the origin: the closed volumes are given)
        void AssertPartsKept(DMesh3 result, (Vector3d centre, double volume)[] parts, double tolerance)
        {
            ResultChecks.AssertClosed(result);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(result));
            DMesh3[] outs = MeshConnectedComponents.Separate(result);
            Assert.Equal(parts.Length, outs.Length);
            var seen = new HashSet<int>();
            foreach (DMesh3 r in outs) {
                int own = Enumerable.Range(0, parts.Length).OrderBy(i => parts[i].centre.Distance(r.CachedBounds.Center)).First();
                Assert.True(seen.Add(own), "two components at one part");
                double vr = ResultChecks.Volume(r), vo = parts[own].volume;
                o.WriteLine($"part {vo:R}: result {vr:R}");
                Assert.InRange(vr, (1 - tolerance) * vo, (1 + tolerance) * vo);
            }
        }

        [Theory]
        [InlineData(0.6)]
        [InlineData(0.3)]
        public void RodAndCubeInItsBox_SolidifyKept(double h)
        {
            // review B1 of #1987: the boxes meet, the surfaces do not (about 25 apart); master's correct solidify result is kept
            DMesh3 scene = RodAndCube(h);
            var rr = new MeshRobustRepair(new DMesh3(scene)) { RepairF = x => new DMesh3(x), ExactResolve = false };
            Assert.True(rr.Apply());
            Assert.Equal("", rr.ResultReason);
            Assert.True(rr.UsedSolidify);
            AxisAlignedBox3d cube = MeshConnectedComponents.Separate(scene).OrderBy(c => c.CachedBounds.DiagonalLength).First().CachedBounds;
            AssertPartsKept(rr.Mesh, new[] { (new Vector3d(10, 10, 10), 8 * 17.3), (cube.Center, 8 * h * h * h) }, 0.01);
        }

        [Fact]
        public void BowlAndCube_SolidifyKept_NoThinShell()
        {
            // review B2 of #1987: the bowl's volume is not defined by its open surface (the cone closure moves it by more than itself); master's
            // solidify (the half ball) is kept, not refused for the wrap's thin shell
            var rr = Rr(BowlAndCube(), 16);
            Assert.True(rr.Apply());
            Assert.Equal("", rr.ResultReason);
            Assert.True(rr.UsedSolidify);
            Assert.False(rr.UsedAlphaWrap);
            DMesh3[] comps = MeshConnectedComponents.Separate(rr.Mesh);
            Assert.Equal(2, comps.Length);
            double bowl = ResultChecks.Volume(comps.Single(c => c.CachedBounds.Center.x < 5));
            o.WriteLine($"bowl solid {bowl:R}");
            Assert.InRange(bowl, 0.8 * 2.09, 1.2 * 2.09);       // the half ball, not a shell
        }

        // a cluster of four overlapping boxes (half size 0.3, one of them open) at x = at
        internal static DMesh3 BoxCluster(double at)
        {
            DMesh3 m = new DMesh3();
            for (int i = 0; i < 4; ++i) {
                DMesh3 b = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(at + 0.4 * i, 0.1 * i, 0), 0.3);
                if (i == 0)
                    b.RemoveTriangle(3, true, false);
                MeshEditor.Append(m, b);
            }
            return m;
        }

        [Fact]
        public void OpenBoxClusters_68Components_WrapBlobNotAccepted()
        {
            // 17 clusters of 4 boxes 40 apart (68 components, above the 64 of WrapTooCoarse), each with an open box: master (and the first version
            // of the per-part guard, which skipped the volume of an open part) took the wrap at alpha = diagonal / 300, a blob of 1.84 per cluster
            DMesh3 scene = new DMesh3();
            for (int k = 0; k < 17; ++k)
                MeshEditor.Append(scene, BoxCluster(40 * k));
            Assert.Equal(68, MeshConnectedComponents.Separate(scene).Length);
            var rr = new MeshRobustRepair(scene) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 4 };
            bool ok = rr.Apply();
            o.WriteLine($"ok={ok} reason='{rr.ResultReason}' wrap='{rr.WrapReason}' vol={ResultChecks.Volume(rr.Mesh):R}");
            if (ok) {
                Assert.Equal("", MeshRobustRepair.NotCleanReason(rr.Mesh));
                foreach (DMesh3 c in MeshConnectedComponents.Separate(rr.Mesh))
                    Assert.InRange(ResultChecks.Volume(c), 0.216, 4 * 0.216);
            }
            Assert.False(rr.UsedAlphaWrap);
        }

        [Fact]
        public void SmallPartNearButSeparate_Kept()
        {
            // a judged part (a cube of diagonal 0.35, about 15 cells at the default resolution) 0.3 from an open sphere: neither merged nor resized
            DMesh3 scene = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            scene.RemoveTriangle(5, true, false);
            new MeshEditor(scene).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(1.4, 0, 0), 0.1));
            var rr = Rr(new DMesh3(scene), 128);
            Assert.True(rr.Apply());
            Assert.Equal("", rr.ResultReason);
            Assert.True(rr.UsedSolidify);
            AssertPartsKept(rr.Mesh, new[] { (Vector3d.Zero, SphereVolume()), (new Vector3d(1.4, 0, 0), 0.008) }, 0.05);
        }

        public static IEnumerable<object[]> InvarianceCases()
        {
            foreach (object[] name in Similarity.Names()) {
                yield return new object[] { 150.0, 128, name[0] };
                yield return new object[] { 30.0, 16, name[0] };
            }
        }

        // one similarity per case (each Apply() of the d = 30 scene takes about 0.5 s)
        [Theory]
        [MemberData(nameof(InvarianceCases))]
        public void Decision_InvariantOverSimilarities(double d, int resolution, string similarity)
        {
            DMesh3 scene = SphereAndCube(d);
            var refRr = Rr(new DMesh3(scene), resolution);
            bool refOk = refRr.Apply();
            Similarity s = Similarity.ByName(similarity);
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

        static MeshRobustRepair PlateRr(DMesh3 m) => new MeshRobustRepair(m) { ExactResolve = false, SolidifyResolution = 16, NoClusterRepair = true };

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

        // the repair of PlateScene(17), shared with MeshRobustRepairFarPartSolidifyReasonTests (3 to 4 s: computed once)
        internal static readonly Lazy<(bool ok, MeshRobustRepair rr)> Plate17 = new Lazy<(bool, MeshRobustRepair)>(() => {
            var r = PlateRr(PlateScene(17));
            bool ok = r.Apply();
            return (ok, r);
        });

        [Fact]
        public void PlateScene_17Parts_68Components_BlobIsNotAccepted()
        {
            // #1930, above 64 components (where WrapTooCoarse does not run): master took the wrap at alpha = diagonal / 300 (about 2.2 here), a blob
            // per part with Apply() true. Now refused, the input kept
            Assert.Equal(68, MeshConnectedComponents.Separate(PlateScene(17)).Length);
            var (ok, rr) = Plate17.Value;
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
