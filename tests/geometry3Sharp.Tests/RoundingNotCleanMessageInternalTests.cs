using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using g3;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1805, the part of RoundingNotCleanMessageTests that needs members that master does not have (RemainingDefectLocated,
    /// DescribeBlocker) or the internal SafeRoundingBoundTests.UtmCases: where a location is known, where none is, and the text
    /// of a defect that remains (unchanged by the head)
    /// </summary>
    public class RoundingNotCleanMessageInternalTests
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static DMesh3 Box(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            var m = new DMesh3();
            var x = new[] { x0, x1 }; var y = new[] { y0, y1 }; var z = new[] { z0, z1 };
            for (int i = 0; i < 8; i++) m.AppendVertex(new Vector3d(x[i & 1], y[(i >> 1) & 1], z[(i >> 2) & 1]));
            int[] f = { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 };
            for (int i = 0; i < f.Length; i += 3) m.AppendTriangle(f[i], f[i + 1], f[i + 2]);
            return m;
        }

        // the text that master printed for a defect left: the counts, the place, the rest
        static string OldText(MeshRoundingRepair r)
        {
            return string.Format(Inv,
                "rounding not clean within the bound {0:G3}: {1} intersecting pairs, {2} degenerate triangles, {7} contacts made by the rounding left, eg at {3:R} {4:R} {5:R}; the smallest edit rejected by the bound needed {6:G3}; {8} components kept that the bound took as thin (scale disparity); {10} components removed that their coordinates resolve (still defective, or changed by the repair){9}",
                new object[] { r.MaxLength, r.RemainingIntersections, r.RemainingDegenerate, r.RemainingDefectAt.x, r.RemainingDefectAt.y, r.RemainingDefectAt.z, r.SmallestRejectedDrift, r.RemainingFalseContacts, r.ScaleDisparity,
                    (r.ScaleNotFinite ? "; the scale is not finite (a diagonal overflows), every edit rejected" : "") + (r.OutsideRange ? "; the coordinates are outside the supported range (2^-200 .. 2^200), the rounding did not run" : "") + (r.EvaluationLimitReached ? "; the repair stopped at its effort limit: the smallest rejected edit is the smallest of those proposed before it" : ""), r.RemovedResolvable });
        }

        /// <summary>
        /// a defect that remains (a UTM case that the bound cannot repair, SafeRoundingBoundTests): the text is the one of before, with
        /// the same place, and no head
        /// </summary>
        [Fact]
        public void RemainingDefect_TextIsAsBefore()
        {
            var (name, mesh) = SafeRoundingBoundTests.UtmCases().First(c => c.name == "Cluster k30 count 4 seed 0");
            var op = new ExactMeshBoolean(new DMesh3(mesh), new DMesh3(), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute(), name);
            MeshRoundingRepair r = op.Rounding;
            Assert.True(r.RemainingIntersections + r.RemainingDegenerate > 0, op.Error);
            Assert.Equal(0, r.RemovedResolvable);
            Assert.Contains("2 intersecting pairs, 0 degenerate triangles, 0 contacts made by the rounding left, eg at ", op.Error);
            Assert.Equal(OldText(r), op.Error);
            Assert.DoesNotContain("resolvable component", op.Error);
            Assert.True(r.RemainingDefectLocated);
            Assert.NotEqual(Vector3d.Zero, r.RemainingDefectAt);
        }

        /// <summary> a removed component is a located defect: the flag, and the two parts of the text from DescribeBlocker </summary>
        [Fact]
        public void RemovedResolvable_IsLocated_AndDescribed()
        {
            double e = Math.Pow(2, -10);
            var op = new ExactMeshBoolean(Box(0, 0, 0, 1024, 1024, 1024), Box(1100, 0, 0, 1100 + e, e, e), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute());
            MeshRoundingRepair r = op.Rounding;
            Assert.True(r.RemainingDefectLocated);
            r.DescribeBlocker(out string head, out string at);
            Vector3d c = r.RemainingDefectAt;
            Assert.StartsWith("1 resolvable component removed (VolumeChanged, ", head);
            Assert.Equal(string.Format(Inv, ", eg at {0:R} {1:R} {2:R}", c.x, c.y, c.z), at);
            // (a defect of triangles hides the head: the removed component is only counted)
        }

        /// <summary>
        /// where nothing is located (coordinates outside the supported range: the rounding did not run), the text claims no place
        /// (before: "eg at 0 0 0")
        /// </summary>
        [Fact]
        public void NoLocation_ClaimsNone()
        {
            var op = new ExactMeshBoolean(Box(0, 0, 0, 1e80, 1e80, 1e80), Box(5e79, 5e79, 5e79, 2e80, 2e80, 2e80), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.RoundingNotClean, op.Status);
            Assert.True(op.Rounding.OutsideRange);
            Assert.False(op.Rounding.RemainingDefectLocated);
            Assert.Equal(Vector3d.Zero, op.Rounding.RemainingDefectAt);
            Assert.DoesNotContain("eg at", op.Error);
            Assert.Contains("0 contacts made by the rounding left; the smallest edit", op.Error);
            Assert.DoesNotContain("resolvable component", op.Error);
        }

        // the unrounded union of the box and the cube of 2^-10: the repair removes the cube (VolumeChanged), nothing else is left
        static DMesh3 UnroundedUnion()
        {
            double e = Math.Pow(2, -10);
            var eb = new ExactMeshBoolean(Box(0, 0, 0, 1024, 1024, 1024), Box(1100, 0, 0, 1100 + e, e, e), Ops.Union) { SafeRounding = false };
            Assert.True(eb.Compute());
            return eb.Result;
        }

        // a cube of half edge h at c with a needle (a vertex 1e-10 along an edge): edited, thin by a bound of 1e-4 of the diagonal and holding
        // real volume for its area, so it is kept and counted as ScaleDisparity
        static DMesh3 NeedleCube(Vector3d c, double h, double needle = 1e-10)
        {
            DMesh3 cube = new TrivialBox3Generator() { Box = new Box3d(c, h * Vector3d.One) }.Generate().MakeDMesh();
            int eid = cube.EdgeIndices().First();
            Index2i ev = cube.GetEdgeV(eid);
            Vector3d p = cube.GetVertex(ev.a), q = cube.GetVertex(ev.b);
            Assert.Equal(MeshResult.Ok, cube.SplitEdge(eid, out DMesh3.EdgeSplitInfo split));
            cube.SetVertex(split.vNew, p + needle * (q - p).Normalized);
            return cube;
        }

        const double Bound = 1e-4;

        static MeshRoundingRepair.RemovedComponentInfo Info(bool resolvable, Vector3d at, int triangles = 6) => new MeshRoundingRepair.RemovedComponentInfo {
            Triangles = triangles, Reason = MeshRoundingRepair.RemovalReasons.VolumeChanged, Thickness = 1.8e-6, Resolvable = resolvable,
            Bounds = new AxisAlignedBox3d(at - Vector3d.One, at + Vector3d.One) };

        /// <summary>
        /// the head is given only where nothing but removed components that their coordinates resolve remains: each other term of the guard
        /// alone, set, takes it away; the first component that is resolvable is named, not the first listed
        /// </summary>
        [Fact]
        public void DescribeBlocker_HeadOnlyWhereNothingElseRemains_AndNamesTheFirstResolvable()
        {
            Vector3d a = new Vector3d(10, 20, 30), b = new Vector3d(-4, 5, 6);
            Func<MeshRoundingRepair> make = () => {
                var r = new MeshRoundingRepair(new DMesh3()) { RemovedResolvable = 1 };
                r.RemovedComponentInfos.Add(Info(false, a));
                r.RemovedComponentInfos.Add(Info(true, b));
                return r;
            };
            make().DescribeBlocker(out string head, out string at);
            Assert.Equal("1 resolvable component removed (VolumeChanged, 6 triangles, thickness 1.8E-06) at -4 5 6: ", head);
            Assert.Equal("", at);
            var blockers = new List<Action<MeshRoundingRepair>> {
                r => r.RemainingIntersections = 1, r => r.RemainingDegenerate = 1, r => r.RemainingFalseContacts = 1, r => r.ScaleDisparity = 1,
                r => r.ScaleNotFinite = true, r => r.OutsideRange = true, r => r.RemovedResolvable = 0 };
            for (int k = 0; k < blockers.Count; k++) {
                MeshRoundingRepair r = make();
                blockers[k](r);
                r.DescribeBlocker(out head, out _);
                Assert.True(head == "", "blocker " + k);
            }
            // two resolvable ones: counted, the first named
            MeshRoundingRepair two = make();
            two.RemovedComponentInfos.Add(Info(true, a, 8));
            two.RemovedResolvable = 2;
            two.DescribeBlocker(out head, out _);
            Assert.Equal("2 resolvable components removed, the first (VolumeChanged, 6 triangles, thickness 1.8E-06) at -4 5 6: ", head);
        }

        /// <summary>
        /// one instance, several meshes: a located case, then an empty mesh (nothing located again, no place in the text); a kept component
        /// (ScaleDisparity), then a removed one: each gives what a fresh instance gives
        /// </summary>
        [Fact]
        public void ReusedRepair_ResetsTheLocation()
        {
            DMesh3 removed = UnroundedUnion();
            var reused = new MeshRoundingRepair(new DMesh3(removed)) { MaxDisplacement = Bound };
            Assert.False(reused.Apply());
            Assert.True(reused.RemainingDefectLocated);
            Vector3d first = reused.RemainingDefectAt;
            reused.Mesh = new DMesh3();
            Assert.True(reused.Apply());
            Assert.False(reused.RemainingDefectLocated);
            Assert.Equal(Vector3d.Zero, reused.RemainingDefectAt);
            reused.DescribeBlocker(out string head, out string at);
            Assert.Equal("", head);
            Assert.Equal("", at);
            // (kept component first, then the removed one)
            var kept = new DMesh3(new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 10 }.Generate().MakeDMesh());
            new MeshEditor(kept).AppendMesh(NeedleCube(new Vector3d(3, 0, 0), 0.5e-3, 1e-12));
            reused.Mesh = kept;
            Assert.False(reused.Apply());
            Assert.Equal(1, reused.ScaleDisparity);
            Assert.InRange(reused.RemainingDefectAt.x, 2.99, 3.01);
            reused.Mesh = new DMesh3(removed);
            Assert.False(reused.Apply());
            var fresh = new MeshRoundingRepair(new DMesh3(removed)) { MaxDisplacement = Bound };
            Assert.False(fresh.Apply());
            Assert.Equal(0, reused.ScaleDisparity);
            Assert.Equal(fresh.RemainingDefectAt, reused.RemainingDefectAt);
            Assert.Equal(first, reused.RemainingDefectAt);
            Assert.True(reused.RemainingDefectLocated);
        }

        /// <summary>
        /// a component kept for ScaleDisparity and a removed one that its coordinates resolve, in one mesh: the kept one gives the place
        /// (as the counts say first), and the head, which is for the removed components alone, is empty
        /// </summary>
        [Fact]
        public void ScaleDisparityAndRemoved_TheKeptComponentGivesThePlace_NoHead()
        {
            DMesh3 m = UnroundedUnion();
            new MeshEditor(m).AppendMesh(NeedleCube(new Vector3d(1300, 500, 500), 0.1));
            var r = new MeshRoundingRepair(m) { MaxDisplacement = Bound };
            Assert.False(r.Apply());
            Assert.Equal(1, r.ScaleDisparity);
            Assert.Equal(1, r.RemovedResolvable);
            Assert.Equal(new Vector3d(1300, 500, 500), r.RemainingDefectAt);
            Assert.NotEqual(r.RemovedComponentInfos[0].Bounds.Center, r.RemainingDefectAt);
            r.DescribeBlocker(out string head, out string at);
            Assert.Equal("", head);
            Assert.StartsWith(", eg at 1300 500 500", at);
        }

        /// <summary>
        /// the place of the first defect that is still a triangle (the lists may name one that a later stage removed): the first of the
        /// degenerate triangles, else the first of the pairs; -1 where none is (the place then comes from a contact, as on master)
        /// </summary>
        [Fact]
        public void FirstDefectTriangle_SkipsTrianglesThatAreGone()
        {
            var m = new DMesh3();
            for (int k = 0; k < 4; k++) m.AppendVertex(new Vector3d(k, k * k, 1));
            m.AppendTriangle(0, 1, 2); m.AppendTriangle(1, 2, 3); m.AppendTriangle(0, 2, 3);
            m.RemoveTriangle(0, true);
            m.RemoveTriangle(1, true);
            var r = new MeshRoundingRepair(m);
            Assert.Equal(2, r.FirstDefectTriangle(new List<int> { 0, 1, 2 }, new List<Index2i>()));
            Assert.Equal(2, r.FirstDefectTriangle(new List<int> { 0 }, new List<Index2i> { new Index2i(1, 2), new Index2i(2, 0) }));
            Assert.Equal(2, r.FirstDefectTriangle(new List<int> { 2, 0 }, new List<Index2i> { new Index2i(1, 0) }));
            Assert.Equal(-1, r.FirstDefectTriangle(new List<int> { 0, 1 }, new List<Index2i> { new Index2i(0, 2), new Index2i(1, 2) }));
            Assert.Equal(-1, r.FirstDefectTriangle(new List<int>(), new List<Index2i>()));
        }

        static void AddTetrahedron(DMesh3 m, Vector3d p, Vector3d d0, Vector3d d1, Vector3d d2)
        {
            if (d0.Dot(d1.Cross(d2)) > 0) { var t = d1; d1 = d2; d2 = t; }
            int a = m.AppendVertex(p), b = m.AppendVertex(p + d0), c = m.AppendVertex(p + d1), d = m.AppendVertex(p + d2);
            m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); m.AppendTriangle(a, d, b); m.AppendTriangle(b, d, c);
        }

        /// <summary>
        /// a contact of the solid with itself that the repair cannot break up (ExactBooleanContactCountTests: four tetrahedra with their
        /// apexes at one position, two exact points of two apexes each): it is left, counted, and located at the position, with no
        /// other defect (the contact branch of RemainingDefectAt)
        /// </summary>
        [Fact]
        public void FalseContactLeft_IsLocatedAtTheContact()
        {
            var m = new DMesh3();
            Vector3d p = new Vector3d(0.25, 0.5, 0.75);
            var octants = new[] { new Vector3d(1, 1, 1), new Vector3d(-1, -1, 1), new Vector3d(1, -1, -1), new Vector3d(-1, 1, -1) };
            var apex = new int[4];
            for (int i = 0; i < 4; ++i) {
                Vector3d o = octants[i];
                apex[i] = m.VertexCount;
                AddTetrahedron(m, p, new Vector3d(o.x, 0.2 * o.y, 0.3 * o.z), new Vector3d(0.2 * o.x, o.y, 0.3 * o.z), new Vector3d(0.3 * o.x, 0.2 * o.y, o.z));
            }
            var ids = new Dictionary<int, int>();
            for (int i = 0; i < 4; ++i) ids[apex[i]] = i < 2 ? 1000 : 2000;
            var r = new MeshRoundingRepair(m) { SharedPositionsTouch = true, PointIdF = v => ids.TryGetValue(v, out int id) ? id : v };
            Assert.False(r.Apply());
            Assert.Equal(1, r.RemainingFalseContacts);
            Assert.Equal(0, r.RemainingIntersections + r.RemainingDegenerate + r.ScaleDisparity + r.RemovedResolvable);
            Assert.True(r.RemainingDefectLocated);
            Assert.Equal(p, r.RemainingDefectAt);
            r.DescribeBlocker(out string head, out string at);
            Assert.Equal("", head);
            Assert.Equal(string.Format(Inv, ", eg at {0:R} {1:R} {2:R}", p.x, p.y, p.z), at);
        }

        /// <summary>
        /// the counts of the text are in their slots: with the pairs of RemainingDefect_TextIsAsBefore (2 pairs, no degenerate triangle,
        /// no contact), a case with a tighter bound that leaves one degenerate triangle and no pair or contact; each count differs from
        /// the others in one of the two, so that a swap of two arguments shows; compared with the text of master's format
        /// </summary>
        [Fact]
        public void RemainingDegenerate_CountIsInItsSlot()
        {
            var (name, mesh) = SafeRoundingBoundTests.UtmCases().First(c => c.name == "Collinear k0 count 2 seed 1");
            var op = new ExactMeshBoolean(new DMesh3(mesh), new DMesh3(), Ops.Union) { StrictRounding = true, RoundingMaxDisplacement = 1e-12 };
            Assert.False(op.Compute(), name);
            MeshRoundingRepair r = op.Rounding;
            Assert.Equal(1, r.RemainingDegenerate);
            Assert.Equal(0, r.RemainingIntersections + r.RemainingFalseContacts);
            Assert.Contains("0 intersecting pairs, 1 degenerate triangles, 0 contacts made by the rounding left, eg at ", op.Error);
            Assert.Equal(OldText(r), op.Error);
        }
    }
}
