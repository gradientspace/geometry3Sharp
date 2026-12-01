using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2010: MeshRobustRepair.WithoutFlatSheets, the input's solid of the volume checks without its flat open components (those whose capped
    /// volume is numerically zero, MeshRobustRepair.CappedZeroVolume). The repair-level scene is in RobustRepairCrossingSheetsFrameTests.
    /// </summary>
    public class RobustRepairFlatSheetReferenceTests
    {
        static DMesh3 Box(Vector3d c, Vector3d half) => new TrivialBox3Generator() { Box = new Box3d(c, half) }.Generate().MakeDMesh();
        static DMesh3 UnitBox() => Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
        static DMesh3 Sheet(Func<double, double, Vector3d> f, int n) => RobustRepairCrossingSheetsFrameTests.Sheet(f, n);

        static int Components(DMesh3 m)
        {
            var c = new MeshConnectedComponents(m);
            c.FindConnectedT();
            return c.Count;
        }

        [Fact]
        public void OnlyTheFlatOpenComponents_AreLeftOut()
        {
            // the box (closed), a flat sheet, a curved half-cylinder sheet (capped: a real volume) and a cube without one triangle (capped: the
            // cube): only the flat sheet goes
            DMesh3 m = UnitBox();
            DMesh3 flat = Sheet((u, v) => new Vector3d(3, u, v), 4);
            DMesh3 curved = Sheet((u, v) => new Vector3d(5.5 + 0.3 * Math.Cos(Math.PI * u), 0.6 * v, 0.3 * Math.Sin(Math.PI * u)), 6);
            DMesh3 cracked = Box(new Vector3d(8.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            cracked.RemoveTriangle(cracked.TriangleIndices().First());
            MeshEditor.Append(m, flat);
            MeshEditor.Append(m, curved);
            MeshEditor.Append(m, cracked);
            DMesh3 r = MeshRobustRepair.WithoutFlatSheets(m);
            Assert.NotSame(m, r);
            Assert.Equal(m.TriangleCount - flat.TriangleCount, r.TriangleCount);
            Assert.Equal(3, Components(r));
            Assert.Equal(m.TriangleCount, m.TriangleCount);     // (the input is not changed)
            Assert.Equal(4, Components(m));
            // the triangles kept are the input's, with their ids
            foreach (int t in r.TriangleIndices())
                Assert.Equal(m.GetTriangle(t), r.GetTriangle(t));
        }

        [Fact]
        public void NothingToLeaveOut_GivesTheInputItself()
        {
            // closed (no boundary edge), open but not flat (a curved sheet), and nothing but flat sheets (no solid either way)
            DMesh3 closed = UnitBox();
            Assert.Same(closed, MeshRobustRepair.WithoutFlatSheets(closed));
            DMesh3 curved = UnitBox();
            MeshEditor.Append(curved, Sheet((u, v) => new Vector3d(0.5 + 0.3 * Math.Cos(Math.PI * u), 0.2 + 0.6 * v, 0.9 + 0.3 * Math.Sin(Math.PI * u)), 6));
            Assert.Same(curved, MeshRobustRepair.WithoutFlatSheets(curved));
            DMesh3 sheets = Sheet((u, v) => new Vector3d(u, v, 0), 3);
            MeshEditor.Append(sheets, Sheet((u, v) => new Vector3d(u, 0.5, v), 3));
            Assert.Same(sheets, MeshRobustRepair.WithoutFlatSheets(sheets));
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void TheCrossingSheets_AreLeftOut_EveryFrame(string name)
        {
            // the two crossing sheets are flat in every frame (sub-ulp in the rotated ones: the rule of #1067), so the reference is the box,
            // and the box's IoU against it is 1 (against the input with the sheets, 0.94: the wedge between them)
            Similarity s = Similarity.ByName(name);
            DMesh3 m = Invariance.Transformed(RobustRepairCrossingSheetsFrameTests.BoxWithTwoCrossingSheets(), s);
            DMesh3 r = MeshRobustRepair.WithoutFlatSheets(m);
            Assert.Equal(12, r.TriangleCount);
            Assert.Equal(1, Components(r));
            DMesh3 box = Invariance.Transformed(UnitBox(), s);
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(r, box, 0.999, out double iou), $"{name}: {iou}");
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(m, box, 0.99, out double wedge), $"{name}: {wedge}");
            Assert.InRange(wedge, 0.9, 0.96);
        }
    }
}
