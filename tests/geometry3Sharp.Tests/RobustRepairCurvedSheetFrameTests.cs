using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2011: MeshRobustRepair on the unit box with an open half-cylinder sheet on its top. The repair stage's hole fill (MinimalHoleFill) chose
    /// a different triangulation of the sheet's boundary in each frame (a thin lens hugging the sheet, capped volume -0.0040 in the identity
    /// frame, 0.0000 rotated), and the exact resolve kept frame-dependent pieces of it: 112 triangles and volume 1.0033 in the identity frame,
    /// 704 and 1.0 rotated, 44 and 1.00016 in the rotated UTM millimetre frame. The sheet is now capped before the repair stage with the fan
    /// from its loop's centroid, chosen by vertex ids only (MeshRobustRepair.CapCurvedSheets). Only members of the base library are used here;
    /// the cap itself is tested in RobustRepairCurvedSheetCapTests.
    /// </summary>
    public class RobustRepairCurvedSheetFrameTests
    {
        static DMesh3 UnitBox() => new TrivialBox3Generator() { Box = new Box3d(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)) }.Generate().MakeDMesh();
        static DMesh3 Sheet(Func<double, double, Vector3d> f, int n) => SheetGrid.Sheet(f, n);

        // the issue's sheet: (u, v) -> (0.5 + 0.3 cos(pi u), 0.2 + 0.6 v, 0.9 + 0.3 sin(pi u)), 12 x 12 quads
        internal static Vector3d HalfCylinder(double u, double v) => new Vector3d(0.5 + 0.3 * Math.Cos(Math.PI * u), 0.2 + 0.6 * v, 0.9 + 0.3 * Math.Sin(Math.PI * u));

        internal static DMesh3 BoxWithCurvedSheet()
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Sheet(HalfCylinder, 12));
            return m;
        }

        // the expected union, computed independently of the library: the box, and the part above z = 1 of the sheet closed by the fan from the
        // centroid of its boundary (its 48 vertices). That part is the integral of (z - 1) n_z dA over the closed surface clipped to z >= 1
        // (the cut face at z = 1 adds nothing), per triangle its projected signed area times its mean z - 1
        internal static double ExpectedVolume()
        {
            const int n = 12;
            Func<int, int, Vector3d> p = (i, j) => HalfCylinder((double)i / n, (double)j / n);
            var tris = new List<Vector3d[]>();
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    tris.Add(new[] { p(i, j), p(i + 1, j), p(i + 1, j + 1) });
                    tris.Add(new[] { p(i, j), p(i + 1, j + 1), p(i, j + 1) });
                }
            // the boundary in the sheet's direction: j = 0 with i up, i = n with j up, j = n with i down, i = 0 with j down
            var loop = new List<Vector3d>();
            for (int i = 0; i < n; ++i) loop.Add(p(i, 0));
            for (int j = 0; j < n; ++j) loop.Add(p(n, j));
            for (int i = n; i > 0; --i) loop.Add(p(i, n));
            for (int j = n; j > 0; --j) loop.Add(p(0, j));
            Vector3d c = Vector3d.Zero;
            foreach (Vector3d q in loop) c += q;
            c /= loop.Count;
            for (int k = 0; k < loop.Count; ++k)
                tris.Add(new[] { c, loop[(k + 1) % loop.Count], loop[k] });
            double whole = 0, above = 0;
            foreach (Vector3d[] t in tris) {
                whole += t[0].Dot(t[1].Cross(t[2])) / 6;
                above += AboveOne(t);
            }
            return 1 + Math.Sign(whole) * above;
        }

        // the integral of (z - 1) n_z dA over the part of triangle t with z >= 1
        static double AboveOne(Vector3d[] t)
        {
            var poly = new List<Vector3d>();
            for (int k = 0; k < 3; ++k) {
                Vector3d a = t[k], b = t[(k + 1) % 3];
                if (a.z >= 1) poly.Add(a);
                if ((a.z >= 1) != (b.z >= 1))
                    poly.Add(a + (b - a) * ((1 - a.z) / (b.z - a.z)));
            }
            double sum = 0;
            for (int k = 1; k + 1 < poly.Count; ++k) {
                Vector3d a = poly[0], b = poly[k], d = poly[k + 1];
                double area = 0.5 * (b - a).Cross(d - a).z;
                sum += area * ((a.z + b.z + d.z) / 3 - 1);
            }
            return sum;
        }

        static readonly Lazy<MeshRobustRepair> identity = new Lazy<MeshRobustRepair>(() => Repair(Similarity.Identity));

        static MeshRobustRepair Repair(Similarity s)
        {
            var r = new MeshRobustRepair(Invariance.Transformed(BoxWithCurvedSheet(), s));
            Assert.True(r.Apply(), $"{s.Name}: {r.ResultReason}");
            return r;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void CurvedSheet_EveryFrame_GivesTheBoxAndTheCappedSheet(string name)
        {
            // the box and the capped sheet, one clean closed component, in every frame. The volume against the independent value (the frames'
            // rounding: in the rotated UTM millimetre frame the coordinates move by up to about 6e-8 of the part's size, so the volume by less
            // than 1e-6); the triangle count is that of the identity frame, but in the rotated frame, where the box's faces are no longer exactly
            // planar after the rounding and the exact resolve cuts them differently (master gives 56 and 100 triangles there for the box and a
            // closed cylinder alike)
            Similarity s = Similarity.ByName(name);
            MeshRobustRepair r0 = identity.Value, r = Repair(s);
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.True(r.Mesh.IsClosed());
            var comps = new MeshConnectedComponents(r.Mesh);
            comps.FindConnectedT();
            Assert.Equal(1, comps.Count);
            DMesh3 back = Invariance.MappedBack(r.Mesh, s);
            Assert.True(Invariance.AllFinite(back));
            double expected = ExpectedVolume();
            Assert.True(Math.Abs(Invariance.Volume(back) - expected) < 1e-6, $"{name}: volume {Invariance.Volume(back)}, expected {expected}");
            Assert.True(Math.Abs(Invariance.Area(back) - Invariance.Area(r0.Mesh)) < 1e-6, $"{name}: area {Invariance.Area(back)}");
            Assert.True(Math.Abs(back.CachedBounds.Max.z - 1.2) < 1e-6, $"{name}: top {back.CachedBounds.Max.z}");
            if (s != Similarity.Rotated)
                Assert.Equal(r0.Mesh.TriangleCount, r.Mesh.TriangleCount);
        }

        [Fact]
        public void CurvedSheet_The2kFrames_AreBitIdentical()
        {
            MeshRobustRepair r0 = Repair(Similarity.Identity);
            foreach (Similarity s in new[] { Similarity.Pow2Small, Similarity.Pow2Large })
                Assert.Equal("", Invariance.Difference(r0.Mesh, Invariance.MappedBack(Repair(s).Mesh, s)));
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void EdgeWeldedSheet_EveryFrame_GivesTheBox(string name)
        {
            // #2011's second repro (a regression test: master gives the box already): the grid box (3 vertices per edge) and a one-quad sheet
            // x = 0.5, y 0 .. 0.5, z 1 .. 1.75 whose bottom edge is a grid edge of the box's top (one open component with the box)
            Similarity s = Similarity.ByName(name);
            DMesh3 m = new GridBox3Generator() { Box = new Box3d(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)), EdgeVertices = 3 }.Generate().MakeDMesh();
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(0.5, 0.5 * u, 1 + 0.75 * v), 1));
            var r = new MeshRobustRepair(Invariance.Transformed(m, s));
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.True(r.Mesh.IsClosed());
            DMesh3 back = Invariance.MappedBack(r.Mesh, s);
            Assert.True(Math.Abs(Invariance.Volume(back) - 1) < 1e-6, $"{name}: volume {Invariance.Volume(back)}");
            Assert.True(Math.Abs(Invariance.Area(back) - 6) < 1e-6, $"{name}: area {Invariance.Area(back)}");
            Assert.True(Math.Abs(back.CachedBounds.Max.z - 1) < 1e-6, $"{name}: top {back.CachedBounds.Max.z}");
        }

        [Fact]
        public void Reuse_OneInstance_GivesTheSameResult()
        {
            // one instance: the curved sheet, then the unit box alone, then the curved sheet again
            var r = new MeshRobustRepair(BoxWithCurvedSheet());
            Assert.True(r.Apply());
            DMesh3 first = new DMesh3(r.Mesh);
            r.Mesh = UnitBox();
            Assert.True(r.Apply());
            r.Mesh = BoxWithCurvedSheet();
            Assert.True(r.Apply());
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            Assert.Equal("", Invariance.Difference(first, r.Mesh));
        }
    }

    // the n x n quad grid over (u, v) in [0, 1]^2, vertex (i, j) has the id (n + 1) i + j
    static class SheetGrid
    {
        internal static DMesh3 Sheet(Func<double, double, Vector3d> f, int n)
        {
            var m = new DMesh3();
            for (int i = 0; i <= n; ++i)
                for (int j = 0; j <= n; ++j)
                    m.AppendVertex(f((double)i / n, (double)j / n));
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    int a = i * (n + 1) + j, b = a + n + 1;
                    m.AppendTriangle(a, b, b + 1);
                    m.AppendTriangle(a, b + 1, a + 1);
                }
            return m;
        }
    }
}
