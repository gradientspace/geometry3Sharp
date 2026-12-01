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
        static DMesh3 Sheet(Func<double, double, Vector3d> f, int n) => RobustRepairCrossingSheetsFrameTests.Sheet(f, n);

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

        // a cylinder of radius 0.3 about (0.5, 0.5), z 0.8 .. 1.3, through the box's top, stored apart (review of #2011): its open tube (24 x 4
        // quads) and two flat end disks with their own rim vertices at the tube's rim positions
        static DMesh3 BoxWithTubeAndDisks()
        {
            DMesh3 m = UnitBox();
            Func<double, double, Vector3d> tube = (u, v) => new Vector3d(0.5 + 0.3 * Math.Cos(2 * Math.PI * u), 0.5 + 0.3 * Math.Sin(2 * Math.PI * u), 0.8 + 0.5 * v);
            var t = new DMesh3();
            const int n = 24;
            for (int i = 0; i < n; ++i)
                for (int j = 0; j <= 4; ++j)
                    t.AppendVertex(tube((double)i / n, j / 4.0));
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < 4; ++j) {
                    int a = 5 * i + j, b = 5 * ((i + 1) % n) + j;
                    t.AppendTriangle(a, b, b + 1);
                    t.AppendTriangle(a, b + 1, a + 1);
                }
            MeshEditor.Append(m, t);
            foreach (double v in new[] { 0.0, 1.0 }) {
                var d = new DMesh3();
                int centre = d.AppendVertex(new Vector3d(0.5, 0.5, 0.8 + 0.5 * v));
                var rim = new int[n];
                for (int i = 0; i < n; ++i)
                    rim[i] = d.AppendVertex(tube((double)i / n, v));
                for (int i = 0; i < n; ++i)
                    if (v == 0) d.AppendTriangle(centre, rim[(i + 1) % n], rim[i]); else d.AppendTriangle(centre, rim[i], rim[(i + 1) % n]);
                MeshEditor.Append(m, d);
            }
            return m;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void APatchOfASolidStoredApart_IsNotCapped(string name)
        {
            // the tube qualifies and crosses the box, but its rims lie on the end disks: the repair stage joins them (its weld), the cap would
            // close the tube on its own, a second disk on each end. Not capped, in every frame
            Similarity s = Similarity.ByName(name);
            DMesh3 m = Invariance.Transformed(BoxWithTubeAndDisks(), s);
            DMesh3 before = new DMesh3(m);
            Assert.Equal(0, MeshRobustRepair.CapCurvedSheets(m, out int refused));
            Assert.Equal(0, refused);
            Assert.Equal("", Invariance.Difference(before, m));
        }

        [Fact]
        public void TwoSheets_AreBothCapped()
        {
            // the half-cylinder on the box and a second one on a box at x 3: two caps, two new vertices
            DMesh3 m = RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet();
            MeshEditor.Append(m, Box(new Vector3d(3.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)));
            MeshEditor.Append(m, Sheet((u, v) => RobustRepairCurvedSheetFrameTests.HalfCylinder(u, v) + new Vector3d(3, 0, 0), 12));
            int vertices = m.VertexCount, triangles = m.TriangleCount;
            Assert.Equal(2, MeshRobustRepair.CapCurvedSheets(m, out int refused));
            Assert.Equal(0, refused);
            Assert.Equal(vertices + 2, m.VertexCount);
            Assert.Equal(triangles + 96, m.TriangleCount);
            Assert.True(m.IsClosed());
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
            // through MeshRobustRepair: the saddle is refused, the repair stage fills it as before; the result is clean
            var r = new MeshRobustRepair(BoxWithSaddle());
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal(0, r.CurvedSheetsCapped);
            Assert.Equal(1, r.CurvedSheetCapsRefused);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.True(r.Mesh.IsClosed());
        }

        [Fact]
        public void TheCounts_AreThoseOfTheLastApply()
        {
            var c = new MeshRobustRepair(RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet());
            Assert.True(c.Apply());
            Assert.Equal(1, c.CurvedSheetsCapped);
            Assert.Equal(0, c.CurvedSheetCapsRefused);
            c.Mesh = UnitBox();
            Assert.True(c.Apply());
            Assert.Equal(0, c.CurvedSheetsCapped);
            Assert.Equal(0, c.CurvedSheetCapsRefused);
            // (also where Apply() returns before the repair: a diagonal that is not finite)
            c.Mesh = RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet();
            Assert.True(c.Apply());
            Assert.Equal(1, c.CurvedSheetsCapped);
            DMesh3 far = UnitBox();
            far.SetVertex(0, new Vector3d(1e300, 0, 0));
            c.Mesh = far;
            Assert.False(c.Apply());
            Assert.Equal(MeshRobustRepair.ScaleNotFinite, c.ResultReason);
            Assert.Equal(0, c.CurvedSheetsCapped);
            Assert.Equal(0, c.CurvedSheetCapsRefused);
        }

        [Fact]
        public void WithRepairFOrConfigureRepair_NothingIsCapped()
        {
            // the caller's repair stage (RepairF: here one that returns the box, so the run stays short) or its settings (ConfigureRepair, eg
            // HoleFillMode) own the fill
            var f = new MeshRobustRepair(RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet()) { RepairF = x => UnitBox() };
            f.Apply();
            Assert.Equal(0, f.CurvedSheetsCapped);
            var g = new MeshRobustRepair(RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet()) { ConfigureRepair = x => x.HoleFillMode = MeshAutoRepair.HoleFillModes.Smoothed };
            g.Apply();
            Assert.Equal(0, g.CurvedSheetsCapped);
        }

        [Fact]
        public void TheLostArea_ReadsTheInputAsGiven()
        {
            // MeasureLostArea compares with the input before the cap: the lost area is that of the sheet inside the box and of the box's top
            // under the sheet, 0.285; with the cap's triangles inside the union counted too it would read 0.562
            var r = new MeshRobustRepair(RobustRepairCurvedSheetFrameTests.BoxWithCurvedSheet()) { MeasureLostArea = true };
            Assert.True(r.Apply());
            Assert.Equal(1, r.CurvedSheetsCapped);
            Assert.InRange(r.LostArea, 0.27, 0.30);
        }

        // a UV sphere of radius 0.3 about (0.5, 0.5, 1) through the box's top (16 x 8, the poles shared), whose seam is not welded: the
        // columns u = 0 and u = 1 are separate vertices a rounding apart (sin(2 pi) is -2.4e-16), as generators and exporters give it
        internal static DMesh3 BoxWithSeamSphere()
        {
            const int nu = 16, nv = 8;
            var s = new DMesh3();
            Func<int, int, Vector3d> p = (i, j) => {
                double phi = 2 * Math.PI * i / nu, theta = Math.PI * j / nv;
                return new Vector3d(0.5 + 0.3 * Math.Sin(theta) * Math.Cos(phi), 0.5 + 0.3 * Math.Sin(theta) * Math.Sin(phi), 1 + 0.3 * Math.Cos(theta));
            };
            int north = s.AppendVertex(new Vector3d(0.5, 0.5, 1.3)), south = s.AppendVertex(new Vector3d(0.5, 0.5, 0.7));
            var id = new int[nu + 1, nv];
            for (int i = 0; i <= nu; ++i)
                for (int j = 1; j < nv; ++j)
                    id[i, j] = s.AppendVertex(p(i, j));
            for (int i = 0; i < nu; ++i) {
                s.AppendTriangle(north, id[i, 1], id[i + 1, 1]);
                s.AppendTriangle(south, id[i + 1, nv - 1], id[i, nv - 1]);
                for (int j = 1; j + 1 < nv; ++j) {
                    s.AppendTriangle(id[i, j], id[i, j + 1], id[i + 1, j + 1]);
                    s.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i + 1, j]);
                }
            }
            if (Invariance.Volume(s) < 0) s.ReverseOrientation(false);
            Assert.False(s.IsClosed());
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, s);
            return m;
        }

        static readonly Lazy<MeshRobustRepair> seamIdentity = new Lazy<MeshRobustRepair>(() => {
            var r = new MeshRobustRepair(BoxWithSeamSphere());
            Assert.True(r.Apply(), r.ResultReason);
            return r;
        });

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void AnUnweldedSeam_IsNotCapped_EveryFrame(string name)
        {
            // review of #2011: the seam's columns lie on the sphere's own triangles (not incident to them), so the sphere is not capped: the
            // repair stage welds it, as before. On the first head it was capped where the seam's halves were apart and refused where the
            // rounding made them meet: a zero-volume slit of area 0.081 in some frames. Now the same result in every frame, master's
            Similarity s = Similarity.ByName(name);
            DMesh3 m = Invariance.Transformed(BoxWithSeamSphere(), s);
            Assert.Equal(0, MeshRobustRepair.CapCurvedSheets(new DMesh3(m), out int refused));
            Assert.Equal(0, refused);
            var r = new MeshRobustRepair(m);
            Assert.True(r.Apply(), r.ResultReason);
            MeshRobustRepair r0 = seamIdentity.Value;
            // (master's area in every frame: 6.271969; the capped slit read 6.353177 in the frames where the cap was taken)
            Assert.True(Math.Abs(Invariance.Area(r0.Mesh) - 6.271969) < 1e-6, $"identity area {Invariance.Area(r0.Mesh)}");
            Assert.Equal(r0.ResultPath, r.ResultPath);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.True(r.Mesh.IsClosed());
            DMesh3 back = Invariance.MappedBack(r.Mesh, s);
            Assert.True(Math.Abs(Invariance.Area(back) - Invariance.Area(r0.Mesh)) < 1e-6, $"{name}: area {Invariance.Area(back)} against {Invariance.Area(r0.Mesh)}");
            Assert.True(Math.Abs(Invariance.Volume(back) - Invariance.Volume(r0.Mesh)) < 1e-6, $"{name}: volume {Invariance.Volume(back)}");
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
