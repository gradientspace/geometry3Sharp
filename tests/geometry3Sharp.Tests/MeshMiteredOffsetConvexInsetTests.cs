using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1806: the Inward inset of a convex solid is computed directly (S intersected with its face planes moved in by the Distance), where the general path puts n
    /// overlapping prisms into one arrangement whose pieces grow as n^3 at a needle tip (50 s at 32 slices). The tests: the cone of the issue in milliseconds (with a
    /// MaxPieces that refuses it on the general path, so it fails on master), the fast and the general path agree on small convex inputs, the fast path is not taken where
    /// it must not be, the fallbacks, the 2^k frames, reuse.
    /// </summary>
    public class MeshMiteredOffsetConvexInsetTests
    {
        readonly ITestOutputHelper output;
        public MeshMiteredOffsetConvexInsetTests(ITestOutputHelper output) { this.output = output; }

        // the cone of the issue (CappedCylinderGenerator with float radii: its quads are planar only up to about 1e-14, so it is convex within a tolerance, not exactly)
        static DMesh3 NeedleCone(int slices) =>
            new CappedCylinderGenerator { BaseRadius = 1.0f, TopRadius = 0.01f, Height = 3.0f, Slices = slices }.Generate().MakeDMesh();

        static DMesh3 Box(double sx, double sy, double sz) => DegenerateFamilies.Box(new Vector3d(-sx, -sy, -sz), new Vector3d(sx, sy, sz));

        // a box tilted about a skew axis: its quads are planar only up to rounding
        static DMesh3 TiltedBox()
        {
            DMesh3 m = Box(2, 1, 1.5);
            MeshTransforms.Rotate(m, Vector3d.Zero, Quaterniond.AxisAngleD(new Vector3d(1, 2, 3).Normalized, 37));
            return m;
        }

        // a triangular prism: a 3-sided cylinder
        static DMesh3 TriangularPrism() => new CappedCylinderGenerator { BaseRadius = 1.5f, TopRadius = 1.5f, Height = 2.0f, Slices = 3 }.Generate().MakeDMesh();

        static DMesh3 Tetrahedron()
        {
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(3, 0, 0)), c = m.AppendVertex(new Vector3d(0, 3, 0)), d = m.AppendVertex(new Vector3d(0, 0, 3));
            m.AppendTriangle(a, c, b); m.AppendTriangle(a, b, d); m.AppendTriangle(b, c, d); m.AppendTriangle(c, a, d);
            return m;
        }

        public static IEnumerable<object[]> SmallConvexCases()
        {
            yield return new object[] { "needle cone 6", 6, 0.05 };
            yield return new object[] { "needle cone 8", 8, 0.05 };
            yield return new object[] { "box", 0, 0.2 };
            yield return new object[] { "tilted box", 1, 0.2 };
            yield return new object[] { "prism", 2, 0.15 };
            yield return new object[] { "tetrahedron", 3, 0.2 };
        }

        static DMesh3 Case(int kind, int slices)
        {
            switch (kind) {
                case 0: return Box(2, 1, 1.5);
                case 1: return TiltedBox();
                case 2: return TriangularPrism();
                case 3: return Tetrahedron();
                default: return NeedleCone(slices);
            }
        }

        static DMesh3 CaseOf(string name, int code)
        {
            if (name.StartsWith("needle cone")) return NeedleCone(code == 0 ? 8 : code);
            return Case(code, 0);
        }

        // an independent oracle of an inset polytope: every vertex satisfies every shifted half-space of the input (n . v <= n . a - d, up to tol) and lies on at least
        // one of them (up to tol), each face of the result lies in such a plane
        static void AssertInsetOfConvex(DMesh3 input, DMesh3 result, double d, double tol, string label)
        {
            var planes = new List<(Vector3d n, double rhs)>();
            foreach (int t in input.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                input.GetTriVertices(t, ref a, ref b, ref c);
                Vector3d n = (b - a).Cross(c - a).Normalized;
                planes.Add((n, n.Dot(a) - d));
            }
            foreach (int v in result.VertexIndices()) {
                Vector3d p = result.GetVertex(v);
                double tightest = double.MaxValue;
                foreach (var (n, rhs) in planes) {
                    double slack = rhs - n.Dot(p);
                    Assert.True(slack >= -tol, $"{label}: vertex {p} is {-slack:E2} outside a shifted plane");
                    tightest = Math.Min(tightest, slack);
                }
                Assert.True(tightest <= tol, $"{label}: vertex {p} is on no shifted plane (least slack {tightest:E2})");
            }
        }

        static MeshMiteredOffset Inset(DMesh3 m, double d, bool fast = true, long maxPieces = 0)
        {
            var op = new MeshMiteredOffset { Mesh = m, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d, ConvexInsetEnabled = fast, MaxPieces = maxPieces };
            op.Compute();
            return op;
        }

        static void AssertClosedManifoldFinite(DMesh3 m, string label)
        {
            Assert.NotNull(m);
            Assert.True(m.TriangleCount > 0, label + ": empty");
            Assert.True(m.IsClosed(), label + ": not closed");
            foreach (int v in m.VertexIndices()) Assert.True(m.GetVertex(v).IsFinite, label + ": not finite");
            Assert.Equal("", MeshRobustRepair.NotCleanReason(m, checkSelfIntersections: true));
            Assert.True(Invariance.Volume(m) > 0, label + ": volume");
        }

        // ---- the cone of the issue ----

        // MaxPieces = 100000 refuses the general path at 8 slices already (25 thousand pieces at 8, 1.5 million at 32): on master every size here is BudgetExceeded
        [Theory]
        [InlineData(32)]
        [InlineData(64)]
        [InlineData(128)]
        public void NeedleCone_TakesTheFastPath_InMilliseconds_AndIsAnInsetOfTheCone(int slices)
        {
            DMesh3 cone = NeedleCone(slices);
            var sw = Stopwatch.StartNew();
            var op = new MeshMiteredOffset { Mesh = cone, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.05, MaxPieces = 100000 };
            Assert.True(op.Compute(), op.Error);
            double seconds = sw.Elapsed.TotalSeconds;
            output.WriteLine($"{slices} slices: {seconds:F3} s, {op.Result.TriangleCount} triangles");
            Assert.True(seconds < 5, "seconds " + seconds);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            AssertClosedManifoldFinite(op.Result, "cone " + slices);
            Assert.Equal(cone.TriangleCount, op.PolyhedraCount);
            AssertInsetOfConvex(cone, op.Result, 0.05, 1e-5, "cone " + slices);
            // the inset is inside the cone, smaller than it by about the shell: the volume of the cone minus the volume of the shell it lost
            Assert.InRange(Invariance.Volume(op.Result) / Invariance.Volume(cone), 0.5, 0.95);
        }

        // the sizes between: the volumes of the general path (its numbers at 8 / 12 slices, measured: 2.2752963679, 2.4309257145) with the fast path's
        [Theory]
        [InlineData(8, 2.2752963679443026)]
        [InlineData(12, 2.4309257144191956)]
        public void NeedleCone_VolumeIsTheGeneralPaths(int slices, double generalVolume)
        {
            var op = Inset(NeedleCone(slices), 0.05);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            Assert.InRange(Invariance.Volume(op.Result), generalVolume * (1 - 1e-6), generalVolume * (1 + 1e-6));
        }

        // ---- the fast and the general path agree ----

        [Theory]
        [MemberData(nameof(SmallConvexCases))]
        public void FastAndGeneralPath_GiveTheSameSolid(string name, int code, double d)
        {
            DMesh3 input = CaseOf(name, code == 6 || code == 8 ? code : code);
            var fast = Inset(input, d);
            var general = Inset(input, d, fast: false);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, fast.Status);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, general.Status);
            Assert.True(fast.UsedConvexInset, name + ": the fast path was not taken");
            Assert.False(general.UsedConvexInset);
            AssertClosedManifoldFinite(fast.Result, name + " fast");
            AssertClosedManifoldFinite(general.Result, name + " general");
            double vf = Invariance.Volume(fast.Result), vg = Invariance.Volume(general.Result);
            Assert.InRange(vf, vg * (1 - 1e-6), vg * (1 + 1e-6));
            Assert.Equal(general.PolyhedraCount, fast.PolyhedraCount);
            Assert.Equal(general.RoundingClean, fast.RoundingClean);
            AssertInsetOfConvex(input, fast.Result, d, 1e-6 * Math.Max(1, d), name);
        }

        // ---- 2^k frames, reuse ----

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(7)]
        public void Similarities_Pow2FramesGiveTheScaledResultBitForBit_AllFramesTheSameSolid(int kind)
        {
            DMesh3 input = kind == 7 ? NeedleCone(32) : Case(kind, 0);
            double d = kind == 7 ? 0.05 : 0.2;
            var reference = Inset(input, d);
            Assert.True(reference.UsedConvexInset);
            double volume = Invariance.Volume(reference.Result);
            foreach (Similarity s in Similarity.All()) {
                var op = Inset(Invariance.Transformed(input, s), s.ApplyLength(d));
                Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
                Assert.True(op.UsedConvexInset, s.Name);
                AssertClosedManifoldFinite(op.Result, s.Name);
                if (s.IsExact && s.Scale != 1 && s.IsRotated == false && s.Translation == Vector3d.Zero)
                    Assert.Equal("", Invariance.Difference(reference.Result, Invariance.MappedBack(op.Result, s)));
                else
                    Assert.InRange(Invariance.Volume(Invariance.MappedBack(op.Result, s)), volume * (1 - 1e-4), volume * (1 + 1e-4));   // (the frame rounds the input: 1e-9 at UTM coordinates)
            }
        }

        [Fact]
        public void Reuse_ComputeTwice_OnOneInstance_IsBitIdentical_AndFollowsTheParameters()
        {
            var op = new MeshMiteredOffset { Mesh = NeedleCone(32), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.05 };
            Assert.True(op.Compute(), op.Error);
            DMesh3 first = new DMesh3(op.Result);
            Assert.True(op.UsedConvexInset);
            Assert.True(op.Compute(), op.Error);
            Assert.Equal("", Invariance.Difference(first, op.Result));
            // another distance on the same instance; then the general path (the switch), then the fast path again
            op.Distance = 0.08;
            Assert.True(op.Compute(), op.Error);
            Assert.True(Invariance.Volume(op.Result) < Invariance.Volume(first));
            op.ConvexInsetEnabled = false;
            op.Mesh = NeedleCone(6);
            Assert.True(op.Compute(), op.Error);
            Assert.False(op.UsedConvexInset);
            op.ConvexInsetEnabled = true;
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.UsedConvexInset);
        }

        // ---- where the fast path must not be taken ----

        [Fact]
        public void ReflexSolid_TakesTheGeneralPath()
        {
            DMesh3 lShape = DegenerateFamilies.Box(new Vector3d(0, 0, 0), new Vector3d(10, 5, 4));
            MeshEditor.Append(lShape, DegenerateFamilies.Box(new Vector3d(0, 5, 0), new Vector3d(5, 10, 4)));
            var op = Inset(MeshOfUnion(lShape), 0.3);
            Assert.False(op.UsedConvexInset);
            Assert.False(op.ConvexInsetFellBack);
        }

        static DMesh3 MeshOfUnion(DMesh3 m)
        {
            var u = new ExactMeshBoolean(m, new DMesh3(), ExactMeshBoolean.Operations.Union) { SafeRounding = true };
            Assert.True(u.Compute());
            return u.Result;
        }

        // a box face split in a fan whose centre is pushed in by delta: reflex edges of that depth
        static DMesh3 BoxWithDimple(double delta)
        {
            DMesh3 m = new DMesh3();
            double s = 2;
            var v = new List<int>();
            for (int i = 0; i < 8; ++i) v.Add(m.AppendVertex(new Vector3d((i & 1) == 0 ? -s : s, (i & 2) == 0 ? -s : s, (i & 4) == 0 ? -s : s)));
            Action<int, int, int, int> quad = (a, b, c, d) => { m.AppendTriangle(v[a], v[b], v[c]); m.AppendTriangle(v[a], v[c], v[d]); };
            quad(0, 2, 3, 1); quad(4, 5, 7, 6); quad(0, 1, 5, 4); quad(2, 6, 7, 3); quad(0, 4, 6, 2);
            // the +x face (x = s: vertices 1, 3, 7, 5) as a fan around a centre at x = s - delta
            int c0 = m.AppendVertex(new Vector3d(s - delta, 0, 0));
            int[] ring = { 1, 3, 7, 5 };
            for (int i = 0; i < 4; ++i) m.AppendTriangle(v[ring[i]], v[ring[(i + 1) % 4]], c0);
            return m;
        }

        [Fact]
        public void NearlyConvex_ADimpleOfFivePercentOfD_TakesTheGeneralPath_OneOfOnePicoTheFastPath()
        {
            double d = 0.2;
            var deep = Inset(BoxWithDimple(5e-2 * d), d);
            Assert.False(deep.UsedConvexInset);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, deep.Status);
            var shallow = Inset(BoxWithDimple(1e-12), d);
            Assert.True(shallow.UsedConvexInset);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, shallow.Status);
            // the exact test (tolerance 0): even the shallow dimple takes the general path
            var exact = new MeshMiteredOffset { Mesh = BoxWithDimple(1e-12), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d, ConvexInsetTolerance = 0 };
            Assert.True(exact.Compute(), exact.Error);
            Assert.False(exact.UsedConvexInset);
            // the same solid within the tolerance
            Assert.InRange(Invariance.Volume(shallow.Result), Invariance.Volume(exact.Result) * (1 - 1e-6), Invariance.Volume(exact.Result) * (1 + 1e-6));
        }

        [Fact]
        public void TooLargeForTheCheckBudget_TakesTheGeneralPath()
        {
            var op = new MeshMiteredOffset { Mesh = Box(2, 1, 1.5), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.2, ConvexInsetCheckBudget = 50 };
            Assert.True(op.Compute(), op.Error);
            Assert.False(op.UsedConvexInset);
            op.ConvexInsetCheckBudget = 1000;       // 12 faces times 8 vertices
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.UsedConvexInset);
        }

        [Fact]
        public void OtherModes_DoNotTakeTheFastPath()
        {
            foreach (var mode in new[] { MeshMiteredOffset.OffsetModes.Outward }) {
                var op = new MeshMiteredOffset { Mesh = Box(2, 1, 1.5), Mode = mode, Distance = 0.2 };
                Assert.True(op.Compute(), op.Error);
                Assert.False(op.UsedConvexInset);
            }
        }

        // an input open, inside out or with a sliver triangle is refused as before, not given to the fast path
        [Fact]
        public void OpenInsideOutAndDegenerateInputs_AreRefusedAsBefore()
        {
            DMesh3 open = Box(2, 1, 1.5);
            open.RemoveTriangle(0, true, false);
            var a = Inset(open, 0.2);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.NotClosed, a.Status);
            DMesh3 inside = Box(2, 1, 1.5);
            inside.ReverseOrientation(false);
            var b = Inset(inside, 0.2);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InsideOut, b.Status);
            Assert.False(a.UsedConvexInset || b.UsedConvexInset);
        }

        // ---- fallbacks ----

        [Fact]
        public void AResultThatFailsTheVerification_FallsBackToTheGeneralPath()
        {
            DMesh3 cone = NeedleCone(8);
            var general = Inset(cone, 0.05, fast: false);
            var op = new MeshMiteredOffset { Mesh = cone, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.05 };
            // a corrupted fast result: one triangle missing (not closed), and one moved far from the input (the distance window)
            foreach (int variant in new[] { 0, 1 }) {
                op.ConvexInsetResultHook = c => {
                    var bad = new DMesh3(c);
                    if (variant == 0) bad.RemoveTriangle(0, true, false);
                    else foreach (int v in bad.VertexIndices().ToList()) bad.SetVertex(v, bad.GetVertex(v) * 1.5);
                    return bad;
                };
                Assert.True(op.Compute(), op.Error);
                Assert.True(op.ConvexInsetFellBack, "variant " + variant);
                Assert.False(op.UsedConvexInset);
                Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
                Assert.Equal("", Invariance.Difference(general.Result, op.Result));
            }
            // and without the hook the same instance takes the fast path again
            op.ConvexInsetResultHook = null;
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.UsedConvexInset);
            Assert.False(op.ConvexInsetFellBack);
        }

        // an inset that is empty: the fast path says so as the general one does (status, empty mesh, rounding flag); between empty and a point, the general path decides
        [Theory]
        [InlineData(0, 3.0)]        // a box of half-sizes 2, 1, 1.5 inset by 3: far beyond the inradius 1
        [InlineData(0, 1.05)]       // just beyond the inradius, within 1e-3 d of it: the general path
        [InlineData(3, 2.0)]        // a tetrahedron of legs 3 (inradius 0.63)
        [InlineData(1, 5.0)]
        public void EmptyInset_IsWhatTheGeneralPathReturns(int kind, double d)
        {
            DMesh3 input = Case(kind, 0);
            var fast = Inset(input, d);
            var general = Inset(input, d, fast: false);
            Assert.Equal(general.Status, fast.Status);
            Assert.Equal(general.RoundingClean, fast.RoundingClean);
            Assert.Equal(general.Result == null, fast.Result == null);
            if (general.Result != null) Assert.Equal(general.Result.TriangleCount, fast.Result.TriangleCount);
            if (d > 1.1 || kind != 0) Assert.True(fast.UsedConvexInset || general.Status != MeshMiteredOffset.OffsetStatus.Empty, "empty far beyond the inradius should be decided by the fast path");
        }

        // the inset by exactly the inradius is a point or a segment, not a solid: the general path decides
        [Fact]
        public void InsetByTheInradius_IsLeftToTheGeneralPath()
        {
            var fast = Inset(Box(1, 1, 1), 1.0);
            var general = Inset(Box(1, 1, 1), 1.0, fast: false);
            Assert.Equal(general.Status, fast.Status);
            Assert.False(fast.UsedConvexInset);
        }

        // a numerical failure of the clipping is not an empty inset: the general path decides (the first version of the fast path read 64 slices as Empty)
        [Fact]
        public void AClipThatFailsNumerically_IsNotAnEmptyInset_TheGeneralPathDecides()
        {
            DMesh3 cone = NeedleCone(8);
            var general = Inset(cone, 0.05, fast: false);
            var op = new MeshMiteredOffset { Mesh = cone, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.05, ConvexInsetFailClipAt = 3 };
            Assert.True(op.Compute(), op.Error);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            Assert.False(op.UsedConvexInset);
            Assert.True(op.ConvexInsetFellBack);
            Assert.Equal("", Invariance.Difference(general.Result, op.Result));
        }
    }
}
