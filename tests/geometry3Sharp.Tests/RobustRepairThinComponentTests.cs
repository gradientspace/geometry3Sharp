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
    /// the rule of #1067: thinner than one ulp of their largest coordinate, decided exactly) and counts them (ThinComponentsRemoved). Real
    /// plates, however thin, are many ulps thick and stay, in every frame and whatever the rounding settings (the review of #2000: a threshold
    /// of the rounding bound dropped them). The geometry of the box + sheet case in every frame, with members of the base only, is in
    /// RobustRepairPseudoSolidFrameTests.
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
        // the result's volume for the 1e-4 plate, as on master: the repair stage's needle rule flattens part of the plate (its 0.6 x 1e-4
        // faces have an aspect ratio of 6000), #2001; the plate is kept (top at 1.7), with 1.57e-5 of its 4.2e-5 above the box
        const double PlateVolumeAsOnMaster = 1.0000156799999997;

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
            Assert.True(Math.Abs(Invariance.Volume(back) - PlateVolumeAsOnMaster) < 2e-7, $"{s.Name}: volume {Invariance.Volume(back)}");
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
            Assert.True(Math.Abs(Invariance.Volume(back) - PlateVolumeAsOnMaster) < 2e-7, "volume " + Invariance.Volume(back));
        }

        [Theory]
        [InlineData(1e-3, 1.00042)]
        [InlineData(1e-4, PlateVolumeAsOnMaster)]
        public void ARealThinSolid_ThroughTheExactResolve_IsKept(double t, double volume)
        {
            // overlapping solids, so the exact resolve decides: plates of 1e-3 (the exact union) and 1e-4 (as on master, see
            // PlateVolumeAsOnMaster) through the box's top face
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

        [Fact]
        public void TheScaleDisparityResult_CarriesTheCount()
        {
            // the far-part scene of RobustRepairScaleDisparityTests (Apply() false with ScaleDisparity and the resolved mesh) with a flat
            // closed tetrahedron at its first part: the resolve that gives that result removed it, and the counts say so
            DMesh3 scene = RobustRepairFarPartTests.Scene(1e8, 2);
            AxisAlignedBox3d first = MeshConnectedComponents.Separate(scene).Select(c => c.CachedBounds).OrderBy(b => b.Min.x).First();
            DMesh3 flat = FlatTetrahedron(0);
            MeshTransforms.Scale(flat, 0.25 * first.Width);
            MeshTransforms.Translate(flat, first.Center);
            MeshEditor.Append(scene, flat);
            var r = new MeshRobustRepair(scene) { PassThroughCleanParts = false };
            Assert.False(r.Apply());
            Assert.Equal(MeshRobustRepair.ScaleDisparity, r.ResultReason);
            Assert.Equal(1, r.ThinComponentsRemoved);
            Assert.True(r.ThinComponentsArea > 0);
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
