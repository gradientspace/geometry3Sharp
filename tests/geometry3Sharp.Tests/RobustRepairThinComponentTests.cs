using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1983: an open sheet through a box. The repair stage caps the sheet's boundary loop with a flat fill, a closed component without a
    /// solid (a pseudo-solid): exactly flat in the identity frame (the exact union dropped it but kept its line imprinted), a sliver of a few
    /// hundredths of an ulp in a rotated frame (its slivers survived: area 6.6 instead of 6; far from the origin a separate sliver). The exact
    /// resolve now removes, before the union, the closed components of numerically zero volume (MeshRoundingRepair.numerically_zero_volume,
    /// the rule of #1067: thinner than one ulp of their largest coordinate, decided exactly) that come from no closed component of the input,
    /// and counts them (ThinComponentsRemoved). Real plates are many ulps thick and stay in every frame and whatever the rounding settings
    /// (the first review of #2000: a threshold of the rounding bound dropped them); small solids that the repair stage thins below one ulp
    /// far from the origin come from closed input components and stay (the second review). The geometry of the box + sheet case in every
    /// frame, with members of the base only, is in RobustRepairPseudoSolidFrameTests.
    /// </summary>
    public class RobustRepairThinComponentTests
    {
        internal static DMesh3 Box(Vector3d c, Vector3d half) { return new TrivialBox3Generator() { Box = new Box3d(c, half) }.Generate().MakeDMesh(); }
        static DMesh3 UnitBox() => Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));

        // the result checked: Apply() true, from the exact resolve, clean (closed, manifold, no self-intersection, NotCleanReason "")
        internal static MeshRobustRepair Repair(DMesh3 m, Action<MeshRobustRepair> configure = null)
        {
            var r = new MeshRobustRepair(m) { ZeroVolumeUlpsLog = new List<double>() };
            configure?.Invoke(r);
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.True(r.Mesh.IsClosed());
            return r;
        }

        // the review's B1: the unit box and a closed plate 0.6 x t x 1 through its top face (0.7 of its height above the box)
        static DMesh3 BoxAndPlate(double t)
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Box(new Vector3d(0.5, 0.5, 1.2), new Vector3d(0.3, 0.5 * t, 0.5)));
            return m;
        }

        // the union of the box and the plate: 1 + 0.6 t 0.7
        static double BoxAndPlateVolume(double t) => 1 + 0.6 * t * 0.7;

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void SheetThroughABox_EveryFrame_TheCappedSheetIsCounted_BelowOneUlp(string name)
        {
            // the capped sheet goes in every frame and is counted (both sides: twice the sheet's 0.75). Its thickness in units in the last place
            // of its largest coordinate: 0 in the identity, scaled and utm frames, 0.031 rotated, 1.4e-8 rotated far from the origin: at most
            // 0.04, 25 times below the rule's one ulp
            Similarity s = Similarity.ByName(name);
            var r = Repair(Invariance.Transformed(MeshRobustRepairLostOutsideTests.BoxWithSheetThroughTop(), s));
            Assert.Equal(1, r.ThinComponentsRemoved);
            Assert.True(Math.Abs(r.ThinComponentsArea / (s.Scale * s.Scale) - 1.5) < 1e-6, $"{s.Name}: thin area {r.ThinComponentsArea}");
            Assert.Equal(12, r.Mesh.TriangleCount);
            List<double> ulps = r.ZeroVolumeUlpsLog;
            Assert.Contains(ulps, u => u <= 0.04);
            // (the box itself: far above, at least 3.6e5 ulps where it is 1e-3 wide at utm coordinates)
            Assert.Single(ulps, u => u <= 0.04);
            Assert.All(ulps, u => Assert.True(u <= 0.04 || u > 1e5, $"{s.Name}: {u} ulps"));
        }

        [Fact]
        public void SheetThroughABox_TheRotatedFrame_IsTheSmallestMargin()
        {
            // the thickest pseudo-solid of the frames: 0.031 ulps (rotated), 32 times below the threshold
            var r = Repair(Invariance.Transformed(MeshRobustRepairLostOutsideTests.BoxWithSheetThroughTop(), Similarity.Rotated));
            double sheet = r.ZeroVolumeUlpsLog.Min();
            Assert.InRange(sheet, 0.025, 0.04);
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void ThinPlateThroughABox_EveryFrame_IsKept(string name)
        {
            // B1 of the review: a 1e-4 plate, 0.7 of it above the box. Kept in every frame (the threshold of the rounding bound, 256 ulps,
            // dropped it far from the origin); at least 36 ulps thick in the worst frame (rotated, scale 1e-3, utm), 36 times above the rule
            Similarity s = Similarity.ByName(name);
            var r = Repair(Invariance.Transformed(BoxAndPlate(1e-4), s));
            Assert.Equal(0, r.ThinComponentsRemoved);
            DMesh3 back = Invariance.MappedBack(r.Mesh, s);
            Assert.Single(MeshConnectedComponents.Separate(back));
            // (the whole plate since #2001's volume guard; the rotated UTM frame rounds to 4e-7)
            Assert.True(Math.Abs(Invariance.Volume(back) - BoxAndPlateVolume(1e-4)) < 1e-6, $"{s.Name}: volume {Invariance.Volume(back)}");
            Assert.True(Math.Abs(back.CachedBounds.Max.z - 1.7) < 1e-6, $"{s.Name}: top {back.CachedBounds.Max.z}");
            Assert.All(r.ZeroVolumeUlpsLog, u => Assert.True(u >= 30, $"{s.Name}: {u} ulps"));
        }

        [Fact]
        public void ThinPlateFarFromTheOrigin_IsKept()
        {
            // the review's second B1 case: the box and a 5e-4 plate translated by 3e10 (ulp 3.8e-6: the plate is 131 ulps thick)
            DMesh3 m = BoxAndPlate(5e-4);
            MeshTransforms.Translate(m, new Vector3d(3e10, 0, 0));
            var r = Repair(m);
            Assert.Equal(0, r.ThinComponentsRemoved);
            Assert.True(Math.Abs(Invariance.Volume(r.Mesh) - BoxAndPlateVolume(5e-4)) < 1e-5, "volume " + Invariance.Volume(r.Mesh));
            Assert.True(r.Mesh.CachedBounds.Max.z > 1.69);
        }

        [Fact]
        public void ThinPlate_WithALargeAbsoluteRoundingTolerance_IsKept()
        {
            // B2 of the review: a 0.005 plate with RoundingAbsoluteTolerance 0.01 (the rule does not read the rounding's settings)
            var r = Repair(BoxAndPlate(0.005), x => x.RoundingAbsoluteTolerance = 0.01);
            Assert.Equal(0, r.ThinComponentsRemoved);
            Assert.True(Math.Abs(Invariance.Volume(r.Mesh) - BoxAndPlateVolume(0.005)) < 1e-9, "volume " + Invariance.Volume(r.Mesh));
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public void StrictOrNoSafeRounding_TheSameDecisions(bool safe, bool strict)
        {
            // with StrictRounding, and with SafeRounding off: the capped sheet still goes (rotated: 0.031 ulps), the 1e-4 plate stays
            Action<MeshRobustRepair> cfg = x => { x.SafeRounding = safe; x.StrictRounding = strict; };
            var sheet = Repair(Invariance.Transformed(MeshRobustRepairLostOutsideTests.BoxWithSheetThroughTop(), Similarity.Rotated), cfg);
            Assert.Equal(1, sheet.ThinComponentsRemoved);
            Assert.Equal(12, sheet.Mesh.TriangleCount);
            var plate = Repair(Invariance.Transformed(BoxAndPlate(1e-4), Similarity.Rotated), cfg);
            Assert.Equal(0, plate.ThinComponentsRemoved);
            DMesh3 back = Invariance.MappedBack(plate.Mesh, Similarity.Rotated);
            Assert.True(Math.Abs(Invariance.Volume(back) - BoxAndPlateVolume(1e-4)) < 2e-7, "volume " + Invariance.Volume(back));
        }

        [Theory]
        [InlineData(1e-3, 1.00042)]
        [InlineData(1e-4, 1.000042)]
        public void ARealThinSolid_ThroughTheExactResolve_IsKept(double t, double volume)
        {
            // overlapping solids, so the exact resolve decides: plates of 1e-3 and 1e-4 through the box's top face, the exact union (the 1e-4
            // plate whole since #2001's volume guard)
            var r = Repair(BoxAndPlate(t));
            Assert.Equal(0, r.ThinComponentsRemoved);
            Assert.Equal(volume, Invariance.Volume(r.Mesh), 12);
            Assert.Equal(1.7, r.Mesh.CachedBounds.Max.z, 12);
        }

        [Fact]
        public void ASmallCompactSolid_ThroughTheExactResolve_IsKept()
        {
            // a cube of side 3e-5 of the diagonal on the box's top corner, half of it outside (the union adds 7/8 of it): kept (#1216)
            double side = 3e-5 * Math.Sqrt(3);
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Box(new Vector3d(1, 1, 1), new Vector3d(side / 2, side / 2, side / 2)));
            var r = Repair(m);
            Assert.Equal(0, r.ThinComponentsRemoved);
            // (the cube sticks out by side / 2 on three axes; its 7/8 of side^3 = 1.2e-13 is measured within 10 %: the volume sum near 1 has
            // an error of a few ulps of 1)
            Assert.True(r.Mesh.CachedBounds.Max.x > 1 + side / 4 && r.Mesh.CachedBounds.Max.z > 1 + side / 4);
            Assert.True(Math.Abs(Invariance.Volume(r.Mesh) - 1 - 7.0 / 8 * side * side * side) < 0.1 * side * side * side, "volume " + Invariance.Volume(r.Mesh));
        }

        [Fact]
        public void ACavity_InTheResolveSet_IsKept()
        {
            // an inside-out closed shell (a cavity of side 0.5) in the box, and a plate through the top for the exact resolve: the cavity's
            // volume is negative and large, it is no zero volume and stays (the result: 1 - 0.125 plus the plate)
            DMesh3 m = BoxAndPlate(1e-3);
            DMesh3 cavity = Box(new Vector3d(0.5, 0.5, 0.4), new Vector3d(0.25, 0.25, 0.25));
            cavity.ReverseOrientation(false);
            MeshEditor.Append(m, cavity);
            var r = Repair(m);
            Assert.Equal(0, r.ThinComponentsRemoved);
            Assert.Equal(2, MeshConnectedComponents.Separate(r.Mesh).Length);
            Assert.Equal(BoxAndPlateVolume(1e-3) - 0.125, Invariance.Volume(r.Mesh), 12);
        }

        // a closed slab of thickness t (in z) and side 1 centred at (2.5, 0.5, 0.5), next to the unit box: largest coordinate 3
        static DMesh3 BoxAndSlab(double t)
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Box(new Vector3d(2.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5 * t)));
            return m;
        }

        // the next double above x > 0, minus x (from the bits: Math.BitIncrement is not in net48)
        static double UlpOf(double x) { return BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + 1) - x; }

        [Theory]
        // slabs of 0.5, 2 and 4 ulps of their largest coordinate (3): mean thickness 2 t / (2 + 4 t), t itself up to 1e-15
        [InlineData(0.5, 1)]
        [InlineData(2, 0)]
        [InlineData(4, 0)]
        public void TheRule_IsOneUlpOfTheComponentsLargestCoordinate(double ulps, int expected)
        {
            var r = new MeshRobustRepair(new DMesh3());
            double t = ulps * UlpOf(3);
            var log = new List<double>();
            DMesh3 kept = r.DropThinComponents(BoxAndSlab(t), out int removed, out double area, log);
            Assert.Equal(expected, removed);
            Assert.Equal(expected == 1 ? 12 : 24, kept.TriangleCount);
            Assert.Equal(expected == 1 ? 2 + 4 * t : 0, area, 9);
            Assert.Contains(log, u => Math.Abs(u - ulps) < 0.05 * ulps);
        }

        // a tetrahedron on the corners of the unit square at x0 (zero volume, area 2)
        static DMesh3 FlatTetrahedron(double x0)
        {
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(x0, 0, 0)), b = m.AppendVertex(new Vector3d(x0 + 1, 0, 0)), c = m.AppendVertex(new Vector3d(x0 + 1, 1, 0)), d = m.AppendVertex(new Vector3d(x0, 1, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(a, d, b); m.AppendTriangle(a, c, d); m.AppendTriangle(b, d, c);
            return m;
        }

        [Fact]
        public void AnExactlyFlatClosedComponent_IsRemoved_AnOpenOneIsNot()
        {
            // a flat tetrahedron (every edge in two triangles, volume exactly 0, area 2) next to the box goes; the same with one triangle
            // removed (open) stays: open components may close the rest by position (#1067)
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, FlatTetrahedron(2));
            var r = new MeshRobustRepair(new DMesh3());
            DMesh3 kept = r.DropThinComponents(m, out int removed, out double area);
            Assert.Equal(1, removed);
            Assert.Equal(2.0, area, 12);
            Assert.Equal(12, kept.TriangleCount);
            m.RemoveTriangle(m.TriangleIndices().Last());
            r.DropThinComponents(m, out int openRemoved, out _);
            Assert.Equal(0, openRemoved);
        }

        [Fact]
        public void EveryComponentZeroVolume_NothingIsRemoved()
        {
            // as the rounding repair's KeepWhenEmptied (#985): if every triangle would go, nothing goes (one flat component, and two)
            var r = new MeshRobustRepair(new DMesh3());
            DMesh3 one = FlatTetrahedron(0);
            Assert.Same(one, r.DropThinComponents(one, out int r1, out double a1));
            Assert.Equal(0, r1);
            Assert.Equal(0.0, a1);
            DMesh3 two = FlatTetrahedron(0);
            MeshEditor.Append(two, FlatTetrahedron(3));
            Assert.Same(two, r.DropThinComponents(two, out int r2, out _));
            Assert.Equal(0, r2);
            // with an open component as well, the flat one goes (the open one is left)
            DMesh3 withOpen = FlatTetrahedron(0);
            DMesh3 sheet = FlatTetrahedron(3);
            sheet.RemoveTriangle(sheet.TriangleIndices().Last());
            MeshEditor.Append(withOpen, sheet);
            DMesh3 left = r.DropThinComponents(withOpen, out int r3, out _);
            Assert.Equal(1, r3);
            Assert.Equal(3, left.TriangleCount);
        }

        [Fact]
        public void TinyCoordinates_TheVolumeUnderflows_NothingIsDecided()
        {
            // without a working frame (NoWorkingFrame, RepairF, absolute tolerances) the rule may see coordinates near 1e-110: the volume of a
            // real solid underflows to 0 while its area does not, and the threshold ulp * area underflows too: numerically_zero_volume does
            // not decide, so nothing goes (a flat component neither)
            var r = new MeshRobustRepair(new DMesh3());
            DMesh3 m = BoxAndSlab(1e-3);
            MeshEditor.Append(m, FlatTetrahedron(5));
            MeshTransforms.Scale(m, 1e-110);
            DMesh3 kept = r.DropThinComponents(m, out int removed, out _);
            Assert.Equal(0, removed);
            Assert.Equal(m.TriangleCount, kept.TriangleCount);
        }

        // the far-part scene of RobustRepairScaleDisparityTests (Apply() false with ScaleDisparity and the resolved mesh) with a flat closed
        // tetrahedron at its first part. That path needs a closed input, and a pseudo-solid of the repair stage needs an open one, so the
        // tetrahedron, a closed input component, is dropped here with the provenance off (ZeroVolumeProvenance, tests)
        static DMesh3 FarSceneWithFlatTetrahedron()
        {
            DMesh3 scene = RobustRepairFarPartTests.Scene(1e8, 2);
            AxisAlignedBox3d first = MeshConnectedComponents.Separate(scene).Select(c => c.CachedBounds).OrderBy(b => b.Min.x).First();
            DMesh3 flat = FlatTetrahedron(0);
            MeshTransforms.Scale(flat, 0.25 * first.Width);
            MeshTransforms.Translate(flat, first.Center);
            MeshEditor.Append(scene, flat);
            return scene;
        }

        [Fact]
        public void TheScaleDisparityResult_CarriesTheCount()
        {
            var r = new MeshRobustRepair(FarSceneWithFlatTetrahedron()) { PassThroughCleanParts = false, ZeroVolumeProvenance = false };
            Assert.False(r.Apply());
            Assert.Equal(MeshRobustRepair.ScaleDisparity, r.ResultReason);
            Assert.Equal(1, r.ThinComponentsRemoved);
            Assert.True(r.ThinComponentsArea > 0);
            // with the provenance (the default) the tetrahedron, a closed component of the input, is not dropped
            var kept = new MeshRobustRepair(FarSceneWithFlatTetrahedron()) { PassThroughCleanParts = false };
            kept.Apply();
            Assert.Equal(0, kept.ThinComponentsRemoved);
        }

        [Fact]
        public void Reuse_ScaleDisparityThenANormalRun_TheCountsAreReset()
        {
            var r = new MeshRobustRepair(FarSceneWithFlatTetrahedron()) { PassThroughCleanParts = false, ZeroVolumeProvenance = false };
            Assert.False(r.Apply());
            Assert.Equal(1, r.ThinComponentsRemoved);
            r.Mesh = BoxAndPlate(1e-3);
            Assert.True(r.Apply());
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            Assert.Equal(0, r.ThinComponentsRemoved);
            Assert.Equal(0.0, r.ThinComponentsArea);
        }

        [Theory]
        // the review of #2000: far from the origin (3e10, ulp 3.8e-6) the repair stage thins a small real solid below one ulp (a bar of 2.6
        // ulps became 0.64); it comes from a closed component of the input and is kept, as on master. Cubes of side 2e-5 and 1e-5 on the box's
        // top corner, bars 0.5 x w x w through its top face (w/2 of them above)
        [InlineData(false, 2e-5)]
        [InlineData(false, 1e-5)]
        [InlineData(true, 2e-5)]
        [InlineData(true, 1e-5)]
        public void SmallSolidsFarFromTheOrigin_ComeFromAClosedComponent_AreKept(bool bar, double w)
        {
            DMesh3 m = UnitBox();
            if (bar)
                MeshEditor.Append(m, Box(new Vector3d(0.5, 0.5, 1), new Vector3d(0.25, w / 2, w / 2)));
            else
                MeshEditor.Append(m, Box(new Vector3d(1, 1, 1), new Vector3d(w / 2, w / 2, w / 2)));
            MeshTransforms.Translate(m, new Vector3d(3e10, 0, 0));
            var r = new MeshRobustRepair(m);
            r.Apply();
            Assert.Equal(0, r.ThinComponentsRemoved);
            // (the repair stage thins the bar: its top is at 1 + w/4 instead of 1 + w/2, as on master; a dropped part leaves the box's top, 1)
            Assert.True(r.Mesh.CachedBounds.Max.z > 1 + w / 8, $"top {r.Mesh.CachedBounds.Max.z}");
        }

        // a corner cube of side w on the unit box's top corner, with one triangle removed (cracked: an open component of the input), translated
        // by 3e10 (ulp 3.8e-6)
        static DMesh3 CrackedCornerCubeFar(double w)
        {
            DMesh3 m = UnitBox();
            DMesh3 cube = Box(new Vector3d(1, 1, 1), new Vector3d(w / 2, w / 2, w / 2));
            cube.RemoveTriangle(cube.TriangleIndices().First());
            MeshEditor.Append(m, cube);
            MeshTransforms.Translate(m, new Vector3d(3e10, 0, 0));
            return m;
        }

        [Fact]
        public void CrackedCube2e5_FarFromTheOrigin_QualifiesByItsCappedVolume_IsKept()
        {
            // an open input component qualifies if its capped volume is not numerically zero: the 2e-5 cube (5.2 ulps wide, capped mean
            // thickness 1.7 ulps) is kept, as on master (26 triangles, top 1 + w/2)
            var r = new MeshRobustRepair(CrackedCornerCubeFar(2e-5));
            r.Apply();
            Assert.Equal(0, r.ThinComponentsRemoved);
            Assert.True(r.Mesh.CachedBounds.Max.z > 1 + 2e-5 / 4, $"top {r.Mesh.CachedBounds.Max.z}");
        }

        [Fact]
        public void CrackedCube1e5_FarFromTheOrigin_CapsBelowOneUlp_CountsAsASheet()
        {
            // the 1e-5 cube is 2.6 ulps wide: capped, its mean thickness (side / 3) is 0.87 ulp of its coordinates, below one ulp, so by the
            // rule of #1067 it is a sheet, not a qualifying component (coordinator decision A, review of #2000): its remnant at the resolve's
            // input is dropped. (The same cube closed is a closed input component and stays, SmallSolidsFarFromTheOrigin)
            var r = new MeshRobustRepair(CrackedCornerCubeFar(1e-5));
            r.Apply();
            Assert.Equal(1, r.ThinComponentsRemoved);
            Assert.True(r.Mesh.CachedBounds.Max.z < 1 + 1e-6, $"top {r.Mesh.CachedBounds.Max.z}");
        }

        // a half-cylinder sheet (open, curved) of radius 0.3 on the unit box's top face: axis along y from 0.2 to 0.8 at (0.5, 0.9). (12 x 12
        // quads: the exact resolve takes it, 0.04 to 0.14 s alone; coarser sheets go to the wrap, 2 to 10 s)
        static DMesh3 BoxWithHalfCylinderSheet()
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(0.5 + 0.3 * Math.Cos(Math.PI * u), 0.2 + 0.6 * v, 0.9 + 0.3 * Math.Sin(Math.PI * u)), 12));
            return m;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void ACurvedOpenSheet_QualifiesByItsCappedVolume_IsNeverDropped(string name)
        {
            // a curved open sheet caps to a real volume, so it qualifies: whatever the repair stage fills from it is not dropped, in any frame,
            // and Apply() is true. (The result itself depends on the frame, as on master: the repair stage's fill, #2011)
            Similarity s = Similarity.ByName(name);
            var r = new MeshRobustRepair(Invariance.Transformed(BoxWithHalfCylinderSheet(), s));
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal(0, r.ThinComponentsRemoved);
        }

        // the unit box and k disjoint flat open quads (each its own open component), or one flat sheet of about the same number of triangles
        static DMesh3 BoxAndQuads(int k)
        {
            DMesh3 m = UnitBox();
            for (int i = 0; i < k; ++i) {
                double x = 3 + 2 * (i % 100), y = 2 * (i / 100);
                int a = m.AppendVertex(new Vector3d(x, y, 0)), b = m.AppendVertex(new Vector3d(x + 1, y, 0)), c = m.AppendVertex(new Vector3d(x + 1, y + 1, 0)), d = m.AppendVertex(new Vector3d(x, y + 1, 0));
                m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            }
            return m;
        }

        static DMesh3 BoxAndOneSheet(int k)
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(3 + 100 * u, 100 * v, 0), (int)Math.Sqrt(k)));
            return m;
        }

#if NET
        [Fact]
        public void ProvenancePositions_ManyOpenComponents_AllocateLikeOneSheet()
        {
            // review of #2000: a submesh and a copy per open component allocated O(k V) for k open components (hundreds of MB for 7000 quads).
            // One pass over the input with buffers reused across components: 7000 quads allocate at most 10 times what one sheet of the same
            // size does (deterministic, unlike a wall time)
            DMesh3 quads = BoxAndQuads(7000), sheet = BoxAndOneSheet(7000);
            MeshRobustRepair.ProvenancePositions(sheet);
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            MeshRobustRepair.ProvenancePositions(sheet);
            long bs = GC.GetAllocatedBytesForCurrentThread() - b0;
            b0 = GC.GetAllocatedBytesForCurrentThread();
            MeshRobustRepair.ProvenancePositions(quads);
            long bq = GC.GetAllocatedBytesForCurrentThread() - b0;
            Assert.True(bq <= 10 * bs, $"7000 quads {bq} bytes, one sheet {bs} bytes");
        }
#endif

        [Fact]
        public void ProvenancePositions_FlatQuadsDoNotQualify()
        {
            // a single flat quad caps to zero volume (the cap is only a volume sum: its fan along the quad's diagonal is not refused, as a copy
            // of the mesh would refuse it): none of the 7000 qualifies, P is the box's 8 corners
            Assert.Equal(8, MeshRobustRepair.ProvenancePositions(BoxAndQuads(7000)).Count);
        }

        // the input with its triangles appended in a random order (the same vertices, the same ids)
        static DMesh3 Permuted(DMesh3 m, int seed)
        {
            var r = new DMesh3();
            foreach (int v in m.VertexIndices()) {
                while (r.MaxVertexID < v) r.AppendVertex(Vector3d.Zero);
                r.AppendVertex(m.GetVertex(v));
            }
            int[] order = m.TriangleIndices().ToArray();
            var rnd = new Random(seed);
            for (int i = order.Length - 1; i > 0; --i) {
                int j = rnd.Next(i + 1);
                (order[i], order[j]) = (order[j], order[i]);
            }
            foreach (int t in order) {
                Index3i tv = m.GetTriangle(t);
                Assert.True(r.AppendTriangle(tv.a, tv.b, tv.c) >= 0);
            }
            return r;
        }

        // a grid of n x n unit cells in z = h(i, j), vertex id (n + 1) i + j, cells skipped where skip(i, j)
        static DMesh3 Grid(int n, Func<int, int, double> h, Func<int, int, bool> skip = null)
        {
            var m = new DMesh3();
            for (int i = 0; i <= n; ++i)
                for (int j = 0; j <= n; ++j)
                    m.AppendVertex(new Vector3d(i, j, h(i, j)));
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    if (skip != null && skip(i, j)) continue;
                    int a = (n + 1) * i + j, b = a + n + 1;
                    m.AppendTriangle(a, b, b + 1);
                    m.AppendTriangle(a, b + 1, a + 1);
                }
            return m;
        }

        // two fan quads that share the vertices p0 and p2 by id but no edge (bowtie vertices): A flat at z = 0 around its centre, B with
        // random other vertices
        static DMesh3 BowtieFans(int seed)
        {
            var rnd = new Random(seed);
            var m = new DMesh3();
            int p0 = m.AppendVertex(new Vector3d(0, 0, 0)), p2 = m.AppendVertex(new Vector3d(2, 2, 0));
            int ac = m.AppendVertex(new Vector3d(1, 1, 0)), a1 = m.AppendVertex(new Vector3d(2, 0, 0)), a3 = m.AppendVertex(new Vector3d(0, 2, 0));
            m.AppendTriangle(ac, p0, a1); m.AppendTriangle(ac, a1, p2); m.AppendTriangle(ac, p2, a3); m.AppendTriangle(ac, a3, p0);
            Func<Vector3d> r = () => new Vector3d(rnd.NextDouble() * 4 - 1, rnd.NextDouble() * 4 - 1, rnd.NextDouble() * 2 - 1);
            int bc = m.AppendVertex(r()), b1 = m.AppendVertex(r()), b3 = m.AppendVertex(r());
            m.AppendTriangle(bc, p0, b1); m.AppendTriangle(bc, b1, p2); m.AppendTriangle(bc, p2, b3); m.AppendTriangle(bc, b3, p0);
            return m;
        }

        public static IEnumerable<object[]> PermutationScenes() => new[] {
            new object[] { "flat grid" }, new object[] { "bumped grid" }, new object[] { "annulus" }, new object[] { "quad" },
            new object[] { "bowtie fans" }, new object[] { "grid without two cells" } };

        static DMesh3 PermutationScene(string name, int seed)
        {
            switch (name) {
                case "flat grid": return Grid(3, (i, j) => 0);
                case "bumped grid": return Grid(4, (i, j) => ((i * 7 + j * 3) % 5 - 2) * 1e-15);
                case "annulus": return Grid(3, (i, j) => 0, (i, j) => i == 1 && j == 1);
                case "quad": return Grid(1, (i, j) => 0);
                case "bowtie fans": return BowtieFans(seed);
                default: return Grid(3, (i, j) => 0, (i, j) => (i == 0 && j == 1) || (i == 1 && j == 0));
            }
        }

        [Theory]
        [MemberData(nameof(PermutationScenes))]
        public void TheDecision_DoesNotDependOnTheTriangleOrder(string scene)
        {
            // review of #2000: the loops' start vertices followed the triangle order (the edge ids), and with them the fans, the near-zero sums
            // and which fans ran along an existing diagonal; at bowtie vertices the walk turned into the other component. The cap is now
            // canonical and per component: the decision of each component, and P, are the same for 50 random triangle orders of the input
            for (int seed = 0; seed < 50; ++seed) {
                DMesh3 m = PermutationScene(scene, seed);
                HashSet<Vector3d> p = MeshRobustRepair.ProvenancePositions(m);
                Dictionary<string, bool> decisions = ComponentDecisions(m);
                for (int k = 0; k < 4; ++k) {
                    DMesh3 q = Permuted(m, 1000 * seed + k);
                    Assert.True(p.SetEquals(MeshRobustRepair.ProvenancePositions(q)), $"{scene} seed {seed} order {k}: P differs");
                    Dictionary<string, bool> other = ComponentDecisions(q);
                    Assert.Equal(decisions.Count, other.Count);
                    foreach (var kv in decisions)
                        Assert.True(other[kv.Key] == kv.Value, $"{scene} seed {seed} order {k}: component {kv.Key}");
                }
            }
        }

        // CappedZeroVolume of each component, keyed by its sorted vertex ids
        static Dictionary<string, bool> ComponentDecisions(DMesh3 m)
        {
            var comps = new MeshConnectedComponents(m);
            comps.FindConnectedT();
            var d = new Dictionary<string, bool>();
            foreach (var c in comps.Components) {
                var ids = new SortedSet<int>();
                foreach (int t in c.Indices) { Index3i tv = m.GetTriangle(t); ids.Add(tv.a); ids.Add(tv.b); ids.Add(tv.c); }
                d[string.Join(",", ids)] = MeshRobustRepair.CappedZeroVolume(m, c.Indices);
            }
            return d;
        }

        [Fact]
        public void TheCappedVolume_AgainstAnIndependentReference()
        {
            // simple components whose capped volume is known: a flat sheet, a flat annulus and a flat quad cap to exactly zero; a half
            // cylinder caps to half a cylinder (0.3^2 pi / 2 x 0.6 = 0.085), a box without its top to the box, the cracked cubes of side 2e-5 and
            // 1e-5 at 3e10 to 1.7 and 0.87 ulps of their coordinates
            Func<DMesh3, bool> zero = m => MeshRobustRepair.CappedZeroVolume(m, m.TriangleIndices().ToArray());
            Assert.True(zero(Grid(3, (i, j) => 0)));
            Assert.True(zero(Grid(3, (i, j) => 0, (i, j) => i == 1 && j == 1)));
            Assert.True(zero(Grid(1, (i, j) => 0)));
            Assert.False(zero(Sheet((u, v) => new Vector3d(0.3 * Math.Cos(Math.PI * u), 0.6 * v, 0.3 * Math.Sin(Math.PI * u)), 6)));
            DMesh3 open = Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            foreach (int t in open.TriangleIndices().Where(t => open.GetTriCentroid(t).z > 0.99).ToArray())
                open.RemoveTriangle(t);
            Assert.False(zero(open));
            foreach (var (w, isZero) in new[] { (2e-5, false), (1e-5, true) }) {
                DMesh3 cube = Box(new Vector3d(3e10 + 1, 1, 1), new Vector3d(w / 2, w / 2, w / 2));
                cube.RemoveTriangle(cube.TriangleIndices().First());
                Assert.Equal(isZero, zero(cube));
            }
            // a closed component is not capped: never zero here (it qualifies whatever its volume)
            Assert.False(zero(FlatTetrahedron(0)));
            // a skew quad (vertex 3 lifted by 0.5): capped from its smallest vertex 0 the fan runs along its own diagonal 0-3, the cap is the
            // quad reversed, exactly zero: a non-planar single quad is still a sheet. (From another vertex the cap would cross the diagonal and
            // enclose a tetrahedron: the start vertex is part of the rule)
            Assert.True(zero(Grid(1, (i, j) => i == 1 && j == 1 ? 0.5 : 0)));
            // two triangles on one edge with opposite orientations (DMesh3 accepts it): its directed boundary does not close into a loop (an
            // open span), so the component qualifies, the conservative side
            var twisted = new DMesh3();
            int a = twisted.AppendVertex(new Vector3d(0, 0, 0)), b = twisted.AppendVertex(new Vector3d(1, 0, 0)), c = twisted.AppendVertex(new Vector3d(0, 1, 0)),
                d = twisted.AppendVertex(new Vector3d(0, -1, 0.5));
            twisted.AppendTriangle(a, b, c);
            Assert.True(twisted.AppendTriangle(a, b, d) >= 0);
            Assert.False(zero(twisted));
        }

        [Fact]
        public void TheCap_IsOrientedAgainstTheLoop()
        {
            // an open slab 1 x 1 x t at x 2 .. 3 without its top face (its first vertex on the bottom), t = 2 ulps of 3: capped right, its mean
            // thickness is about 2 ulps, not zero; a cap of the wrong orientation would subtract twice the cap's cone from the first vertex
            // (t / 3 each) and read t / 3, two thirds of an ulp, zero
            double t = 2 * (BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(3.0) + 1) - 3);
            var m = new DMesh3();
            int b0 = m.AppendVertex(new Vector3d(2, 0, 0)), b1 = m.AppendVertex(new Vector3d(3, 0, 0)), b2 = m.AppendVertex(new Vector3d(3, 1, 0)), b3 = m.AppendVertex(new Vector3d(2, 1, 0));
            int t0 = m.AppendVertex(new Vector3d(2, 0, t)), t1 = m.AppendVertex(new Vector3d(3, 0, t)), t2 = m.AppendVertex(new Vector3d(3, 1, t)), t3 = m.AppendVertex(new Vector3d(2, 1, t));
            m.AppendTriangle(b0, b2, b1); m.AppendTriangle(b0, b3, b2);                          // bottom (outward: -z)
            int[] bottom = { b0, b1, b2, b3 }, top = { t0, t1, t2, t3 };
            for (int i = 0; i < 4; ++i) {
                int j = (i + 1) % 4;
                m.AppendTriangle(bottom[i], bottom[j], top[j]); m.AppendTriangle(bottom[i], top[j], top[i]);
            }
            Assert.False(m.IsClosed());
            Assert.False(MeshRobustRepair.CappedZeroVolume(m, m.TriangleIndices().ToArray()));
        }

        // the 3 x 3 unit grid (ids (n + 1) i + j), all z = 0 but (1, 1) at z = 1e-3, its cell (1, 1) flipped: the boundary still closes into one
        // loop, but the four edges between the flipped cell and its neighbours are used twice in one direction. swap: the ids of the grid
        // vertices 0 and 1 swapped
        static DMesh3 FlippedPatch(bool swap)
        {
            const int n = 3;
            Func<int, int> id = g => swap && g < 2 ? 1 - g : g;
            var m = new DMesh3();
            for (int k = 0; k < (n + 1) * (n + 1); ++k) {
                int g = id(k), i = g / (n + 1), j = g % (n + 1);
                m.AppendVertex(new Vector3d(i, j, i == 1 && j == 1 ? 1e-3 : 0));
            }
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    int a0 = (n + 1) * i + j, b0 = a0 + n + 1;
                    int a = id(a0), b = id(b0), a1 = id(a0 + 1), b1 = id(b0 + 1);
                    if (i == 1 && j == 1) {
                        Assert.True(m.AppendTriangle(a, b1, b) >= 0);
                        Assert.True(m.AppendTriangle(a, a1, b1) >= 0);
                    } else {
                        m.AppendTriangle(a, b, b1);
                        m.AppendTriangle(a, b1, a1);
                    }
                }
            return m;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnInconsistentlyOrientedSheet_Qualifies_InEveryOrder(bool swap)
        {
            // review of #2000: with a flipped patch the capped surface is not closed (its shared edges counted twice), so its volume depended on
            // the reference point, the first corner of the first triangle: 46 of 200 orders said zero, and P lost the sheet's 16 positions. An
            // interior edge used twice in one direction now makes the component qualify, as an open span does: in every order. (The volume of
            // the unclosed chain relative to the smallest id is -1/3 of the bump times the cell for the grid's ids, exactly 0 with the ids
            // 0 and 1 swapped: without the check the second would say zero in every order)
            DMesh3 m = FlippedPatch(swap);
            for (int seed = 0; seed < 200; ++seed) {
                DMesh3 q = Permuted(m, seed);
                Assert.False(MeshRobustRepair.CappedZeroVolume(q, q.TriangleIndices().ToArray()), $"order {seed}");
                Assert.Equal(16, MeshRobustRepair.ProvenancePositions(q).Count);
            }
        }

        // the 6 x 6 unit grid, z = delta times a fixed jitter in [-1, 1] per vertex (Random(7), drawn in vertex order); xy: its interior
        // vertices also moved by up to 0.2 in x and y (so the triangle areas, and their sum, are not exact)
        static DMesh3 JitteredGrid(double delta, bool xy = false)
        {
            var rnd = new Random(7);
            var z = new double[7, 7];
            for (int i = 0; i <= 6; ++i)
                for (int j = 0; j <= 6; ++j)
                    z[i, j] = rnd.NextDouble() * 2 - 1;
            DMesh3 m = Grid(6, (i, j) => delta * z[i, j]);
            if (xy)
                foreach (int v in m.VertexIndices()) {
                    Vector3d p = m.GetVertex(v);
                    if (p.x > 0 && p.x < 6 && p.y > 0 && p.y < 6)
                        m.SetVertex(v, new Vector3d(p.x + 0.2 * Math.Sin(3 * v), p.y + 0.2 * Math.Cos(5 * v), p.z));
                }
            return m;
        }

        [Theory]
        // review of #2000 (N1, N2): the capped volume of the jittered sheet within a few ulps of the threshold ulp(6) area, from a bisection
        // of delta (consecutive doubles). There the floating-point filter cannot decide (its margin is about 1e4 times the volume), the
        // exact comparison does: zero up to 4.758098237516506e-15, not zero from the next double. The floating-point comparison
        // 2 |volume| < t alone says "not zero" at 4.758098237516505e-15
        [InlineData(4.758098237516504E-15, true)]
        [InlineData(4.758098237516505E-15, true)]
        [InlineData(4.758098237516506E-15, true)]
        [InlineData(4.7580982375165066E-15, false)]
        [InlineData(4.758098237516507E-15, false)]
        public void NearTheThreshold_TheExactComparisonDecides(double delta, bool zero)
        {
            DMesh3 m = JitteredGrid(delta);
            Assert.Equal(zero, MeshRobustRepair.CappedZeroVolume(m, m.TriangleIndices().ToArray()));
        }

        [Fact]
        public void NearTheThreshold_TheDecisionIsTheSameInEveryOrder()
        {
            // review of #2000 (N1): the grid jittered in x and y too, its decision boundary in delta found by bisection, and the 24 consecutive
            // doubles around it, each in 30 triangle orders. The threshold ulp(largest) area and with it the exact decision follow the last bits
            // of the area sum: summed in the triangle order, some doubles near the boundary flip with the order
            Func<double, bool> zeroAt = d => { DMesh3 g = JitteredGrid(d, true); return MeshRobustRepair.CappedZeroVolume(g, g.TriangleIndices().ToArray()); };
            double lo = 1e-20, hi = 1e-10;
            Assert.True(zeroAt(lo));
            Assert.False(zeroAt(hi));
            while (BitConverter.DoubleToInt64Bits(hi) - BitConverter.DoubleToInt64Bits(lo) > 1) {
                double mid = BitConverter.Int64BitsToDouble((BitConverter.DoubleToInt64Bits(lo) + BitConverter.DoubleToInt64Bits(hi)) / 2);
                if (zeroAt(mid)) lo = mid; else hi = mid;
            }
            long first = BitConverter.DoubleToInt64Bits(lo) - 12;
            for (long k = 0; k < 24; ++k) {
                DMesh3 m = JitteredGrid(BitConverter.Int64BitsToDouble(first + k), true);
                bool zero = MeshRobustRepair.CappedZeroVolume(m, m.TriangleIndices().ToArray());
                for (int seed = 0; seed < 30; ++seed) {
                    DMesh3 q = Permuted(m, seed);
                    Assert.True(zero == MeshRobustRepair.CappedZeroVolume(q, q.TriangleIndices().ToArray()), $"double {k}, order {seed}");
                }
            }
        }

        [Theory]
        // review of #2000 (N3): the 4 x 4 grid without the cells (1, 2) and (2, 1), which touch at the vertex (2, 2) (id 12): one component
        // whose inner boundary is a figure eight through 12. Following the smallest end at 12 it splits into two loops (7 8 13 12, 11 12 17 16);
        // following the largest it is one loop (7 8 13 12 17 16 11 12), fanned from 7. The capped volume is linear in the heights: with z(2, 2)
        // = h and z(3, 3) = -h it is exactly 0 for the two loops (the coefficients of both heights are 1/3 of their link areas, equal) and
        // -h / 3 for the figure eight (the coefficient of 12 drops to 2/3). The decomposition is part of the rule: zero, in every order
        [InlineData(1e-9)]
        [InlineData(1e-3)]
        [InlineData(0.25)]
        public void APinchedBoundary_SplitsAtTheSmallestEnd(double h)
        {
            DMesh3 m = Grid(4, (i, j) => i == 2 && j == 2 ? h : (i == 3 && j == 3 ? -h : 0), (i, j) => (i == 1 && j == 2) || (i == 2 && j == 1));
            var comps = new MeshConnectedComponents(m);
            comps.FindConnectedT();
            Assert.Equal(1, comps.Count);
            Assert.False(m.IsClosed());
            for (int seed = 0; seed < 20; ++seed) {
                DMesh3 q = seed == 0 ? m : Permuted(m, seed);
                Assert.True(MeshRobustRepair.CappedZeroVolume(q, q.TriangleIndices().ToArray()), $"order {seed}");
            }
        }

        [Fact]
        public void TheLargestCoordinate_IsTakenOverAllThreeCorners()
        {
            // a closed tetrahedron whose apex (the largest coordinate, 2.5) is the third corner of every triangle it is in: 0.713 ulp of 2.5,
            // removed; with the largest coordinate of the first two corners only (1.9) it would read 1.43 ulp and stay (review of #2000)
            var tet = new DMesh3();
            int v0 = tet.AppendVertex(new Vector3d(0, 0, 0)), v1 = tet.AppendVertex(new Vector3d(1.9, 0, 0)), v2 = tet.AppendVertex(new Vector3d(0, 1.9, 0)),
                v3 = tet.AppendVertex(new Vector3d(2.5, 0.5, 1.5e-15));
            tet.AppendTriangle(v0, v2, v1); tet.AppendTriangle(v0, v1, v3); tet.AppendTriangle(v1, v2, v3); tet.AppendTriangle(v2, v0, v3);
            Assert.True(tet.IsClosed());
            DMesh3 m = Box(new Vector3d(10.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            MeshEditor.Append(m, tet);
            var log = new List<double>();
            new MeshRobustRepair(new DMesh3()).DropThinComponents(m, out int removed, out _, log);
            Assert.Equal(1, removed);
            Assert.Contains(log, u => Math.Abs(u - 0.713) < 0.01);
        }

        [Fact]
        public void Provenance_IsTheExclusivePositionsOfQualifyingInputComponents()
        {
            // the flat tetrahedron next to the box, judged against different inputs (ProvenancePositions). The input box x 1 .. 2, y 1 .. 2:
            // its corner (2, 1, 0) is the tetrahedron's vertex d, which is the first corner of none of its triangles, so every corner of every
            // triangle is looked at
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, FlatTetrahedron(2));
            var r = new MeshRobustRepair(new DMesh3());
            r.DropThinComponents(m, out int none, out _, null, () => new HashSet<Vector3d>());
            Assert.Equal(1, none);
            DMesh3 closedInput = Box(new Vector3d(1.5, 1.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            // (a) a closed input component there: kept
            r.DropThinComponents(m, out int closedKept, out _, null, () => MeshRobustRepair.ProvenancePositions(closedInput));
            Assert.Equal(0, closedKept);
            // (b) an open one whose capped volume is real (the box without one triangle): kept
            DMesh3 cracked = new DMesh3(closedInput);
            cracked.RemoveTriangle(cracked.TriangleIndices().First());
            r.DropThinComponents(m, out int crackedKept, out _, null, () => MeshRobustRepair.ProvenancePositions(cracked));
            Assert.Equal(0, crackedKept);
            // a flat open sheet there (it caps to zero volume): dropped
            DMesh3 flatSheet = Sheet((u, v) => new Vector3d(1 + u, 1 + v, 0), 2);
            r.DropThinComponents(m, out int sheetGone, out _, null, () => MeshRobustRepair.ProvenancePositions(flatSheet));
            Assert.Equal(1, sheetGone);
            // the closed box and the flat sheet both at (2, 1, 0): the position is shared with a component that does not qualify, it is not in
            // P (exclusive), dropped
            DMesh3 both = new DMesh3(closedInput);
            MeshEditor.Append(both, flatSheet);
            Assert.DoesNotContain(new Vector3d(2, 1, 0), MeshRobustRepair.ProvenancePositions(both));
            Assert.Contains(new Vector3d(1, 1, 1), MeshRobustRepair.ProvenancePositions(both));
            r.DropThinComponents(m, out int sharedGone, out _, null, () => MeshRobustRepair.ProvenancePositions(both));
            Assert.Equal(1, sharedGone);
        }

        // an open sheet of n x n quads over the unit square of (u, v)
        static DMesh3 Sheet(Func<double, double, Vector3d> at, int n)
        {
            var m = new DMesh3();
            var id = new int[n + 1, n + 1];
            for (int i = 0; i <= n; ++i)
                for (int j = 0; j <= n; ++j)
                    id[i, j] = m.AppendVertex(at((double)i / n, (double)j / n));
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        // a closed prism over a bowtie outline (two triangles that meet at a point, opposite orientation: signed volume 0, two real lobes of
        // 0.25 each), height 1, at x0
        static DMesh3 BowtiePrism(double x0)
        {
            var o = new[] { new Vector2d(0, 0), new Vector2d(1, 1), new Vector2d(1, 0), new Vector2d(0, 1) };
            var m = new DMesh3();
            for (int k = 0; k < 2; ++k)
                foreach (Vector2d p in o)
                    m.AppendVertex(new Vector3d(x0 + p.x, p.y, k));
            // (the outline 0-1-2-3 crosses itself; each cap two triangles, (0, 1, 2) and (0, 2, 3) of opposite orientation, walls as quads)
            m.AppendTriangle(0, 2, 1); m.AppendTriangle(0, 3, 2);
            m.AppendTriangle(4, 5, 6); m.AppendTriangle(4, 6, 7);
            for (int i = 0; i < 4; ++i) {
                int j = (i + 1) % 4;
                m.AppendTriangle(i, j, 4 + j);
                m.AppendTriangle(i, 4 + j, 4 + i);
            }
            return m;
        }

        [Fact]
        public void ASelfIntersectingInputComponentOfZeroVolume_IsKept()
        {
            // N2 of the review: a prism over a bowtie outline has signed volume 0 exactly but real lobes; it is a closed component of the input,
            // so whatever the repair stage makes of it is not dropped as zero volume
            DMesh3 prism = BowtiePrism(3);
            Assert.True(prism.IsClosed());
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, prism);
            var r = new MeshRobustRepair(new DMesh3());
            r.DropThinComponents(m, out int removed, out _, null, () => MeshRobustRepair.ProvenancePositions(m));
            Assert.Equal(0, removed);
            // (without provenance the rule alone would remove it)
            r.DropThinComponents(m, out int alone, out _);
            Assert.Equal(1, alone);
            // through the repair: the lobes stay (volume above the box's 1)
            var rr = new MeshRobustRepair(m);
            rr.Apply();
            Assert.Equal(0, rr.ThinComponentsRemoved);
            Assert.True(Invariance.Volume(rr.Mesh) > 1.2, "volume " + Invariance.Volume(rr.Mesh));
        }

        [Fact]
        public void Reuse_TheCountIsReset()
        {
            var r = new MeshRobustRepair(MeshRobustRepairLostOutsideTests.BoxWithSheetThroughTop());
            Assert.True(r.Apply());
            Assert.Equal(1, r.ThinComponentsRemoved);
            r.Mesh = UnitBox();
            Assert.True(r.Apply());
            Assert.Equal(0, r.ThinComponentsRemoved);
            Assert.Equal(0.0, r.ThinComponentsArea);
        }
    }
}
