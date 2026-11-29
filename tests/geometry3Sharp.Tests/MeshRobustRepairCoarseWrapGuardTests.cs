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
    /// #1813: the WrapTooCoarse guard runs for every input of 2 to 64 parts (MinVolumeIoU > 0), not only above a scale disparity of about 1e5.
    /// The scene: the 12 thin plates of ThinPlates(6) (one open) and a unit cube at x = 2^k, with the solidify made to fail (ExactResolve off),
    /// so that the alpha wrap runs at alpha = diagonal / 300.
    /// </summary>
    public class MeshRobustRepairCoarseWrapGuardTests
    {
        readonly ITestOutputHelper o;
        public MeshRobustRepairCoarseWrapGuardTests(ITestOutputHelper output) { o = output; }

        static DMesh3 Box(Vector3d c, double h)
        {
            var g = new TrivialBox3Generator { Box = new Box3d(c, new Vector3d(h, h, h)), NoSharedVertices = false };
            g.Generate();
            return g.MakeDMesh();
        }

        static DMesh3 Scene(double farX, bool openPlate = true)
        {
            DMesh3 scene = MeshRobustRepairTests.ThinPlates(6);
            if (openPlate)
                scene.RemoveTriangle(3, true, false);
            new MeshEditor(scene).AppendMesh(Box(new Vector3d(farX, 0, 0), 0.5));
            return scene;
        }

        static MeshRobustRepair Rr(DMesh3 m) => new MeshRobustRepair(m) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 16 };

        const double PartsVolume = 0.425 + 1.0;

        [Fact]
        public void Gap_FarCubeAt2e10_IsRefusedNotBlobbed()
        {
            var rr = Rr(Scene(Math.Pow(2, 10)));
            bool ok = rr.Apply();
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
            Assert.False(rr.UsedAlphaWrap);
            Assert.False(ok);
            // the solidify result is kept in Mesh (not the blob of volume 6.86)
            Assert.Equal("not repaired", rr.ResultReason);
            Assert.Equal(155, rr.Mesh.TriangleCount);
            Assert.Equal(1.436801347071802, ResultChecks.Volume(rr.Mesh), 6);
        }

        [Fact]
        public void NearCubeAt2e4_IsRepairedByFinerWrap()
        {
            var rr = Rr(Scene(Math.Pow(2, 4)));
            Assert.True(rr.Apply());
            Assert.Equal("", rr.WrapReason);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(rr.Mesh));
            double vol = ResultChecks.Volume(rr.Mesh);
            Assert.InRange(vol, PartsVolume * 0.9, PartsVolume * 1.4);
        }

        [Theory]
        [InlineData(4)]
        [InlineData(10)]
        [InlineData(14)]
        [InlineData(20)]
        public void Sweep_NoBlobWithTrue(int k)
        {
            var rr = Rr(Scene(Math.Pow(2, k)));
            bool ok = rr.Apply();
            if (ok) {
                Assert.True(ResultChecks.Volume(rr.Mesh) <= PartsVolume * 1.1 + 1e-9,
                    "Apply() true with a blob: volume " + ResultChecks.Volume(rr.Mesh));
            }
        }

        [Fact]
        public void SingleComponent_CoarseAlpha_KeepsItsWrap()
        {
            // one part: the guard does not run, a coarse WrapRelativeAlpha is accepted as before
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            sphere.RemoveTriangle(5, true, false);
            Assert.Single(MeshConnectedComponents.Separate(sphere));
            var rr = new MeshRobustRepair(sphere) { RepairF = m => new DMesh3(m), ExactResolve = false, WrapRelativeAlpha = 10, WrapRelativeOffset = 100, SolidifyResolution = 1 };
            bool ok = rr.Apply();
            o.WriteLine($"ok={ok} reason='{rr.ResultReason}' wrap={rr.UsedAlphaWrap} solidify='{rr.SolidifyReason}' tris={rr.Mesh.TriangleCount} vol={ResultChecks.Volume(rr.Mesh):R} alpha={rr.AlphaWrap?.UsedAlpha}");
            Assert.Equal("", rr.WrapReason);
            Assert.True(ok);
            Assert.True(rr.UsedAlphaWrap);
            // the numbers of master before #1813
            Assert.Equal(262, rr.Mesh.TriangleCount);
            Assert.Equal(4.397948774471855, ResultChecks.Volume(rr.Mesh), 1e-9);
        }

        [Fact]
        public void TwoCleanPartsClose_DefaultAlpha_Unchanged()
        {
            DMesh3 scene = Box(new Vector3d(0, 0, 0), 0.5);
            new MeshEditor(scene).AppendMesh(Box(new Vector3d(3, 0, 0), 0.5));
            var rr = new MeshRobustRepair(scene);
            Assert.True(rr.Apply());
            Assert.Equal("", rr.WrapReason);
            Assert.Equal(MeshRobustRepair.NotCleanReason(rr.Mesh), "");
            Assert.Equal(2, MeshConnectedComponents.Separate(rr.Mesh).Count());
        }

        [Fact]
        public void Decision_InvariantOverSimilarities()
        {
            DMesh3 scene = Scene(Math.Pow(2, 10));
            var refRr = Rr(new DMesh3(scene));
            bool refOk = refRr.Apply();
            Assert.False(refOk);
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, refRr.WrapReason);
            foreach (Similarity s in Similarity.All()) {
                var rr = Rr(Invariance.Transformed(scene, s));
                bool ok = rr.Apply();
                Assert.True(ok == refOk, s.Name + ": Apply");
                Assert.True(rr.WrapReason == refRr.WrapReason, s.Name + ": WrapReason");
                Assert.True(rr.UsedAlphaWrap == refRr.UsedAlphaWrap, s.Name + ": UsedAlphaWrap");
                // 2^k scales: the same result bit for bit
                if (s.IsExact)
                    Assert.Equal("", Invariance.Difference(refRr.Mesh, Invariance.MappedBack(rr.Mesh, s)));
            }
        }

        [Fact]
        public void Reuse_TwiceGivesTheSameDecision()
        {
            var rr = Rr(Scene(Math.Pow(2, 10)));
            DMesh3 input = new DMesh3(rr.Mesh);
            bool a = rr.Apply();
            string wa = rr.WrapReason;
            rr.Mesh = new DMesh3(input);
            bool b = rr.Apply();
            Assert.Equal(a, b);
            Assert.Equal(wa, rr.WrapReason);
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
        }

        [Fact]
        public void TwoParts_OpenSphereAndFarCube_IsRefused()
        {
            // the least input of the rule: two parts (a bound of 3 would skip it)
            DMesh3 scene = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            scene.RemoveTriangle(5, true, false);
            new MeshEditor(scene).AppendMesh(Box(new Vector3d(Math.Pow(2, 10), 0, 0), 0.5));
            Assert.Equal(2, MeshConnectedComponents.Separate(scene).Count());
            var rr = Rr(scene);
            bool ok = rr.Apply();
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
            Assert.False(rr.UsedAlphaWrap);
            Assert.False(ok);
        }

        [Fact]
        public void MinVolumeIoUZero_TurnsTheGuardOff()
        {
            // the guard is part of the lost-part mode: with MinVolumeIoU = 0 the caller has switched the part checks off
            var rr = Rr(Scene(Math.Pow(2, 10)));
            rr.MinVolumeIoU = 0;
            bool ok = rr.Apply();
            Assert.Equal("", rr.WrapReason);
            Assert.True(rr.UsedAlphaWrap);
            // the blob of master: 42 triangles, volume 6.86 (the parts have 1.43)
            Assert.True(ok);
            Assert.Equal("", rr.ResultReason);
            Assert.Equal(42, rr.Mesh.TriangleCount);
            Assert.Equal(6.855784178760918, ResultChecks.Volume(rr.Mesh), 6);
        }

        [Fact]
        public void SeveralParts_BoundsAreTwoAndSixtyFour()
        {
            Func<int, DMesh3> parts = n => {
                DMesh3 m = new DMesh3();
                for (int i = 0; i < n; ++i)
                    new MeshEditor(m).AppendMesh(Box(new Vector3d(3 * i, 0, 0), 0.5));
                return m;
            };
            Assert.False(MeshRobustRepair.several_parts(parts(1)));
            Assert.True(MeshRobustRepair.several_parts(parts(2)));
            Assert.True(MeshRobustRepair.several_parts(parts(64)));
            Assert.False(MeshRobustRepair.several_parts(parts(65)));
        }

        // an open sphere (diagonal D) and a cube at x = d, with d chosen so that the diagonal of all triangles is ratio * D
        static DMesh3 SphereAndCube(double ratio)
        {
            DMesh3 scene = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            scene.RemoveTriangle(5, true, false);
            double lo = 2, hi = 1e4;
            for (int i = 0; i < 200; ++i) {      // bisection on d: the ratio grows with it
                double mid = 0.5 * (lo + hi);
                DMesh3 t = new DMesh3(scene);
                new MeshEditor(t).AppendMesh(Box(new Vector3d(mid, 0, 0), 0.5));
                if (Ratio(t) < ratio) lo = mid; else hi = mid;
            }
            new MeshEditor(scene).AppendMesh(Box(new Vector3d(hi, 0, 0), 0.5));
            return scene;
        }

        static MeshRobustRepair CoarseRr(DMesh3 m) => new MeshRobustRepair(m) {
            RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 16, WrapRelativeAlpha = 10, WrapRelativeOffset = 100 };

        static double Ratio(DMesh3 m) => MeshRepairMetrics.TriangleBounds(m).DiagonalLength / MeshRepairMetrics.LargestComponentDiagonal(m);

        [Fact]
        public void Boundary_RatioBelow13_WrapIsTaken_Above13_Refused()
        {
            DMesh3 below = SphereAndCube(12.9), above = SphereAndCube(13.1);
            Assert.InRange(Ratio(below), 12.89, 12.91);
            Assert.InRange(Ratio(above), 13.09, 13.11);
            var rb = CoarseRr(below);
            rb.Apply();
            Assert.Equal("", rb.WrapReason);
            Assert.True(rb.UsedAlphaWrap);
            var ra = CoarseRr(above);
            Assert.False(ra.Apply());
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, ra.WrapReason);
            Assert.False(ra.UsedAlphaWrap);
        }

        [Fact]
        public void FarApartParts_BoundIsStrictlyAbove13()
        {
            // the comparison is ratio > 13: a hair below 13 is not far apart, a hair above is
            Assert.False(MeshRobustRepair.far_apart_parts(Box(Vector3d.Zero, 0.5)));      // one part
            // 65 parts (a soup of pieces, not parts) far apart: not guarded; 64 are
            Func<int, DMesh3> row = n => {
                DMesh3 m = new DMesh3();
                for (int i = 0; i < n; ++i)
                    new MeshEditor(m).AppendMesh(Box(new Vector3d(100 * i, 0, 0), 0.5));
                return m;
            };
            Assert.True(MeshRobustRepair.far_apart_parts(row(64)));
            Assert.False(MeshRobustRepair.far_apart_parts(row(65)));
            Assert.True(MeshRobustRepair.far_apart_parts(SphereAndCube(13.1)));
            Assert.False(MeshRobustRepair.far_apart_parts(SphereAndCube(12.9)));
            Assert.True(MeshRobustRepair.far_apart_parts(SphereAndCube(13.000001)));
            Assert.False(MeshRobustRepair.far_apart_parts(SphereAndCube(12.999999)));
        }

        [Fact]
        public void CloseParts_CoarseAlpha_KeepMasterResult()
        {
            // two nested boxes (not far apart, ratio 1), a coarse wrap: taken as before the guard. The same input as the nested-shell test
            // WrapResultThatFollowsTheUnion_IsNotRefused (RepairF returns nothing, so that the solidify and the wrap run on the input)
            DMesh3 m = Box(new Vector3d(1, 1, 1), 1.0);
            MeshEditor.Append(m, Box(new Vector3d(1, 1, 1), 0.8));
            var rr = new MeshRobustRepair(m) { RepairF = x => new DMesh3(), ExactResolve = false, SolidifyResolution = 4 };
            bool ok = rr.Apply();
            Assert.Equal("", rr.WrapReason);
            Assert.True(rr.UsedAlphaWrap);
            Assert.Equal(0.5, rr.AlphaWrap.UsedAlpha, 12);
            Assert.True(ok);
            Assert.Equal("", rr.ResultReason);
            Assert.Equal(80, rr.Mesh.TriangleCount);
            Assert.Equal(9.07691310891212, ResultChecks.Volume(rr.Mesh), 6);
        }

        static DMesh3 Unweld(DMesh3 m)
        {
            var soup = new DMesh3();
            foreach (int t in m.TriangleIndices()) {
                Index3i tri = m.GetTriangle(t);
                soup.AppendTriangle(soup.AppendVertex(m.GetVertex(tri.a)), soup.AppendVertex(m.GetVertex(tri.b)), soup.AppendVertex(m.GetVertex(tri.c)));
            }
            return soup;
        }

        [Fact]
        public void Soup_OfTheReproducer_IsRefusedLikeTheWeldedScene()
        {
            // every triangle on its own vertices: about 156 raw components, more than 64, but the welded copy the wrap is built from has 13
            DMesh3 soup = Unweld(Scene(Math.Pow(2, 10)));
            Assert.True(MeshConnectedComponents.Separate(soup).Count() > 64);
            var rr = Rr(soup);
            bool ok = rr.Apply();
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
            Assert.False(rr.UsedAlphaWrap);
            Assert.False(ok);
        }

        [Fact]
        public void MainReproducer_OnlyExactResolveOff_DefaultsOtherwise()
        {
            var rr = new MeshRobustRepair(Scene(Math.Pow(2, 10))) { ExactResolve = false };
            bool ok = rr.Apply();
            // the issue's reproducer with one setting changed: the working frame and the pass-through are on. The guard refuses the wrap, the
            // exact resolve of the parts is the result (volume of the parts 1.43), not the blob of master (42 triangles, volume 6.86)
            Assert.False(ok);
            Assert.Equal(MeshRobustRepair.ScaleDisparity, rr.ResultReason);
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
            Assert.False(rr.UsedAlphaWrap);
            Assert.Equal(11126, rr.Mesh.TriangleCount);
            Assert.Equal(1.3766383136259415, ResultChecks.Volume(rr.Mesh), 6);
        }

        [Fact]
        public void SmallInputWrap_OpenCubeAndFarClosedCube_IsRefused()
        {
            DMesh3 scene = Box(Vector3d.Zero, 0.5);
            scene.RemoveTriangle(3, true, false);
            new MeshEditor(scene).AppendMesh(Box(new Vector3d(40, 0, 0), 0.5));
            Assert.True(scene.TriangleCount < 64);
            var rr = new MeshRobustRepair(scene) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 4 };
            bool ok = rr.Apply();
            // master: ok, a wrap of 326 triangles and volume 2.278 (not a blob); the ratio of about 24 is above 13, where the default alpha is refused too
            Assert.False(ok);
            Assert.Equal("not repaired", rr.ResultReason);
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
            Assert.False(rr.UsedAlphaWrap);
            Assert.Equal(23, rr.Mesh.TriangleCount);
            Assert.Equal(2.0, ResultChecks.Volume(rr.Mesh), 6);
        }
    }
}
