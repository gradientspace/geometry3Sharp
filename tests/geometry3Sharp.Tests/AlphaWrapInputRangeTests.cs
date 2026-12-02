using System;
using System.Collections.Generic;
using System.IO;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> the supported input range of MeshAlphaWrap (docs/QA.md 2.5a): outside, InvalidInput, no hang, no false success </summary>
    public class AlphaWrapInputRangeTests
    {
        static DMesh3 Sphere(double scale)
        {
            DMesh3 m = DegenerateFamilies.Sphere(3);
            foreach (int v in m.VertexIndices()) m.SetVertex(v, scale * m.GetVertex(v));
            return m;
        }

        static DMesh3 BoxWithTinyCoordinate(double size, double tiny)
        {
            var m = new DMesh3();
            for (int i = 0; i < 8; ++i)
                m.AppendVertex(new Vector3d(
                    (i & 1) == 0 ? tiny : size,
                    (i & 2) == 0 ? 0 : size,
                    (i & 4) == 0 ? 0 : size));
            int[][] quads = {
                new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 },
                new[] { 2, 6, 7, 3 }, new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 }
            };
            foreach (var q in quads) {
                m.AppendTriangle(q[0], q[1], q[2]);
                m.AppendTriangle(q[0], q[2], q[3]);
            }
            return m;
        }

        static void AssertCleanEnclosingWrap(MeshAlphaWrap w, DMesh3 input, string label)
        {
            Assert.Equal(MeshAlphaWrap.WrapStatus.Success, w.Status);
            Assert.NotNull(w.Result);
            Assert.True(w.Result.IsClosed(), label + ": not closed");
            Assert.Equal("", MeshRobustRepair.NotCleanReason(w.Result, true));
            foreach (int v in w.Result.VertexIndices())
                Assert.True(w.Result.GetVertex(v).IsFinite, label + ": non-finite vertex");
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(w.Result));
            var combined = new DMesh3(w.Result);
            MeshEditor.Append(combined, input);
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(combined));
            var spatial = new DMeshAABBTree3(w.Result, true);
            foreach (int v in input.VertexIndices())
                Assert.True(spatial.WindingNumber(input.GetVertex(v)) > 0.99, label + ": input vertex outside wrap");
        }

        [Theory]
        [InlineData(-200)]
        [InlineData(-180)]
        [InlineData(180)]
        [InlineData(200)]
        [InlineData(-700)]
        [InlineData(700)]
        public void OutsideRange_InvalidInput_NoHang(int e)
        {
            var w = new MeshAlphaWrap(Sphere(Math.Pow(2, e))) { RelativeAlpha = 5, RelativeOffset = 100 };
            bool ok = true;
            Assert.True(Timed.Finishes(() => ok = w.Compute(), TimeSpan.FromSeconds(20)));
            Assert.False(ok);
            Assert.Equal(MeshAlphaWrap.WrapStatus.InvalidInput, w.Status);
            Assert.StartsWith("outside the supported range", w.Error);
        }

        // FINDINGS 4: coordinates of 1e-276 next to an extent of 3e17 are normal doubles within [2^-128, 2^128]
        // by largest magnitude; verify they wrap cleanly with all input vertices strictly inside (never a false success)
        [Fact]
        public void TinyCoordinatesNextToLargeExtent_NoFalseSuccess()
        {
            var m = new DMesh3();
            m.AppendVertex(new Vector3d(9.477270473290355E-276, 3.610388751729659E-276, 9.477270473290355E-276));
            m.AppendVertex(new Vector3d(2.8823037615171174E+17, 3.610388751729659E-276, 9.477270473290355E-276));
            m.AppendVertex(new Vector3d(9.477270473290355E-276, 2.8823037615171174E+17, 9.477270473290355E-276));
            m.AppendVertex(new Vector3d(9.477270473290355E-276, 3.610388751729659E-276, 2.8823037615171174E+17));
            m.AppendTriangle(0, 2, 1); m.AppendTriangle(0, 1, 3); m.AppendTriangle(0, 3, 2); m.AppendTriangle(1, 2, 3);
            var w = new MeshAlphaWrap(m) { RelativeAlpha = 5, RelativeOffset = 100, MaxThreads = 1 };
            Assert.True(w.Compute(), w.Error);
            AssertCleanEnclosingWrap(w, m, "FINDINGS 4");
            AlphaWrapTests.AssertSeparationBound(w, "FINDINGS 4");
        }

        // regression #2097: normal-scale meshes with tiny nonzero normal coordinates below 2^-128 (eg near-zero
        // vertices preserved by double-precision ASCII STL parsing) must wrap cleanly and deterministically
        [Theory]
        [InlineData(1e-40)]
        [InlineData(1.401298464324817e-45)]     // float32 min subnormal, still a normal double
        [InlineData(1e-100)]
        [InlineData(1e-300)]
        [InlineData(2.2250738585072014e-308)]   // exact 2^-1022 (MinNormal)
        public void TinyNonZeroCoordinateBelowRangeMin_WrapsCleanly(double tiny)
        {
            DMesh3 m = BoxWithTinyCoordinate(16.0, tiny);
            var w1 = new MeshAlphaWrap(m) { RelativeAlpha = 5, RelativeOffset = 100, MaxThreads = 1 };
            var w4 = new MeshAlphaWrap(m) { RelativeAlpha = 5, RelativeOffset = 100, MaxThreads = 4 };
            Assert.True(w1.Compute(), w1.Error);
            Assert.True(w4.Compute(), w4.Error);
            AssertCleanEnclosingWrap(w1, m, $"tiny={tiny:G17} t=1");
            AssertCleanEnclosingWrap(w4, m, $"tiny={tiny:G17} t=4");
            AlphaWrapTests.AssertSeparationBound(w1, $"tiny={tiny:G17}");
            Assert.Equal("", Invariance.Difference(w1.Result, w4.Result));
        }

        // regression #2097 end-to-end: procedural ASCII STL with a near-zero coordinate (1e-50) parsed by STLReader in double
        [Fact]
        public void AsciiStlWithTinyNearZeroCoordinate_WrapsCleanly()
        {
            const string stl = @"solid tiny_zero
facet normal 0 0 -1
  outer loop
    vertex 1e-50 0 0
    vertex 0 16 0
    vertex 16 0 0
  endloop
endfacet
facet normal 0 -1 0
  outer loop
    vertex 1e-50 0 0
    vertex 16 0 0
    vertex 0 0 16
  endloop
endfacet
facet normal -1 0 0
  outer loop
    vertex 1e-50 0 0
    vertex 0 0 16
    vertex 0 16 0
  endloop
endfacet
facet normal 1 1 1
  outer loop
    vertex 16 0 0
    vertex 0 16 0
    vertex 0 0 16
  endloop
endfacet
endsolid tiny_zero
";
            var builder = new DMesh3Builder();
            IOReadResult read = new STLReader().Read(new StringReader(stl), ReadOptions.Defaults, builder);
            Assert.Equal(IOCode.Ok, read.code);
            DMesh3 m = builder.Meshes[0];
            bool sawTiny = false;
            foreach (int v in m.VertexIndices()) {
                double ax = Math.Abs(m.GetVertex(v).x);
                if (ax > 0 && ax < 2.9387358770557188e-39) sawTiny = true;
            }
            Assert.True(sawTiny, "STLReader should preserve 1e-50 in double precision");
            var w = new MeshAlphaWrap(m) { RelativeAlpha = 5, RelativeOffset = 100, MaxThreads = 1 };
            Assert.True(w.Compute(), w.Error);
            AssertCleanEnclosingWrap(w, m, "ascii stl 1e-50");
        }

        // invariance over Similarity.All() for a mesh containing a tiny normal coordinate (1e-50)
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void TinyNonZeroCoordinateBelowRangeMin_SimilarityAll(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 input = BoxWithTinyCoordinate(10.0, 1e-50);
            var w0 = new MeshAlphaWrap(input) { RelativeAlpha = 5, RelativeOffset = 100, MaxThreads = 1 };
            Assert.True(w0.Compute(), w0.Error);
            DMesh3 transformed = Invariance.Transformed(input, s);
            var w = new MeshAlphaWrap(transformed) { RelativeAlpha = 5, RelativeOffset = 100, MaxThreads = 1 };
            if (s.IsRotated) {
                w.Alpha = s.ApplyLength(w0.UsedAlpha);
                w.Offset = s.ApplyLength(w0.UsedOffset);
            }
            Assert.True(w.Compute(), $"{s.Name}: {w.Error}");
            AssertCleanEnclosingWrap(w, transformed, s.Name);
            AlphaWrapTests.AssertSeparationBound(w, s.Name);
            if (s.IsExact)
                Assert.Equal("", Invariance.GeometricDifference(w0.Result, Invariance.MappedBack(w.Result, s)));
        }

        // reuse across valid tiny-coordinate inputs and subnormal / out-of-range refusals (no stale Result or Error)
        [Fact]
        public void TinyNonZeroCoordinateBelowRangeMin_ReuseAndSubnormalRefusal()
        {
            DMesh3 valid = BoxWithTinyCoordinate(10.0, 1e-50);
            DMesh3 subnormalMin = BoxWithTinyCoordinate(10.0, double.Epsilon);                               // 2^-1074
            DMesh3 subnormalMax = BoxWithTinyCoordinate(10.0, BitConverter.Int64BitsToDouble(0x000FFFFFFFFFFFFFL)); // 2^-1022 - 2^-1074

            var w = new MeshAlphaWrap(valid) { RelativeAlpha = 5, RelativeOffset = 100, MaxThreads = 1 };
            Assert.True(w.Compute(), w.Error);
            AssertCleanEnclosingWrap(w, valid, "reuse call 1");
            DMesh3 first = new DMesh3(w.Result);

            // second call on the same instance is bit-identical
            Assert.True(w.Compute(), w.Error);
            Assert.Equal("", Invariance.Difference(first, w.Result));

            // switching to a subnormal input fails cleanly and clears Result
            foreach (DMesh3 bad in new[] { subnormalMin, subnormalMax }) {
                w.Mesh = bad;
                Assert.False(w.Compute());
                Assert.Equal(MeshAlphaWrap.WrapStatus.InvalidInput, w.Status);
                Assert.StartsWith("outside the supported range", w.Error);
                Assert.Contains("subnormal", w.Error);
                Assert.Null(w.Result);
            }

            // switching back to the valid input succeeds with the exact same mesh
            w.Mesh = valid;
            Assert.True(w.Compute(), w.Error);
            Assert.Equal("", Invariance.Difference(first, w.Result));
            Assert.Null(w.Error);

            // a single point whose largest coordinate is below 2^-128 is still outside range
            var tinyPt = new MeshAlphaWrap(new List<Vector3d> { new Vector3d(1e-200, 0, 0) }) { Alpha = 1e-201, Offset = 1e-202 };
            Assert.False(tinyPt.Compute());
            Assert.Equal(MeshAlphaWrap.WrapStatus.InvalidInput, tinyPt.Status);
            Assert.StartsWith("outside the supported range", tinyPt.Error);

            // all-zero input (biggest == 0) is not rejected as outside range (fails InvalidParameters for relative alpha)
            var zeroPt = new MeshAlphaWrap(new List<Vector3d> { Vector3d.Zero }) { RelativeAlpha = 5, RelativeOffset = 100 };
            Assert.False(zeroPt.Compute());
            Assert.Equal(MeshAlphaWrap.WrapStatus.InvalidParameters, zeroPt.Status);

            // negative subnormal is refused; -0.0 is accepted as zero
            DMesh3 negSub = BoxWithTinyCoordinate(10.0, -double.Epsilon);
            w.Mesh = negSub;
            Assert.False(w.Compute());
            Assert.Equal(MeshAlphaWrap.WrapStatus.InvalidInput, w.Status);
            Assert.Contains("subnormal", w.Error);

            DMesh3 negZero = BoxWithTinyCoordinate(10.0, -0.0);
            w.Mesh = negZero;
            Assert.True(w.Compute(), w.Error);
            AssertCleanEnclosingWrap(w, negZero, "neg zero");
        }

        // bounds-review counterexamples: tiny normal primitives near the origin next to a normal-scale mesh must not
        // produce NaN closest points, non-unit slab normals, or false separating-axis pruning in AlphaWrapOracle
        [Fact]
        public void TinyPrimitivesNearOrigin_OracleNoNaNAndNoFalsePruning()
        {
            // 1. ClosestOnTriangle on a 2^-260 triangle queried from height 0.01 (va+vb+vc = 2^-1040 subnormal)
            //    and on a 1e-50 triangle queried from unit distance (bp == ap previously caused d1 - d3 == 0 -> 0/0 = NaN)
            double s260 = Math.Pow(2, -260);
            Vector3d a = Vector3d.Zero, b = new Vector3d(s260, 0, 0), c = new Vector3d(0, s260, 0);
            Vector3d q = AlphaWrapOracle.ClosestOnTriangle(new Vector3d(0.25 * s260, 0.25 * s260, 0.01), a, b, c);
            Assert.True(q.IsFinite, "ClosestOnTriangle returned non-finite");
            Assert.True(q.Distance(new Vector3d(0.25 * s260, 0.25 * s260, 0)) <= 1e-12 * s260);
            Vector3d q50 = AlphaWrapOracle.ClosestOnTriangle(
                new Vector3d(1, 1, 0), Vector3d.Zero, new Vector3d(1e-50, -1e-50, 0), new Vector3d(1e-50, 1e-50, 0));
            Assert.True(q50.IsFinite, "ClosestOnTriangle 1e-50 far query returned non-finite");
            Assert.True(q50.Distance(new Vector3d(1e-50, 1e-50, 0)) <= 1e-12 * 1e-50);

            // 2. set_slab on a ~2^-268.35 triangle (previously |N| = 1.2247 caused false pruning in tet_rec and entry_rec)
            double sSlab = Math.Sqrt(Math.Sqrt(1.4999) * Math.Pow(2, -537));
            var slabTri = new List<Vector3d> { Vector3d.Zero, new Vector3d(sSlab, 0, 0), new Vector3d(0, sSlab, 0) };
            var slabOracle = new AlphaWrapOracle(slabTri, new List<Vector3d>());
            double margin = 0.01;
            // tet whose lowest z is 0.85 * margin (< margin): must touch and segment must enter
            Assert.True(slabOracle.TetrahedronTouches(
                new Vector3d(0, 0, 0.85 * margin), new Vector3d(0.01, 0, 0.85 * margin),
                new Vector3d(0, 0.01, 0.85 * margin), new Vector3d(0, 0, 2 * margin), margin));
            double tEntry = slabOracle.FirstEntry(new Vector3d(0, 0, 2 * margin), new Vector3d(0, 0, 0.85 * margin), margin);
            Assert.True(tEntry >= 0 && tEntry <= 1, "FirstEntry falsely pruned slab node");

            // 3. separated / tet_primitive_touch on a ~2^-537 segment (previously subnormal l2 caused false separation)
            double peY = Math.Sqrt(1.4999) * Math.Pow(2, -537);
            var segTris = new List<Vector3d> { Vector3d.Zero, new Vector3d(0, peY, 0), new Vector3d(0, 0.5 * peY, 0) };
            var segOracle = new AlphaWrapOracle(segTris, new List<Vector3d>());
            Assert.Equal(1, segOracle.Segments);
            double mUnsq = 1e-8;
            Assert.True(segOracle.TetrahedronTouches(
                new Vector3d(-0.5, 0, 0.85 * mUnsq), new Vector3d(0.5, 0, 0.85 * mUnsq),
                new Vector3d(0, 0, 2 * mUnsq), new Vector3d(0, 0.5, 2 * mUnsq), mUnsq));
            // squared path (margin = 2^60): true distance 0.90 * margin < margin must still touch
            double mSq = Math.Pow(2, 60);
            Assert.True(segOracle.TetrahedronTouches(
                new Vector3d(-1, 0, 0.90 * mSq), new Vector3d(1, 0, 0.90 * mSq),
                new Vector3d(0, 0, 2 * mSq), new Vector3d(0, 1, 2 * mSq), mSq));

            // 4. end-to-end wrap of a unit cube at [1, 2]^3 plus a tiny 2^-260 triangle at the origin encloses both
            DMesh3 m = BoxWithTinyCoordinate(1.0, 0.0);
            foreach (int v in m.VertexIndices()) m.SetVertex(v, m.GetVertex(v) + Vector3d.One);
            int v0 = m.AppendVertex(a), v1 = m.AppendVertex(b), v2 = m.AppendVertex(c);
            m.AppendTriangle(v0, v1, v2);
            var w = new MeshAlphaWrap(m) { RelativeAlpha = 5, RelativeOffset = 100, MaxThreads = 1 };
            Assert.True(w.Compute(), w.Error);
            AssertCleanEnclosingWrap(w, m, "unit cube + 2^-260 tri");
        }

        // a point cluster far from the origin compared to its extent (FINDINGS 8) is reported, not failed late
        [Fact]
        public void ClusterFarFromTheOrigin_InvalidInput()
        {
            var pts = new List<Vector3d>();
            var rnd = new Random(1);
            for (int i = 0; i < 20; ++i) pts.Add(new Vector3d(-26.5 + 5e-14 * rnd.NextDouble(), -26.5 + 5e-14 * rnd.NextDouble(), -26.5 + 5e-14 * rnd.NextDouble()));
            var w = new MeshAlphaWrap(pts) { RelativeAlpha = 5, RelativeOffset = 100 };
            Assert.False(w.Compute());
            Assert.Equal(MeshAlphaWrap.WrapStatus.InvalidInput, w.Status);
        }

        [Theory]
        [InlineData(-120)]
        [InlineData(-60)]
        [InlineData(0)]
        [InlineData(60)]
        [InlineData(120)]
        public void InsideRange_Success_Pow2BitIdentical(int e)
        {
            double s = Math.Pow(2, e);
            var w0 = new MeshAlphaWrap(Sphere(1)) { RelativeAlpha = 5, RelativeOffset = 100 };
            Assert.True(w0.Compute());
            var w = new MeshAlphaWrap(Sphere(s)) { RelativeAlpha = 5, RelativeOffset = 100 };
            Assert.True(Timed.Finishes(() => w.Compute(), TimeSpan.FromSeconds(20)));
            Assert.Equal(MeshAlphaWrap.WrapStatus.Success, w.Status);
            var back = new DMesh3(w.Result);
            foreach (int v in back.VertexIndices()) back.SetVertex(v, back.GetVertex(v) / s);
            Assert.Equal("", Invariance.Difference(w0.Result, back));
            Assert.True(w.Result.IsClosed());
        }
    }
}
