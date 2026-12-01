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
            int before = m.TriangleCount;
            DMesh3 r = MeshRobustRepair.WithoutFlatSheets(m);
            Assert.NotSame(m, r);
            Assert.Equal(m.TriangleCount - flat.TriangleCount, r.TriangleCount);
            Assert.Equal(3, Components(r));
            Assert.Equal(before, m.TriangleCount);     // (the input is not changed)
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

        // a coin of radius 10 and height 1 (review of #2010): an open band of 24 quads and two flat end caps that meet it at T-junctions (each
        // cap fans from its centre to the band's 24 vertices and the 24 midpoints of its edges), so they share no edge with the band and each
        // is a component of its own. Its centre at c
        internal static DMesh3 Coin(Vector3d c)
        {
            const int n = 24;
            var m = new DMesh3();
            Func<int, double, Vector3d> ring = (k, z) => c + new Vector3d(10 * Math.Cos(2 * Math.PI * k / n), 10 * Math.Sin(2 * Math.PI * k / n), z);
            var lo = new int[n];
            var hi = new int[n];
            for (int k = 0; k < n; ++k) {
                lo[k] = m.AppendVertex(ring(k, 0));
                hi[k] = m.AppendVertex(ring(k, 1));
            }
            for (int k = 0; k < n; ++k) {
                int j = (k + 1) % n;
                m.AppendTriangle(lo[k], lo[j], hi[j]);
                m.AppendTriangle(lo[k], hi[j], hi[k]);
            }
            foreach (double z in new[] { 0.0, 1.0 }) {
                var rim = new List<int>();
                for (int k = 0; k < n; ++k) {
                    rim.Add(m.AppendVertex(ring(k, z)));
                    rim.Add(m.AppendVertex(0.5 * (ring(k, z) + ring((k + 1) % n, z))));
                }
                int centre = m.AppendVertex(c + new Vector3d(0, 0, z));
                for (int k = 0; k < rim.Count; ++k) {
                    int a = rim[k], b = rim[(k + 1) % rim.Count];
                    if (z == 0) m.AppendTriangle(centre, b, a); else m.AppendTriangle(centre, a, b);
                }
            }
            return m;
        }

        [Fact]
        public void TheFlatFacesOfASolid_AreKept()
        {
            // the coin's caps are flat open components, but their boundaries lie on the band (all their boundary vertices): faces of the solid,
            // kept, so the reference keeps the coin (left out, the winding number inside the band alone is far below 0.5: no solid, and any
            // result would pass the volume check). As given and as Apply() reads it (the welded, oriented copy)
            DMesh3 coin = Coin(Vector3d.Zero);
            Assert.Equal(3, Components(coin));
            Assert.Same(coin, MeshRobustRepair.WithoutFlatSheets(coin));
            DMesh3 welded = MeshRobustRepair.OrientedReference(coin) ?? coin;
            Assert.Equal(3, Components(welded));
            Assert.Same(welded, MeshRobustRepair.WithoutFlatSheets(welded));
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(welded, coin, 0.99, out double iou), $"{iou}");
            // next to the box with the two crossing sheets: the sheets go, the coin's caps stay
            DMesh3 both = RobustRepairCrossingSheetsFrameTests.BoxWithTwoCrossingSheets();
            int sheets = both.TriangleCount - 12;
            MeshEditor.Append(both, Coin(new Vector3d(30, 0, 0)));
            Assert.Equal(both.TriangleCount - sheets, MeshRobustRepair.WithoutFlatSheets(both).TriangleCount);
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
