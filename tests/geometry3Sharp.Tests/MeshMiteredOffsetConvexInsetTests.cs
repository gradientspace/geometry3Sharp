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

        // the largest distance by which a vertex lies on the outer side of a face plane (world units)
        static double OuterDistance(DMesh3 m)
        {
            double worst = 0;
            foreach (int t in m.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                m.GetTriVertices(t, ref a, ref b, ref c);
                Vector3d n = (b - a).Cross(c - a).Normalized;
                foreach (int v in m.VertexIndices())
                    worst = Math.Max(worst, n.Dot(m.GetVertex(v) - a));
            }
            return worst;
        }

        // the tolerance: a reflex solid whose worst vertex is on the outer side by D is convex for a tolerance above D / d and not below it (so a mutant on the
        // constant, or on the comparison, dies); 1e-3 d, the weld radius, is far above the default tolerance 1e-4 d
        [Fact]
        public void Tolerance_JustAboveTheOuterDistanceTakesTheFastPath_JustBelowTheGeneralPath()
        {
            double d = 0.2;
            DMesh3 dimple = BoxWithDimple(1e-3 * d);
            double ratio = OuterDistance(dimple) / d;
            Assert.InRange(ratio, 1e-4, 1e-2);
            MeshMiteredOffset At(double tolerance) { var o = new MeshMiteredOffset { Mesh = dimple, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d, ConvexInsetTolerance = tolerance, ConvexInsetUlps = 0 }; Assert.True(o.Compute(), o.Error); return o; }
            var above = At(ratio * 1.2);
            var below = At(ratio * 0.8);
            Assert.True(above.UsedConvexInset);
            Assert.False(below.UsedConvexInset);
            Assert.InRange(Invariance.Volume(above.Result), Invariance.Volume(below.Result) * (1 - 1e-3), Invariance.Volume(below.Result) * (1 + 1e-3));
            // the default floor, 1e-6 d (the ulp term of a box at the origin is 1e-13 d): a dimple of 1e-3 d (ratio above it) is the general path, one of 1e-9 d (ratio below) the fast path
            Assert.False(Inset(BoxWithDimple(1e-3 * d), d).UsedConvexInset);
            Assert.True(Inset(BoxWithDimple(1e-9 * d), d).UsedConvexInset);
            Assert.Equal(1e-6, MeshMiteredOffset.ConvexInsetToleranceFactor);
            Assert.Equal(64, MeshMiteredOffset.ConvexInsetUlpMultiplier);
            Assert.Equal(1e-2, MeshMiteredOffset.ConvexInsetMaxToleranceFactor);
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
            // the exact test (tolerance 0): the shallow dimple takes the general path, an exactly convex box the fast path, the cone (float radii) the general path
            var exact = new MeshMiteredOffset { Mesh = BoxWithDimple(1e-12), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d, ConvexInsetTolerance = 0, ConvexInsetUlps = 0 };
            Assert.True(exact.Compute(), exact.Error);
            Assert.False(exact.UsedConvexInset);
            Assert.InRange(Invariance.Volume(shallow.Result), Invariance.Volume(exact.Result) * (1 - 1e-6), Invariance.Volume(exact.Result) * (1 + 1e-6));
            var box = new MeshMiteredOffset { Mesh = Box(2, 1, 1.5), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d, ConvexInsetTolerance = 0, ConvexInsetUlps = 0 };
            Assert.True(box.Compute(), box.Error);
            Assert.True(box.UsedConvexInset);
            var cone = new MeshMiteredOffset { Mesh = NeedleCone(6), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.05, ConvexInsetTolerance = 0, ConvexInsetUlps = 0 };
            Assert.True(cone.Compute(), cone.Error);
            Assert.False(cone.UsedConvexInset);
        }

        // the fast and the general result of a nearly convex input are the same solid within a small fraction of d: volume and the distance of each result's vertices to the other surface
        [Theory]
        [InlineData(6)]
        [InlineData(8)]
        public void NeedleCone_FastAndGeneral_AgreeWithinAThousandthOfD(int slices)
        {
            DMesh3 cone = NeedleCone(slices);
            double d = 0.05;
            var fast = Inset(cone, d);
            var general = Inset(cone, d, fast: false);
            Assert.True(fast.UsedConvexInset);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(fast.Result, checkSelfIntersections: true));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(general.Result, checkSelfIntersections: true));
            Assert.InRange(Invariance.Volume(fast.Result), Invariance.Volume(general.Result) * (1 - 1e-6), Invariance.Volume(general.Result) * (1 + 1e-6));
            var treeFast = new DMeshAABBTree3(fast.Result, true);
            var treeGeneral = new DMeshAABBTree3(general.Result, true);
            double worst = 0;
            foreach (int v in fast.Result.VertexIndices()) { treeGeneral.FindNearestTriangle(fast.Result.GetVertex(v), out double d2); worst = Math.Max(worst, Math.Sqrt(d2)); }
            foreach (int v in general.Result.VertexIndices()) { treeFast.FindNearestTriangle(general.Result.GetVertex(v), out double d2); worst = Math.Max(worst, Math.Sqrt(d2)); }
            Assert.True(worst < 1e-3 * d, "worst vertex distance " + worst + " = " + worst / d + " d");
        }

        // the weld radius, 1e-3 d: the top of a frustum (a pyramid cut flat) whose inset has a top square of side 4e-3 d keeps its four corners; one of 1e-4 d is welded to one apex
        [Fact]
        public void Weld_DoesNotMergeVerticesFurtherApartThanItsRadius()
        {
            // frustum: base half-width 4, top half-width 1, height 8; the lateral planes tilt by atan(3/8), the inset of the top square has half-width
            // ht - d (1/cos - tan * ...) computed here from the planes
            double tilt = Math.Atan(3.0 / 8.0), perp = 1.0 / Math.Cos(tilt);
            // half-width of the inset top: the lateral plane at the height 8 - d, minus d / cos(tilt): 1 + (3/8) d - d perp
            Func<double, double> halfWidth = dd => 1 + 0.375 * dd - dd * perp;
            Func<double, double> dForHalfWidth = target => { double lo = 0.01, hi = 5; for (int i = 0; i < 100; ++i) { double mid = 0.5 * (lo + hi); if (halfWidth(mid) > target * mid) lo = mid; else hi = mid; } return 0.5 * (lo + hi); };
            // d with the top half-width = 2e-3 d (side 4e-3 d) and = 5e-5 d (side 1e-4 d)
            double dWide = dForHalfWidth(2e-3), dNarrow = dForHalfWidth(5e-5);
            DMesh3 frustum = Frustum(4, 1, 8);
            var wide = Inset(frustum, dWide);
            var narrow = Inset(frustum, dNarrow);
            Assert.True(wide.UsedConvexInset && narrow.UsedConvexInset);
            AssertClosedManifoldFinite(wide.Result, "wide");
            AssertClosedManifoldFinite(narrow.Result, "narrow");
            Assert.Equal(8, wide.Result.VertexCount);        // the base square and the top square
            Assert.Equal(5, narrow.Result.VertexCount);      // the top square welded to the apex
        }

        // a frustum: a square base of half-width b at z = 0, a square top of half-width t at z = h
        static DMesh3 Frustum(double b, double t, double h)
        {
            var m = new DMesh3();
            var v = new int[8];
            double[] hw = { b, b, b, b, t, t, t, t };
            for (int i = 0; i < 8; ++i) v[i] = m.AppendVertex(new Vector3d(((i & 1) == 0 ? -1 : 1) * hw[i], ((i & 2) == 0 ? -1 : 1) * hw[i], i < 4 ? 0 : h));
            Action<int, int, int, int> quad = (a, bb, c, dd) => { m.AppendTriangle(v[a], v[bb], v[c]); m.AppendTriangle(v[a], v[c], v[dd]); };
            quad(0, 2, 3, 1); quad(4, 5, 7, 6); quad(0, 1, 5, 4); quad(2, 6, 7, 3); quad(0, 4, 6, 2); quad(1, 3, 7, 5);
            return m;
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
            // a corrupted fast result: one triangle missing (not closed), one moved out of the input (the lower bound of the distance window), one too deep (the upper bound)
            foreach (int variant in new[] { 0, 1, 2 }) {
                op.ConvexInsetResultHook = c => {
                    var bad = new DMesh3(c);
                    if (variant == 0) bad.RemoveTriangle(0, true, false);
                    else if (variant == 1) foreach (int v in bad.VertexIndices().ToList()) bad.SetVertex(v, bad.GetVertex(v) * 1.5);
                    else foreach (int v in bad.VertexIndices().ToList()) bad.SetVertex(v, bad.GetVertex(v) * 0.9);        // deeper than d: only the upper bound sees it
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

        // the two branches of the emptiness decision: empty by a margin (every vertex outside, also with the planes moved by 1e-3 d less) is decided by the fast path;
        // empty only within the margin (the inradius 1 of the box and d = 1.0005) is left to the general path, which decides it; and the 64-slice cone that the first version read as Empty is not
        [Fact]
        public void EmptyInset_ByAMargin_IsTheFastPaths_WithinTheMargin_TheGeneralPaths()
        {
            var far = Inset(Box(1, 1, 1), 1.05);
            var farGeneral = Inset(Box(1, 1, 1), 1.05, fast: false);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Empty, far.Status);
            Assert.True(far.UsedConvexInset);
            Assert.Equal(farGeneral.Status, far.Status);
            var near = Inset(Box(1, 1, 1), 1.0005);
            var nearGeneral = Inset(Box(1, 1, 1), 1.0005, fast: false);
            Assert.False(near.UsedConvexInset);
            Assert.Equal(nearGeneral.Status, near.Status);
            var cone64 = Inset(NeedleCone(64), 0.05);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, cone64.Status);
            Assert.True(cone64.UsedConvexInset);
            Assert.True(cone64.Result.TriangleCount > 0);
        }

        // the ulp term of the tolerance: a cone far from the origin (UTM, millimetres) has its outer-side noise at the ulp of its coordinates, not at 1e-6 d. With the floor alone it
        // takes the general path; with k ulp it takes the fast path if k ulp is above its measured outer distance D and the general path below it (so a mutant on the term dies)
        [Fact]
        public void UlpTerm_FollowsTheInputsPrecision_JustAboveTheNoiseFastPath_JustBelowTheGeneralPath()
        {
            Similarity utm = Similarity.RotatedUtmMillimetre;
            DMesh3 cone = Invariance.Transformed(NeedleCone(8), utm);
            double d = utm.ApplyLength(0.05);
            double noise = OuterDistance(cone);
            var box = cone.GetBounds();
            double largest = Math.Max(Math.Max(Math.Abs(box.Min.x), Math.Abs(box.Max.x)), Math.Max(Math.Max(Math.Abs(box.Min.y), Math.Abs(box.Max.y)), Math.Max(Math.Abs(box.Min.z), Math.Abs(box.Max.z))));
            double ulp = Math.Pow(2, Math.Floor(Math.Log(largest, 2)) - 52);
            output.WriteLine($"noise {noise:E2} = {noise / ulp:F2} ulp = {noise / d:E2} d; floor 1e-6 d = {1e-6 * d:E2}");
            Assert.True(noise > 1e-6 * d, "the cone's noise is below the floor: this frame does not test the ulp term");
            Assert.True(noise < 64 * ulp);
            MeshMiteredOffset At(double ulps) { var o = new MeshMiteredOffset { Mesh = cone, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d, ConvexInsetUlps = ulps }; Assert.True(o.Compute(), o.Error); return o; }
            Assert.False(At(0).UsedConvexInset);
            Assert.False(At(0.8 * noise / ulp).UsedConvexInset);
            Assert.True(At(1.2 * noise / ulp).UsedConvexInset);
            Assert.True(At(MeshMiteredOffset.ConvexInsetUlpMultiplier).UsedConvexInset);
        }

        // a convex patch that bulges (the top of the box [-1, 1]^3 as a fan around (0, 0, 1 + h), a tent of 9e-6 over a face of 2: its normals differ by 1e-5 rad, within the
        // coplanarity threshold of the general path, which merges them) must not be cut at its rim: the inset follows the tent (the review of the first version: 0.9 d too deep)
        static DMesh3 BoxWithTent(double h)
        {
            var m = new DMesh3();
            var v = new int[8];
            for (int i = 0; i < 8; ++i) v[i] = m.AppendVertex(new Vector3d((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            Action<int, int, int, int> quad = (a, b, c, d) => { m.AppendTriangle(v[a], v[b], v[c]); m.AppendTriangle(v[a], v[c], v[d]); };
            quad(0, 2, 3, 1); quad(0, 1, 5, 4); quad(2, 6, 7, 3); quad(0, 4, 6, 2); quad(1, 3, 7, 5);
            int apex = m.AppendVertex(new Vector3d(0, 0, 1 + h));
            int[] ring = { 4, 5, 7, 6 };
            for (int i = 0; i < 4; ++i) m.AppendTriangle(v[ring[i]], v[ring[(i + 1) % 4]], apex);
            return m;
        }

        [Theory]
        [InlineData(9e-6, 1e-5)]
        [InlineData(9e-6, 2e-5)]
        [InlineData(5e-6, 1e-5)]
        [InlineData(9e-6, 1e-4)]
        public void BulgingPatch_TheFastInsetFollowsTheBulge_AsTheGeneralPathDoes(double h, double d)
        {
            DMesh3 tent = BoxWithTent(h);
            var fast = Inset(tent, d);
            var general = Inset(tent, d, fast: false);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, fast.Status);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, general.Status);
            double topFast = fast.Result.GetBounds().Max.z, topGeneral = general.Result.GetBounds().Max.z;
            Assert.True(Math.Abs(topFast - topGeneral) <= 1e-3 * d, $"top {topFast:R} against {topGeneral:R}: {(topFast - topGeneral) / d:F3} d");
            Assert.InRange(Invariance.Volume(fast.Result), Invariance.Volume(general.Result) * (1 - 1e-9), Invariance.Volume(general.Result) * (1 + 1e-9));
        }

        // the plane check of the result (review B1): with every patch forced to one plane (the flatness test skipped) the tent of 9e-6 over d = 1e-5 is cut 0.9 d too deep, and no
        // vertex of the result sees it (the maximum of the distance is inside a facet); the check of the input vertices of each plane's faces does, and the general path runs
        [Theory]
        [InlineData(9e-6, 1e-5)]
        [InlineData(5e-6, 1e-5)]
        [InlineData(9e-6, 1e-4)]
        public void BulgingPatch_WithOnePlanePerPatchForced_TheResultIsRefusedAndTheGeneralPathRuns(double h, double d)
        {
            DMesh3 tent = BoxWithTent(h);
            var general = Inset(tent, d, fast: false);
            var op = new MeshMiteredOffset { Mesh = tent, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d, ConvexInsetForcePatchPlanes = true };
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.ConvexInsetFellBack);
            Assert.False(op.UsedConvexInset);
            Assert.Equal("", Invariance.Difference(general.Result, op.Result));
        }

        // the slab of half thickness h far from the origin: the world coordinates are multiples of the ulp 2^-30 (5.6e6), the inset d = 1075 ulp is above 1024 ulp; tau is then the cap
        // 1e-2 d (64 ulp would be 6 % d), above the weld 1e-3 d
        static DMesh3 Translated(DMesh3 m, double t)
        {
            var r = new DMesh3(m);
            foreach (int v in r.VertexIndices().ToList()) r.SetVertex(v, r.GetVertex(v) + new Vector3d(t, t, t));
            return r;
        }

        const double Ulp56 = 1.0 / (1 << 30);     // the ulp of coordinates in [2^22, 2^23)

        // the emptiness margin is max(1e-3 d, tau): a slab thinner than d by 5 ulp (4.7e-9: above 1e-3 d = 1e-9, below tau = 1e-8) is empty only within the margin, so the general path decides;
        // a margin of 1e-3 d alone would call it empty
        [Fact]
        public void EmptyInset_ByLessThanTau_InAFarFrame_IsLeftToTheGeneralPath()
        {
            double d = 1075 * Ulp56, h = 1070 * Ulp56;
            DMesh3 slab = Translated(DegenerateFamilies.Box(new Vector3d(-1, -1, -h), new Vector3d(1, 1, h)), 5.6e6);
            var fast = Inset(slab, d);
            var general = Inset(slab, d, fast: false);
            Assert.False(fast.UsedConvexInset);
            Assert.Equal(general.Status, fast.Status);
        }

        // the cap 1e-2 d of tau: at d = 1075 ulp the term 64 ulp is 6 % d; a box whose outer distance is about 3 % d (a dimple of 1.5 % d) is not convex within 1e-2 d and takes the general path;
        // without the cap tau would be 6 % d and the fast path would take it
        [Fact]
        public void TauIsCappedAtAHundredthOfD_AnOuterDistanceOfThreePercentTakesTheGeneralPath()
        {
            double d = 1075 * Ulp56;
            DMesh3 dimple = Translated(BoxWithDimple(0.015 * d), 5.6e6);
            double outer = OuterDistance(dimple);
            Assert.True(outer > 0.02 * d && outer < 64 * Ulp56, $"outer {outer / d:F3} d");
            var op = Inset(dimple, d);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            Assert.False(op.UsedConvexInset);
        }

        // the vertex bounds of the result are tight: d - tau - weld to d + tau + weld, much narrower than the 0.9 d / 1.1 d window of the general checks. A box inset by 0.2 with its
        // vertices scaled by 1.01 (4 % d shallower) or 0.99 (4 % d deeper) is refused, and the general path's result is returned
        [Theory]
        [InlineData(1.01)]
        [InlineData(0.99)]
        public void AResultFourPercentOffTheDistance_IsRefused(double scale)
        {
            DMesh3 box = Box(1, 1, 1);
            var general = Inset(box, 0.2, fast: false);
            var op = new MeshMiteredOffset { Mesh = box, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.2 };
            op.ConvexInsetResultHook = c => { var bad = new DMesh3(c); foreach (int v in bad.VertexIndices().ToList()) bad.SetVertex(v, bad.GetVertex(v) * scale); return bad; };
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.ConvexInsetFellBack);
            Assert.False(op.UsedConvexInset);
            Assert.Equal("", Invariance.Difference(general.Result, op.Result));
        }

        // in the far frame tau is 1e-2 d, so a result 0.5 % d off the distance (above the weld 1e-3 d, below tau) is still accepted: the bounds of the result are d +- (tau + weld), not d +- weld
        [Theory]
        [InlineData(0.0)]
        [InlineData(1.0)]
        [InlineData(-1.0)]
        public void AResultHalfAPercentOffTheDistance_InAFarFrame_IsAcceptedWithinTau(double sign)
        {
            double d = 1075 * Ulp56, t = 5.6e6;
            DMesh3 box = Translated(Box(1, 1, 1), t);
            var op = new MeshMiteredOffset { Mesh = box, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d };
            // (the hook sees the work frame, a power-of-two scaling of the world: the box's centre is the centroid of its vertices)
            op.ConvexInsetResultHook = c => { var r = new DMesh3(c); var c0 = Vector3d.Zero; foreach (int v in r.VertexIndices()) c0 += r.GetVertex(v); c0 /= r.VertexCount; foreach (int v in r.VertexIndices().ToList()) r.SetVertex(v, c0 + (r.GetVertex(v) - c0) * (1 + sign * 0.005 * d)); return r; };
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.UsedConvexInset, "fell back: " + op.ConvexInsetFellBack + " status " + op.Status + " " + op.Error);
            Assert.False(op.ConvexInsetFellBack);
        }
    }
}
