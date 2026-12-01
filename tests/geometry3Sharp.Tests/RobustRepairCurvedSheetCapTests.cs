using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2011: MeshRobustRepair.CapCurvedSheets, the cap of a qualifying curved open sheet that crosses a solid, before the repair stage. The
    /// repair-level scenes are in RobustRepairCurvedSheetFrameTests.
    /// </summary>
    public class RobustRepairCurvedSheetCapTests
    {
        static DMesh3 Box(Vector3d c, Vector3d half) => new TrivialBox3Generator() { Box = new Box3d(c, half) }.Generate().MakeDMesh();
        static DMesh3 UnitBox() => Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
        static DMesh3 Sheet(Func<double, double, Vector3d> f, int n) => SheetGrid.Sheet(f, n);

        static int Components(DMesh3 m, out int closed)
        {
            var c = new MeshConnectedComponents(m);
            c.FindConnectedT();
            closed = c.Components.Count(k => k.Indices.All(t => {
                Index3i te = m.GetTriEdges(t);
                return !m.IsBoundaryEdge(te.a) && !m.IsBoundaryEdge(te.b) && !m.IsBoundaryEdge(te.c);
            }));
            return c.Count;
        }

        // the unit box and a saddle sheet z = 1 + 0.8 (u - 0.5)(v - 0.5) over its top (6 x 6 quads): the centroid of its boundary is the
        // saddle's centre, a point of the sheet, so its fan meets the sheet
        static DMesh3 BoxWithSaddle()
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(0.2 + 0.6 * u, 0.2 + 0.6 * v, 1.0 + 0.8 * (u - 0.5) * (v - 0.5)), 6));
            return m;
        }

        [Fact]
        public void TheHalfCylinder_IsCappedWithTheFanFromItsCentroid()
        {
            // its loop of 48 vertices: one new vertex at their mean, 48 triangles; then the sheet is closed, and the box is unchanged
            DMesh3 m = RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet();
            int vertices = m.VertexCount, triangles = m.TriangleCount;
            var sheet = Sheet(RobustRepairCurvedSheetFrameTests.HalfCylinder, 12);
            var mean = Vector3d.Zero;
            int boundary = 0;
            foreach (int v in sheet.VertexIndices())
                if (sheet.IsBoundaryVertex(v)) {
                    mean += sheet.GetVertex(v);
                    ++boundary;
                }
            mean /= boundary;
            Assert.Equal(48, boundary);
            Assert.Equal(1, MeshRobustRepair.CapCurvedSheets(m, out int refused));
            Assert.Equal(0, refused);
            Assert.Equal(vertices + 1, m.VertexCount);
            Assert.Equal(triangles + 48, m.TriangleCount);
            int centroid = m.MaxVertexID - 1;
            Assert.True(m.GetVertex(centroid).Distance(mean) < 1e-15, $"{m.GetVertex(centroid)} against {mean}");
            Assert.Equal(48, m.VtxTrianglesItr(centroid).Count());
            Assert.Equal(2, Components(m, out int closed));
            Assert.Equal(2, closed);
            Assert.True(m.IsClosed());
            // (the capped sheet is oriented as the sheet, here inward: its volume -0.0445, the half-cylinder's 0.085 less the part between its
            // flat bottom and the fan, whose centroid lies at z 0.995 above the straight edges at 0.9)
            Assert.InRange(1 - Invariance.Volume(m), 0.044, 0.045);
        }

        [Fact]
        public void ALoopOf3_IsCappedWithItsTriangle()
        {
            // the half-cylinder with one interior triangle removed (above the box): its outer loop gets the fan from its centroid (one new
            // vertex, 48 triangles), the hole of 3 its triangle back (no new vertex)
            DMesh3 m = RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet();
            // (the sheet's triangle at (i, j) = (6, 6), its first: 12 box triangles, then 2 per quad)
            int hole = 12 + 2 * (6 * 12 + 6);
            Index3i removed = m.GetTriangle(hole);
            Assert.True(m.GetTriCentroid(hole).z > 1.1);
            m.RemoveTriangle(hole, false);
            int vertices = m.VertexCount, triangles = m.TriangleCount;
            Assert.Equal(1, MeshRobustRepair.CapCurvedSheets(m, out int refused));
            Assert.Equal(0, refused);
            Assert.Equal(vertices + 1, m.VertexCount);
            Assert.Equal(triangles + 49, m.TriangleCount);
            Assert.True(m.IsClosed());
            Assert.NotEqual(DMesh3.InvalidID, m.FindTriangle(removed.a, removed.b, removed.c));
        }

        [Fact]
        public void OnlyASheetThatCrossesASolid_IsCapped()
        {
            // the half-cylinder alone (no closed component), next to the box (crossing no solid), a flat sheet through the box (left to the
            // zero-volume drop of #1983), and an open tetrahedron through the box (one face missing: a loop of 3, which the repair stage fills
            // with its triangle): none is capped
            DMesh3 alone = Sheet(RobustRepairCurvedSheetFrameTests.HalfCylinder, 12);
            DMesh3 beside = UnitBox();
            MeshEditor.Append(beside, Sheet((u, v) => RobustRepairCurvedSheetFrameTests.HalfCylinder(u, v) + new Vector3d(3, 0, 0), 12));
            DMesh3 flat = UnitBox();
            MeshEditor.Append(flat, Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * u, 0.5 + v), 6));
            DMesh3 tet = UnitBox();
            var t = new DMesh3();
            int a = t.AppendVertex(new Vector3d(0.5, 0.5, 0.5)), b = t.AppendVertex(new Vector3d(1.5, 0.5, 0.5)), c = t.AppendVertex(new Vector3d(0.5, 1.5, 0.5)),
                d = t.AppendVertex(new Vector3d(0.5, 0.5, 1.5));
            t.AppendTriangle(a, c, b); t.AppendTriangle(a, b, d); t.AppendTriangle(b, c, d);
            MeshEditor.Append(tet, t);
            foreach (DMesh3 m in new[] { alone, beside, flat, tet }) {
                int triangles = m.TriangleCount;
                Assert.Equal(0, MeshRobustRepair.CapCurvedSheets(m, out int refused));
                Assert.Equal(0, refused);
                Assert.Equal(triangles, m.TriangleCount);
            }
        }

        [Fact]
        public void AFanThatMeetsTheSheet_IsRefused_TheSheetStaysOpen()
        {
            // the saddle: the cap would meet the sheet (exact check), so it is not added: the mesh is unchanged, counted as refused
            DMesh3 m = BoxWithSaddle();
            DMesh3 before = new DMesh3(m);
            Assert.Equal(0, MeshRobustRepair.CapCurvedSheets(m, out int refused));
            Assert.Equal(1, refused);
            Assert.Equal("", Invariance.Difference(before, m));
        }

        [Fact]
        public void ADegenerateFanTriangle_IsRefused()
        {
            // 3 triangles over the loop P0 .. P4 (not planar) whose vertex mean lies on the line of its edge P0 P1, beyond P1: the fan
            // triangle on that edge has no area (the exact self-intersection test skips such triangles, the cap's own check refuses it)
            var pts = new[] { new Vector3d(0, 0, 0), new Vector3d(2, 0, 0), new Vector3d(2, 1, 1), new Vector3d(1, 2, -1), new Vector3d(6, -3, 0) };
            var sheet = new DMesh3();
            foreach (Vector3d p in pts)
                sheet.AppendVertex(new Vector3d(0.2, 0.5, 0.95) + 0.1 * p);
            // (not the fan from P0, which #1983's cap reverses exactly: a capped volume of 0, a flat sheet)
            sheet.AppendTriangle(1, 2, 3); sheet.AppendTriangle(0, 1, 3); sheet.AppendTriangle(0, 3, 4);
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, sheet);
            DMesh3 before = new DMesh3(m);
            Assert.False(MeshRobustRepair.CappedZeroVolume(sheet, sheet.TriangleIndices().ToArray()));
            Assert.Equal(0, MeshRobustRepair.CapCurvedSheets(m, out int refused));
            Assert.Equal(1, refused);
            Assert.Equal("", Invariance.Difference(before, m));
        }

        [Fact]
        public void ARefusedCap_TheRepairTakesItsFormerPath()
        {
            // through MeshRobustRepair: the saddle is refused (the repair stage fills it, as before), the half-cylinder capped; the results
            // are clean where Apply() is true
            var r = new MeshRobustRepair(BoxWithSaddle());
            bool ok = r.Apply();
            Assert.Equal(0, r.CurvedSheetsCapped);
            Assert.Equal(1, r.CurvedSheetCapsRefused);
            if (ok)
                Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            var c = new MeshRobustRepair(RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet());
            Assert.True(c.Apply());
            Assert.Equal(1, c.CurvedSheetsCapped);
            Assert.Equal(0, c.CurvedSheetCapsRefused);
            // (with RepairF the caller's repair stage owns the fill: nothing is capped)
            var f = new MeshRobustRepair(RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet()) { RepairF = x => new DMesh3(x) };
            f.Apply();
            Assert.Equal(0, f.CurvedSheetsCapped);
            // (reuse: the counts are those of the last Apply())
            c.Mesh = UnitBox();
            Assert.True(c.Apply());
            Assert.Equal(0, c.CurvedSheetsCapped);
            Assert.Equal(0, c.CurvedSheetCapsRefused);
        }

        // the triangles in a random order, the vertex ids kept
        static DMesh3 TrianglesPermuted(DMesh3 m, int seed)
        {
            var r = new DMesh3();
            foreach (int v in m.VertexIndices()) {
                while (r.MaxVertexID < v) r.AppendVertex(Vector3d.Zero);
                r.AppendVertex(m.GetVertex(v));
            }
            var rnd = new Random(seed);
            foreach (int t in m.TriangleIndices().OrderBy(t => rnd.Next()).ToArray()) {
                Index3i tv = m.GetTriangle(t);
                Assert.True(r.AppendTriangle(tv.a, tv.b, tv.c) >= 0);
            }
            return r;
        }

        static HashSet<string> CapTriangles(DMesh3 capped, int firstNew)
        {
            var s = new HashSet<string>();
            foreach (int t in capped.TriangleIndices().Where(t => t >= firstNew)) {
                Index3i tv = capped.GetTriangle(t);
                var p = new[] { capped.GetVertex(tv.a), capped.GetVertex(tv.b), capped.GetVertex(tv.c) };
                int k = Enumerable.Range(0, 3).OrderBy(i => p[i].x).ThenBy(i => p[i].y).ThenBy(i => p[i].z).First();
                s.Add(string.Join(";", Enumerable.Range(0, 3).Select(i => p[(k + i) % 3].ToString("R"))));
            }
            return s;
        }

        [Fact]
        public void TheCap_DoesNotDependOnTheTriangleOrder()
        {
            // the loop and the centroid's sum follow the vertex ids: the same cap, bit for bit, in 20 triangle orders
            DMesh3 m = RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet();
            int first = m.MaxTriangleID;
            DMesh3 c0 = new DMesh3(m);
            MeshRobustRepair.CapCurvedSheets(c0, out _);
            HashSet<string> cap = CapTriangles(c0, first);
            Assert.Equal(48, cap.Count);
            for (int seed = 0; seed < 20; ++seed) {
                DMesh3 q = TrianglesPermuted(m, seed);
                Assert.Equal(1, MeshRobustRepair.CapCurvedSheets(q, out _));
                Assert.True(cap.SetEquals(CapTriangles(q, first)), $"order {seed}");
            }
        }

        [Fact]
        public void TheCap_The2kScales_AreBitIdentical()
        {
            DMesh3 c0 = RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet();
            MeshRobustRepair.CapCurvedSheets(c0, out _);
            foreach (Similarity s in new[] { Similarity.Pow2Small, Similarity.Pow2Large }) {
                DMesh3 m = Invariance.Transformed(RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet(), s);
                Assert.Equal(1, MeshRobustRepair.CapCurvedSheets(m, out _));
                Assert.Equal("", Invariance.Difference(c0, Invariance.MappedBack(m, s)));
            }
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void TheDecision_IsTheSame_EveryFrame(string name)
        {
            // capped (the half-cylinder) and refused (the saddle) in every frame
            Similarity s = Similarity.ByName(name);
            DMesh3 m = Invariance.Transformed(RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet(), s);
            Assert.Equal(1, MeshRobustRepair.CapCurvedSheets(m, out int refused));
            Assert.Equal(0, refused);
            Assert.True(m.IsClosed());
            DMesh3 saddle = Invariance.Transformed(BoxWithSaddle(), s);
            Assert.Equal(0, MeshRobustRepair.CapCurvedSheets(saddle, out refused));
            Assert.Equal(1, refused);
        }
    }
}
