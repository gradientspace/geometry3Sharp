using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// MeshRobustRepair.LostOutsideArea / LostOutsideShare (#1479): the part of the lost area that lies outside the result's solid. Dropped
    /// inside the solid (an interior wall, a part inside a part) is by design; outside it the surface is gone (an open sheet through a solid,
    /// docs/research/ROBUST_REPAIR_AREA_LOSS_2026-11.md section 7 class c). Plus the reproducers of class b of that note (a closed box with part of
    /// its triangles reversed), which the repair now keeps whole: pinned here.
    /// </summary>
    public class MeshRobustRepairLostOutsideTests
    {
        static DMesh3 Box(Vector3d c, Vector3d half) { return new TrivialBox3Generator() { Box = new Box3d(c, half) }.Generate().MakeDMesh(); }
        static DMesh3 UnitBox() { return Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(.5, .5, .5)); }

        // an open sheet of n x n quads over the unit square (u, v) -> at(u, v)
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

        // the unit box (area 6) and an open sheet through its top face: x = 0.5, y in [0.25, 0.75], z in [0.25, 1.75] (area 0.75: 0.375 inside the
        // box, 0.375 above it). The exact resolve keeps the box (the sheet has winding number 1/2 on itself, no solid)
        internal static DMesh3 BoxWithSheetThroughTop()
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * u, 0.25 + 1.5 * v), 12));
            return m;
        }

        // the unit box and a slab that fills it from wall to wall (its two large faces, area 2, are interior walls)
        static DMesh3 BoxWithWall()
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(.5, .05, .5)));
            return m;
        }

        // the unit box and an open sheet of area 1 standing on its face x = 1 (all of it outside the solid)
        static DMesh3 BoxWithFin()
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(1 + u, 0.5, v), 4));
            return m;
        }

        static MeshRobustRepair Run(DMesh3 mesh, Action<MeshRobustRepair> configure = null)
        {
            var r = new MeshRobustRepair(mesh) { MeasureLostArea = true };
            configure?.Invoke(r);
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            return r;
        }

        [Fact]
        public void SheetThroughASolid_ThePartOutside_IsLostOutside_ThePartInside_IsNot()
        {
            DMesh3 given = BoxWithSheetThroughTop();
            var r = Run(given);
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            Assert.Equal(6.0, MeshMeasurements.AreaT(r.Mesh, r.Mesh.TriangleIndices()), 9);       // the solid is the box
            // the sheet is lost (but for the samples within the tolerance of the box's top face), half of it outside the box
            double total = 6.75;
            Assert.Equal(0.75, r.LostArea, 9);
            Assert.Equal(0.375, r.LostOutsideArea, 9);
            Assert.Equal(r.LostOutsideArea / total, r.LostOutsideShare, 12);
            Assert.True(r.LostOutsideArea < r.LostArea);
        }

        [Fact]
        public void InteriorWall_IsLost_ButNotOutside()
        {
            var r = Run(BoxWithWall());
            Assert.Equal(2.0, r.LostArea, 9);
            Assert.Equal(0.0, r.LostOutsideArea);
            Assert.Equal(0.0, r.LostOutsideShare);
        }

        [Fact]
        public void FinOutside_IsLostOutside_Whole()
        {
            DMesh3 given = BoxWithFin();
            var r = Run(given);
            Assert.Equal(1.0, r.LostArea, 9);
            Assert.Equal(r.LostArea, r.LostOutsideArea);
            Assert.Equal(1.0 / 7.0, r.LostOutsideShare, 9);
        }

        [Fact]
        public void Measure_EmptyResult_EverythingLostIsOutside_ParallelEqualsSerial()
        {
            DMesh3 input = BoxWithSheetThroughTop();
            var none = MeshRobustRepairLostArea.Measure(input, new DMesh3(), 1e-6);
            Assert.Equal(none.InputArea, none.LostArea, 12);
            Assert.Equal(none.LostArea, none.LostOutsideArea);
            var par = MeshRobustRepairLostArea.Measure(input, UnitBox(), 1e-6, true);
            var ser = MeshRobustRepairLostArea.Measure(input, UnitBox(), 1e-6, false);
            Assert.Equal(BitConverter.DoubleToInt64Bits(par.LostOutsideArea), BitConverter.DoubleToInt64Bits(ser.LostOutsideArea));
            Assert.Equal(0.375, par.LostOutsideArea, 9);
        }

        [Fact]
        public void Measure_ATriangleThroughTheSolidsFace_CountsOnlyItsSamplesOutside()
        {
            // one triangle in the plane x = 0.5 from z = 0.5 to an apex at z = 1.5: its top quarter sticks out of the unit box. Every sample is lost
            // (none within the tolerance of the box), and the outside part is its share of samples above z = 1, not the whole triangle
            Vector3d a = new Vector3d(0.5, 0.25, 0.5), b = new Vector3d(0.5, 0.75, 0.5), c = new Vector3d(0.5, 0.5, 1.5);
            var input = new DMesh3();
            input.AppendTriangle(input.AppendVertex(a), input.AppendVertex(b), input.AppendVertex(c));
            Vector3d[] samples = MeshRobustRepairLostArea.SamplePoints(a, b, c, MeshRobustRepairLostArea.SubdivisionsFor(1));
            int above = samples.Count(q => q.z > 1);
            Assert.InRange(above, 1, samples.Length - 1);
            var rep = MeshRobustRepairLostArea.Measure(input, UnitBox(), 1e-3);
            Assert.Equal(0.25, rep.LostArea, 12);
            Assert.Equal(0.25 * above / samples.Length, rep.LostOutsideArea, 12);
        }

        [Fact]
        public void Measure_KeptAndLostSamplesMixed_TheOutsideFlagsFollowTheLostSamples()
        {
            // the unit box's 12 triangles (kept: on the result) first, then the triangle through its top face (all lost): the flags of the lost
            // samples are indexed by lost sample, not by sample
            Vector3d a = new Vector3d(0.5, 0.25, 0.5), b = new Vector3d(0.5, 0.75, 0.5), c = new Vector3d(0.5, 0.5, 1.5);
            DMesh3 input = UnitBox();
            input.AppendTriangle(input.AppendVertex(a), input.AppendVertex(b), input.AppendVertex(c));
            int k = MeshRobustRepairLostArea.SubdivisionsOf(0.25, 6.25 / 13, MeshRobustRepairLostArea.SubdivisionsFor(13));
            Vector3d[] samples = MeshRobustRepairLostArea.SamplePoints(a, b, c, k);
            int above = samples.Count(q => q.z > 1);
            Assert.InRange(above, 1, samples.Length - 1);
            var rep = MeshRobustRepairLostArea.Measure(input, UnitBox(), 1e-3);
            Assert.Equal(0.25, rep.LostArea, 12);
            Assert.Equal(0.25 * above / samples.Length, rep.LostOutsideArea, 12);
        }

        [Fact]
        public void Measure_AcrossBatches_ParallelEqualsSerial()
        {
            // a sheet of 3200 triangles through the box's top face (16 samples each: more than one batch of samples), its triangles in the order
            // of increasing height: the first batch is mostly inside the box, the second mostly above it
            DMesh3 input = UnitBox();
            MeshEditor.Append(input, Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * v, 0.25 + 1.5 * u), 40));
            var par = MeshRobustRepairLostArea.Measure(input, UnitBox(), 1e-6, true);
            var ser = MeshRobustRepairLostArea.Measure(input, UnitBox(), 1e-6, false);
            Assert.True(par.Samples > par.PeakBatchSamples, "more than one batch");
            Assert.Equal(0.75, par.LostArea, 9);
            Assert.Equal(0.375, par.LostOutsideArea, 9);
            Assert.Equal(BitConverter.DoubleToInt64Bits(par.LostOutsideArea), BitConverter.DoubleToInt64Bits(ser.LostOutsideArea));
        }

        [Fact]
        public void Off_NaN_AndReuseResets()
        {
            var off = new MeshRobustRepair(BoxWithSheetThroughTop());
            Assert.True(off.Apply());
            Assert.True(double.IsNaN(off.LostOutsideArea) && double.IsNaN(off.LostOutsideShare));
            var r = new MeshRobustRepair(BoxWithSheetThroughTop()) { MeasureLostArea = true };
            Assert.True(r.Apply());
            double first = r.LostOutsideArea;
            r.Mesh = BoxWithSheetThroughTop();
            Assert.True(r.Apply());
            Assert.Equal(BitConverter.DoubleToInt64Bits(first), BitConverter.DoubleToInt64Bits(r.LostOutsideArea));
            r.MeasureLostArea = false;
            r.Mesh = BoxWithSheetThroughTop();
            Assert.True(r.Apply());
            Assert.True(double.IsNaN(r.LostOutsideArea) && double.IsNaN(r.LostOutsideShare));
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Invariance_LostOutside(string name)
        {
            Similarity s = Similarity.ByName(name);
            var b = Run(BoxWithSheetThroughTop());
            var r = Run(Invariance.Transformed(BoxWithSheetThroughTop(), s));
            Assert.Equal(b.ResultPath, r.ResultPath);
            if (s.IsExact) {
                Assert.Equal(BitConverter.DoubleToInt64Bits(b.LostOutsideShare), BitConverter.DoubleToInt64Bits(r.LostOutsideShare));
                Assert.Equal(BitConverter.DoubleToInt64Bits(b.LostOutsideArea * s.Scale * s.Scale), BitConverter.DoubleToInt64Bits(r.LostOutsideArea));
            } else {
                // (the repair's own result is not the same in every frame: in the rotated frames it keeps part of the sheet, which this report
                // then does not count as lost; so the report is compared on the same result, mapped into the frame)
                DMesh3 input = Invariance.Transformed(BoxWithSheetThroughTop(), s), result = Invariance.Transformed(b.Mesh, s);
                var m = MeshRobustRepairLostArea.Measure(input, result, b.UsedLostAreaTolerance * s.Scale);
                Assert.True(Math.Abs(b.LostOutsideShare - m.LostOutsideArea / m.InputArea) <= 1e-6 * b.LostOutsideShare, $"{s.Name}: {m.LostOutsideArea / m.InputArea} against {b.LostOutsideShare}");
                Assert.True(r.LostOutsideArea <= r.LostArea);
            }
        }

        // ---- class b of the note: a closed box with reversed triangles (geometry closed and fine, orientation inconsistent) ----

        // a 16 x 10 x 6 box of unit quads (1264 triangles)
        static DMesh3 GridBox() { return AlphaWrapFeaturePassTests.PolyCube(16, 10, 6, (x, y, z) => true); }

        static void FlipShare(DMesh3 m, double share, int seed)
        {
            var rnd = new Random(seed);
            foreach (int t in m.TriangleIndices().ToList()) if (rnd.NextDouble() < share) m.ReverseTriOrientation(t);
        }

        internal static DMesh3 FlippedClosed() { DMesh3 b = GridBox(); FlipShare(b, 0.33, 3); return b; }

        internal static DMesh3 FlippedHole()
        {
            DMesh3 b = GridBox();
            // a hole of 6 quads in the middle of the top face
            foreach (int t in b.TriangleIndices().ToList()) {
                Vector3d c = b.GetTriCentroid(t);
                if (c.z > 5.99 && c.x > 6.5 && c.x < 9.5 && c.y > 4 && c.y < 6) b.RemoveTriangle(t);
            }
            FlipShare(b, 0.33, 3);
            return b;
        }

        internal static DMesh3 BoxFlippedXFaces()
        {
            DMesh3 b = GridBox();
            foreach (int t in b.TriangleIndices().ToList()) if (Math.Abs(b.GetTriNormal(t).x) > 0.99) b.ReverseTriOrientation(t);
            return b;
        }

        [Theory]
        [InlineData("flipped_closed")]
        [InlineData("flipped_hole")]
        [InlineData("box_flipped_x_faces")]
        public void ReversedTriangles_TheRepairKeepsTheBox_NothingLost(string name)
        {
            DMesh3 given = name == "flipped_closed" ? FlippedClosed() : name == "flipped_hole" ? FlippedHole() : BoxFlippedXFaces();
            Assert.True(MeshRepairMetrics.InconsistentlyOrientedEdges(given) > 0);
            var r = Run(given);
            // the repair stage orients the box (and closes the hole): no fallback to Solidify or the wrap, which lost 47 % of this box and added 56 %
            Assert.Equal(MeshRobustRepair.ResultPaths.Repair, r.ResultPath);
            Assert.Equal(0.0, r.LostArea);
            Assert.Equal(0.0, r.LostOutsideArea);
            Assert.True(r.Mesh.IsClosed());
            Assert.Equal(0, MeshRepairMetrics.InconsistentlyOrientedEdges(r.Mesh));
            Assert.Equal(960.0, Math.Abs(Invariance.Volume(r.Mesh)), 6);
            Assert.Equal(632.0, MeshMeasurements.AreaT(r.Mesh, r.Mesh.TriangleIndices()), 6);
        }
    }
}
