using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1956: the Outward offset of solids that touch along an edge is the union of the offsets of the single solids, also where an exterior
    /// gap at the shared edge is wider than 180 degrees (before, that gap was mitered between the faces of two different solids, the offset of the
    /// merged solids, 0.15 to 1.7 % smaller). Convex wedge solids meet along the edge (0,0,0)-(0,0,1) at the given angles; the oracle is the
    /// union of the unclamped offsets by inclusion-exclusion over the half-space polytopes.
    /// </summary>
    public class MeshMiteredOffsetUnionTests
    {
        const double D = 0.1;

        static List<List<(Vector3d n, double b)>> WedgePlanes(string angles)
        {
            double[] a = angles.Split(' ').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var all = new List<List<(Vector3d n, double b)>>();
            for (int i = 0; i < a.Length / 2; ++i) {
                double a0 = a[2 * i] * Math.PI / 180, a1 = a[2 * i + 1] * Math.PI / 180, am = 0.5 * (a0 + a1);
                all.Add(new List<(Vector3d n, double b)> {
                    (new Vector3d(Math.Sin(a0), -Math.Cos(a0), 0), 0), (new Vector3d(-Math.Sin(a1), Math.Cos(a1), 0), 0),
                    (new Vector3d(Math.Cos(am), Math.Sin(am), 0), 1.0), (-Vector3d.AxisZ, 0), (Vector3d.AxisZ, 1) });
            }
            return all;
        }

        // the wedge solids as one mesh, each with its own vertices (welded by the offset by exact position; the points on the axis are snapped to it)
        static DMesh3 Solids(List<List<(Vector3d n, double b)>> wedges)
        {
            var all = new DMesh3();
            var editor = new MeshEditor(all);
            foreach (var hs in wedges) {
                DMesh3 w = ConvexPolytopeOracle.Mesh(ConvexPolytopeOracle.Faces(hs));
                foreach (int vid in w.VertexIndices().ToList()) {
                    Vector3d p = w.GetVertex(vid);
                    w.SetVertex(vid, new Vector3d(Math.Abs(p.x) < 1e-12 ? 0 : p.x, Math.Abs(p.y) < 1e-12 ? 0 : p.y, Math.Round(p.z)));
                }
                editor.AppendMesh(w);
            }
            return all;
        }

        // the union of the unclamped offsets of the wedges: inclusion-exclusion over the subsets
        static double UnionVolume(List<List<(Vector3d n, double b)>> wedges, double d)
        {
            var o = wedges.Select(hs => ConvexPolytopeOracle.Shifted(hs, d)).ToList();
            double v = 0;
            for (int mask = 1; mask < (1 << o.Count); ++mask) {
                var sets = Enumerable.Range(0, o.Count).Where(i => (mask & (1 << i)) != 0).SelectMany(i => o[i]);
                v += (Convert.ToString(mask, 2).Count(c => c == '1') % 2 == 1 ? 1 : -1) * ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(sets));
            }
            return v;
        }

        static void AssertClosedManifoldFinite(DMesh3 m, string label)
        {
            Assert.NotNull(m);
            Assert.True(m.TriangleCount > 0, label + ": empty");
            Assert.True(Invariance.AllFinite(m), label + ": non-finite vertex");
            Assert.Equal("", MeshRobustRepair.NotCleanReason(m, checkSelfIntersections: true));
        }

        static MeshMiteredOffset Outward(DMesh3 mesh, double d, double miterLimit = 1e4)
        {
            var op = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = miterLimit };
            Assert.True(op.Compute(), op.Status + ": " + op.Error);
            return op;
        }

        // Guide claim: contouring-and-offsets#mitered
        [Theory]
        [InlineData("0 60 70 130")]        // gaps of 10 and 230 degrees
        [InlineData("0 40 50 100")]        // gaps of 10 and 260 degrees
        [InlineData("0 60 100 160")]       // gaps of 40 and 200 degrees
        [InlineData("0 30 40 70 80 110")]  // three solids, gaps of 10, 10 and 250 degrees
        [InlineData("0 60 70 180")]        // a gap of exactly 180 degrees
        public void Outward_SolidsTouchingAlongAnEdge_AreTheUnionOfTheirOffsets(string angles)
        {
            var wedges = WedgePlanes(angles);
            DMesh3 all = Solids(wedges);
            var op = Outward(all, D);
            AssertClosedManifoldFinite(op.Result, angles);
            double vr = Invariance.Volume(op.Result), vu = UnionVolume(wedges, D);
            Assert.True(Math.Abs(vr - vu) <= 1e-4 * Invariance.Area(op.Result), $"{angles}: offset {vr:R} against the union of the offsets {vu:R}");
            // the offset of each solid alone, then their union by the exact boolean: the same volume
            DMesh3 union = null;
            foreach (var hs in wedges) {
                var single = Outward(Solids(new List<List<(Vector3d n, double b)>> { hs }), D);
                if (union == null) { union = single.Result; continue; }
                var u = new ExactMeshBoolean(union, single.Result, ExactMeshBoolean.Operations.Union);
                Assert.True(u.Compute());
                union = u.Result;
            }
            Assert.True(Math.Abs(vr - Invariance.Volume(union)) <= 1e-4 * Invariance.Area(op.Result), $"{angles}: {vr:R} against the exact union of the single offsets {Invariance.Volume(union):R}");
        }

        // the miter limit clamps the wedges' spikes (a bevel plane at the shared edge's corners): the solids' union of the single offsets with the same limit
        [Theory]
        [InlineData("0 60 70 130", 4.0)]       // the default limit
        [InlineData("0 60 70 130", 1.5)]
        [InlineData("0 40 50 100", 1.2)]
        public void Outward_SolidsTouchingAlongAnEdge_WithAMiterLimit_AreTheUnionOfTheSingleOffsets(string angles, double miterLimit)
        {
            var wedges = WedgePlanes(angles);
            var op = Outward(Solids(wedges), D, miterLimit);
            AssertClosedManifoldFinite(op.Result, angles);
            DMesh3 union = null;
            foreach (var hs in wedges) {
                var single = Outward(Solids(new List<List<(Vector3d n, double b)>> { hs }), D, miterLimit);
                if (union == null) { union = single.Result; continue; }
                var u = new ExactMeshBoolean(union, single.Result, ExactMeshBoolean.Operations.Union);
                Assert.True(u.Compute());
                union = u.Result;
            }
            Assert.True(Math.Abs(Invariance.Volume(op.Result) - Invariance.Volume(union)) <= 1e-4 * Invariance.Area(op.Result),
                $"{angles}, miter limit {miterLimit}: {Invariance.Volume(op.Result):R} against {Invariance.Volume(union):R}");
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Outward_SolidsTouchingAlongAnEdge_UnderEverySimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            var wedges = WedgePlanes("0 60 70 130");
            DMesh3 all = Solids(wedges);
            DMesh3 reference = Outward(all, D).Result;
            var op = Outward(Invariance.Transformed(all, s), s.ApplyLength(D));
            AssertClosedManifoldFinite(op.Result, name);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(reference, Invariance.MappedBack(op.Result, s)));      // 2^k: bit for bit
            else
                Assert.True(Math.Abs(Invariance.Volume(op.Result) - s.Scale * s.Scale * s.Scale * UnionVolume(wedges, D)) <= 1e-4 * Invariance.Area(op.Result), name + ": volume");
        }

        [Fact]
        public void Outward_SolidsTouchingAlongAnEdge_ComputeTwice_AndAfterAnotherDistance_GiveTheSameResult()
        {
            var wedges = WedgePlanes("0 60 70 130");
            var op = Outward(Solids(wedges), D);
            DMesh3 first = new DMesh3(op.Result);
            Assert.True(op.Compute());
            Assert.Equal("", Invariance.Difference(first, op.Result));
            op.Distance = 2 * D;
            Assert.True(op.Compute());
            Assert.True(Math.Abs(Invariance.Volume(op.Result) - UnionVolume(wedges, 2 * D)) <= 1e-4 * Invariance.Area(op.Result));
            op.Distance = D;
            Assert.True(op.Compute());
            Assert.Equal("", Invariance.Difference(first, op.Result));
        }

        // two unit cubes touching along an edge, as in the polyhedra count test
        static DMesh3 TouchingCubes()
        {
            var m = new DMesh3();
            foreach (var c in new[] { new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 0.5) }) {
                var g = new TrivialBox3Generator { Box = new Box3d(c, new Vector3d(0.5, 0.5, 0.5)) };
                g.Generate();
                new MeshEditor(m).AppendMesh(g.MakeDMesh());
            }
            return m;
        }

        // DoubleSided is not part of the fix (#1956): it still treats solids touching along an edge as merged, as before. Pinned by the polyhedra count
        // and the volume: these are the values of master (not derived independently); the pin is that the own-sector wedges of Outward are not
        // emitted in this mode (with them the count is 88)
        [Fact]
        public void DoubleSided_SolidsTouchingAlongAnEdge_AreUnchanged()
        {
            var op = new MeshMiteredOffset { Mesh = TouchingCubes(), Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = D };
            Assert.True(op.Compute(), op.Status + ": " + op.Error);
            AssertClosedManifoldFinite(op.Result, "double sided");
            Assert.Equal(86, op.PolyhedraCount);
            Assert.Equal(2.384, Invariance.Volume(op.Result), 3);
        }
    }
}
