using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// UVAtlasGenerator.Padding (#2075): a Padding outside the packer's range [0, UVPacker.MaxPadding) is InvalidInput before any
    /// work (it used to leave the UVs unpacked, outside the unit square, with Success); a Padding just below the bound packs the
    /// charts into the unit square without overlaps. Over Similarity.All() (2^k scales: the same UVs bit for bit), and with a second
    /// Compute on one instance. The packer's other refusals (non-finite or too few UVs, no triangles, charts of zero size) can not
    /// be reached from the generator, whose own checks come first; its code fails closed on them (Failed with the packer's error).
    /// </summary>
    public class UVAtlasPaddingTests
    {
        public static IEnumerable<object[]> InvalidPaddings() => new[] {
            new object[] { 0.3 }, new object[] { double.NaN }, new object[] { UVPacker.MaxPadding }, new object[] { -0.001 },
            new object[] { double.PositiveInfinity }, new object[] { double.NegativeInfinity } };

        // the largest valid Padding the tests use: just below UVPacker.MaxPadding
        const double NearMax = 0.249;

        static UVAtlasGenerator Atlas(DMesh3 mesh, double padding) => new UVAtlasGenerator(mesh) { Padding = padding };

        static void AssertInvalidPadding(UVAtlasGenerator g, string step)
        {
            Assert.False(g.Compute(), step);
            Assert.Equal(UVAtlasStatus.InvalidInput, g.Status);
            Assert.Contains("Padding", g.Error);
            Assert.Null(g.AtlasMesh);
            Assert.Null(g.UV);
            Assert.Equal(0, g.ChartCount);
            Assert.Null(g.AtlasToInputVertex);
            Assert.Null(g.AtlasToInputTriangle);
            Assert.Null(g.TriangleChart);
            Assert.Null(g.Overlap);
            Assert.Null(g.StoredOverlap);
        }

        // Success, every UV finite and in the unit square, the stored float UVs those, no overlapping or inverted UV triangles,
        // and the charts at least about Padding from the border
        static void AssertPacked(UVAtlasGenerator g, DMesh3 input, string step)
        {
            Assert.True(g.Compute(), $"{step}: {g.Status} {g.Error}");
            Assert.Equal(UVAtlasStatus.Success, g.Status);
            DMesh3 m = g.AtlasMesh;
            Assert.Equal(input.TriangleCount, m.TriangleCount);
            foreach (int v in m.VertexIndices()) {
                Vector2d uv = g.UV[v];
                Assert.True(MathUtil.IsFinite(uv.x) && MathUtil.IsFinite(uv.y), $"{step}: vertex {v} {uv}");
                Assert.True(uv.x >= g.Padding * 0.99 && uv.x <= 1 - g.Padding * 0.99 && uv.y >= g.Padding * 0.99 && uv.y <= 1 - g.Padding * 0.99, $"{step}: vertex {v} {uv}");
                Assert.Equal((Vector2f)uv, m.GetVertexUV(v));
            }
            UVOverlap ov = UVOverlap.Compute(m, g.UV);
            Assert.Equal(0, ov.OverlappingPairs);
            Assert.Equal(0, ov.InvertedTriangles);
            Assert.True(g.Coverage > 0, step);
        }

        // fails on the old code: Compute returned true with Success, the UVs unpacked (in about [-3.2, 2.5] for this sphere)
        [Theory]
        [MemberData(nameof(InvalidPaddings))]
        public void Padding_OutsideThePackersRange_IsInvalidInput(double padding)
        {
            AssertInvalidPadding(Atlas(UVAtlasTests.Sphere(8), padding), "padding " + padding);
        }

        // the message names the range from UVPacker.MaxPadding, and the packer's own check uses the same constant
        [Fact]
        public void Padding_Error_NamesTheRange_LikeThePacker()
        {
            var g = Atlas(UVAtlasTests.Sphere(4), 0.3);
            g.Compute();
            Assert.Equal("Padding must be in [0, 0.25), is 0.3", g.Error);
            var packer = new UVPacker(UVAtlasTests.Sphere(4)) { UV = Enumerable.Repeat(Vector2d.Zero, 100).ToArray(), Padding = UVPacker.MaxPadding };
            ParameterizationResult r = packer.Compute();
            Assert.Equal(ParameterizationStatus.InvalidConstraints, r.Status);
            Assert.Equal("Padding must be in [0, 0.25)", r.Error);
            Assert.Equal(0.25, UVPacker.MaxPadding);
        }

        // a Padding just below the bound, and zero, pack into the unit square without overlaps
        [Theory]
        [InlineData(NearMax)]
        [InlineData(0.0)]
        public void Padding_InRange_PacksIntoTheUnitSquare(double padding)
        {
            DMesh3 sphere = UVAtlasTests.Sphere(8);
            AssertPacked(Atlas(sphere, padding), sphere, "padding " + padding);
        }

        // in every frame: the invalid Padding is InvalidInput, the one just below the bound packs; the 2^k frames give the same UVs
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Padding_Outcome_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 sphere = UVAtlasTests.Sphere(8);
            DMesh3 input = Invariance.Transformed(sphere, s);
            AssertInvalidPadding(Atlas(input, 0.3), s.Name);
            AssertInvalidPadding(Atlas(input, double.NaN), s.Name);
            var g = Atlas(input, NearMax);
            AssertPacked(g, input, s.Name);
            if (s.IsExact) {
                var identity = Atlas(sphere, NearMax);
                Assert.True(identity.Compute());
                Assert.Equal(identity.UV, g.UV);
                Assert.Equal(identity.ChartCount, g.ChartCount);
            }
        }

        // without Pack the Padding is not used, and not checked: the charts are laid out unpacked, as before
        [Fact]
        public void Padding_WithoutPack_IsNotChecked()
        {
            var g = new UVAtlasGenerator(UVAtlasTests.Sphere(8)) { Pack = false, Padding = 0.3 };
            Assert.True(g.Compute(), g.Status + " " + g.Error);
            Assert.Equal(UVAtlasStatus.Success, g.Status);
            Assert.NotNull(g.AtlasMesh);
            Assert.Equal(0, g.Overlap.OverlappingPairs);
            Assert.Equal(0, g.Overlap.InvertedTriangles);
        }

        // a second Compute on one instance: an invalid Padding clears the earlier result, a valid one after it gives the same bits
        [Fact]
        public void Padding_Reuse_ComputeTwice()
        {
            DMesh3 sphere = UVAtlasTests.Sphere(8);
            var g = Atlas(sphere, NearMax);
            AssertPacked(g, sphere, "first");
            Vector2d[] first = g.UV.ToArray();
            AssertPacked(g, sphere, "second");
            Assert.Equal(first, g.UV);
            g.Padding = 0.3;
            AssertInvalidPadding(g, "invalid after valid");
            AssertInvalidPadding(g, "invalid twice");
            g.Padding = NearMax;
            AssertPacked(g, sphere, "valid after invalid");
            Assert.Equal(first, g.UV);
        }
    }
}
