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
            // the box (closed), a flat sheet through its top (it crosses the box's solid), a flat sheet far from it (it crosses no solid), a
            // curved half-cylinder sheet (capped: a real volume) and a cube without one triangle (capped: the cube): only the flat sheet
            // through the box goes
            DMesh3 m = UnitBox();
            DMesh3 flat = Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * u, 0.5 + v), 4);
            DMesh3 far = Sheet((u, v) => new Vector3d(3, u, v), 4);
            DMesh3 curved = Sheet((u, v) => new Vector3d(5.5 + 0.3 * Math.Cos(Math.PI * u), 0.6 * v, 0.3 * Math.Sin(Math.PI * u)), 6);
            DMesh3 cracked = Box(new Vector3d(8.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            cracked.RemoveTriangle(cracked.TriangleIndices().First());
            MeshEditor.Append(m, flat);
            MeshEditor.Append(m, far);
            MeshEditor.Append(m, curved);
            MeshEditor.Append(m, cracked);
            int before = m.TriangleCount;
            DMesh3 r = MeshRobustRepair.WithoutFlatSheets(m);
            Assert.NotSame(m, r);
            Assert.Equal(m.TriangleCount - flat.TriangleCount, r.TriangleCount);
            Assert.Equal(4, Components(r));
            Assert.Equal(before, m.TriangleCount);     // (the input is not changed)
            Assert.Equal(5, Components(m));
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
        // is a component of its own. Its centre at c; capGap: the caps moved that far off the band (out along z); zeroEdges: each rim vertex
        // of the caps doubled (an edge of length 0)
        internal static DMesh3 Coin(Vector3d c, double capGap = 0, bool zeroEdges = false)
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
            foreach (double z in new[] { -capGap, 1 + capGap }) {
                var rim = new List<int>();
                for (int k = 0; k < n; ++k) {
                    rim.Add(m.AppendVertex(ring(k, z)));
                    if (zeroEdges)
                        rim.Add(m.AppendVertex(ring(k, z)));
                    rim.Add(m.AppendVertex(0.5 * (ring(k, z) + ring((k + 1) % n, z))));
                }
                int centre = m.AppendVertex(c + new Vector3d(0, 0, z));
                for (int k = 0; k < rim.Count; ++k) {
                    int a = rim[k], b = rim[(k + 1) % rim.Count];
                    if (z < 0.5) m.AppendTriangle(centre, b, a); else m.AppendTriangle(centre, a, b);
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

        // a unit cube centred at c as a polygon soup (second review of #2010): 6 separate faces of 8 x 8 quads, each pulled gap in from its
        // edges, outward
        static DMesh3 SoupCube(Vector3d c, double gap)
        {
            var m = new DMesh3();
            double a = 0.5 - gap;
            for (int axis = 0; axis < 3; ++axis)
                foreach (double side in new[] { -0.5, 0.5 }) {
                    int u = (axis + 1) % 3, w = (axis + 2) % 3;
                    DMesh3 face = RobustRepairCrossingSheetsFrameTests.Sheet((s, t) => {
                        var p = new Vector3d();
                        p[axis] = side;
                        p[u] = -a + 2 * a * s;
                        p[w] = -a + 2 * a * t;
                        return c + p;
                    }, 8);
                    if ((face.GetTriNormal(0)[axis] > 0) != (side > 0))
                        face.ReverseOrientation(false);
                    MeshEditor.Append(m, face);
                }
            return m;
        }

        // a closed cylinder of radius 10 from z0 to z1 about c (24 sides, the caps fan to the band's vertices)
        static DMesh3 Cylinder(Vector3d c, double z0, double z1)
        {
            const int n = 24;
            var m = new DMesh3();
            var lo = new int[n];
            var hi = new int[n];
            for (int k = 0; k < n; ++k) {
                var d = new Vector3d(10 * Math.Cos(2 * Math.PI * k / n), 10 * Math.Sin(2 * Math.PI * k / n), 0);
                lo[k] = m.AppendVertex(c + d + new Vector3d(0, 0, z0));
                hi[k] = m.AppendVertex(c + d + new Vector3d(0, 0, z1));
            }
            int bottom = m.AppendVertex(c + new Vector3d(0, 0, z0)), top = m.AppendVertex(c + new Vector3d(0, 0, z1));
            for (int k = 0; k < n; ++k) {
                int j = (k + 1) % n;
                m.AppendTriangle(lo[k], lo[j], hi[j]);
                m.AppendTriangle(lo[k], hi[j], hi[k]);
                m.AppendTriangle(bottom, lo[j], lo[k]);
                m.AppendTriangle(top, hi[k], hi[j]);
            }
            Assert.True(m.IsClosed());
            if (Invariance.Volume(m) < 0) m.ReverseOrientation(false);
            return m;
        }

        // the input's solid as Apply() reads it, against a result: whether the volume IoU is at least 0.99
        static bool Accepted(DMesh3 input, DMesh3 result, out double iou)
        {
            DMesh3 reference = MeshRobustRepair.WithoutFlatSheets(MeshRobustRepair.OrientedReference(input) ?? input);
            return MeshRepairMetrics.VolumeIoUAtLeast(reference, result, 0.99, out iou);
        }

        [Theory]
        [InlineData(0.002)]
        [InlineData(0.02)]
        public void ASoupCubeWithGaps_KeepsItsReference(double gap)
        {
            // second review of #2010: the unit box and, at (5, 0.5, 0.5), a unit cube of 6 separate flat faces with gaps. The faces cross no
            // solid, so they stay: a result that lost the cube is refused, one that kept it is accepted
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, SoupCube(new Vector3d(5, 0.5, 0.5), gap));
            Assert.Same(m, MeshRobustRepair.WithoutFlatSheets(m));
            DMesh3 welded = MeshRobustRepair.OrientedReference(m) ?? m;
            Assert.Equal(welded.TriangleCount, MeshRobustRepair.WithoutFlatSheets(welded).TriangleCount);
            Assert.False(Accepted(m, UnitBox(), out double lossy), $"box alone: {lossy}");
            DMesh3 both = UnitBox();
            MeshEditor.Append(both, Box(new Vector3d(5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)));
            Assert.True(Accepted(m, both, out double kept), $"box and cube: {kept}");
        }

        [Fact]
        public void ACoinWithGaps_KeepsItsReference()
        {
            // the coin's caps 0.05 off the band, next to a box: the caps cross no solid and stay; the coin lost is refused, the coin kept
            // (a closed cylinder) is accepted
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Coin(new Vector3d(30, 0, 0), 0.05));
            Assert.Same(m, MeshRobustRepair.WithoutFlatSheets(m));
            Assert.False(Accepted(m, UnitBox(), out double lossy), $"box alone: {lossy}");
            DMesh3 both = UnitBox();
            MeshEditor.Append(both, Cylinder(new Vector3d(30, 0, 0), -0.05, 1.05));
            Assert.True(Accepted(m, both, out double kept), $"box and coin: {kept}");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ACoinThroughABox_KeepsItsCaps(bool zeroEdges)
        {
            // the coin through a box at its rim: its caps cross the box's solid, but their boundaries lie on the band (faces of the coin),
            // also where each rim vertex is doubled (an edge of length 0: the tolerance is taken from the shortest edge of positive length)
            DMesh3 m = Box(new Vector3d(10, 0, 0.5), new Vector3d(2, 2, 2));
            MeshEditor.Append(m, Coin(Vector3d.Zero, 0, zeroEdges));
            Assert.Same(m, MeshRobustRepair.WithoutFlatSheets(m));
        }

        // the unit box, a flat sheet x = 0.5, y 0.25 .. 0.75, z 0.5 .. 1.5 (10 x 10 quads, 40 boundary vertices) through its top, and slabs
        // gap off the sheet's top edge (11 boundary vertices) and its sides (y = 0.25 and 0.75) from z = sideFrom up (5 more vertices each from
        // 1.0); left, right: which sides
        static DMesh3 SheetAndSlabs(double gap, double sideFrom, bool left, bool right, out int sheetTriangles)
        {
            DMesh3 m = UnitBox();
            DMesh3 sheet = RobustRepairCrossingSheetsFrameTests.Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * u, 0.5 + v), 10);
            sheetTriangles = sheet.TriangleCount;
            MeshEditor.Append(m, sheet);
            MeshEditor.Append(m, Box(new Vector3d(0.5, 0.5, 1.6 + gap), new Vector3d(0.1, 0.3, 0.1)));
            double h = (1.5 - sideFrom) / 2;
            if (left)
                MeshEditor.Append(m, Box(new Vector3d(0.5, 0.175 - gap, sideFrom + h), new Vector3d(0.1, 0.075, h)));
            if (right)
                MeshEditor.Append(m, Box(new Vector3d(0.5, 0.825 + gap, sideFrom + h), new Vector3d(0.1, 0.075, h)));
            return m;
        }

        [Theory]
        // the sheet crosses the box; on the slabs with 21 of its 40 boundary vertices (top and both sides from z = 1): a face, kept; with 16
        // (top and one side): free, left out
        [InlineData(true, true)]
        [InlineData(true, false)]
        public void AFace_HasHalfItsBoundaryOnOtherComponents(bool left, bool right)
        {
            DMesh3 m = SheetAndSlabs(0, 1.0, left, right, out int sheet);
            DMesh3 r = MeshRobustRepair.WithoutFlatSheets(m);
            if (left && right)
                Assert.Same(m, r);
            else
                Assert.Equal(m.TriangleCount - sheet, r.TriangleCount);
        }

        [Fact]
        public void AFlatSheetInsideASolid_IsKept()
        {
            // a flat sheet wholly inside the box (an interior wall) has no vertex outside it: it crosses no solid, kept
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * u, 0.25 + 0.5 * v), 4));
            Assert.Same(m, MeshRobustRepair.WithoutFlatSheets(m));
        }

        [Fact]
        public void OnAComponent_IsWithinAHundredthOfTheEdge()
        {
            // the slabs 0.03 off the sheet's top and whole sides (31 of 40 boundary vertices within 0.03; the shortest edge there is 0.05, so
            // the tolerance is 0.0005): not on them, the sheet is left out
            DMesh3 m = SheetAndSlabs(0.03, 0.5, true, true, out int sheet);
            Assert.Equal(m.TriangleCount - sheet, MeshRobustRepair.WithoutFlatSheets(m).TriangleCount);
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
