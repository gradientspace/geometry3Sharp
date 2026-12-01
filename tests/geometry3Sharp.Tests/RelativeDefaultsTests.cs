using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786 (N4, option B): the opt-in relative defaults. TerrainSafetyLines.TolerancesRelativeToSafetyDistance takes Tolerance and
    /// ExcessTolerance as SafetyDistance / 500 and / 25; ClothSimulationFilter.LengthsInPointSpacings takes its four lengths as multiples
    /// of the estimated point spacing. With them the results scale with the input (no option scaled by the caller); off, the
    /// absolute fields apply as before.
    /// </summary>
    public class RelativeDefaultsTests
    {
        // ---- TerrainSafetyLines

        // an n x n grid of unit cells with bumps of up to 1.5 amplitude, the source at the centre vertex
        static DMesh3 Bumpy(int n, out int v0, double amplitude = 1)
        {
            var m = new DMesh3();
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i)
                    m.AppendVertex(new Vector3d(i, j, amplitude * (Math.Sin(0.9 * i + 0.3) * Math.Cos(0.8 * j + 1.1) + 0.5 * Math.Sin(2.1 * i + 1.3 * j))));
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) { int p = j * n + i; m.AppendTriangle(p, p + 1, p + n + 1); m.AppendTriangle(p, p + n + 1, p + n); }
            v0 = (n / 2) * n + n / 2;
            return m;
        }

        static TerrainSafetyLines Lines(DMesh3 t, Vector3d source, double d, TerrainSafetyLines.Modes mode, bool relative)
        {
            return new TerrainSafetyLines(t, new[] { new List<Vector3d> { source } }, d) { Mode = mode, TolerancesRelativeToSafetyDistance = relative };
        }

        // at a SafetyDistance of 5 the relative tolerances are the absolute defaults, bit for bit: the same lines
        [Theory]
        [InlineData(TerrainSafetyLines.Modes.Horizontal)]
        [InlineData(TerrainSafetyLines.Modes.Guaranteed)]
        public void SafetyLines_AtFive_RelativeEqualsTheDefaults(TerrainSafetyLines.Modes mode)
        {
            DMesh3 t = Bumpy(21, out int v0);
            TerrainSafetyLines off = Lines(t, t.GetVertex(v0), 5, mode, false), on = Lines(t, t.GetVertex(v0), 5, mode, true);
            Assert.True(off.Compute());
            Assert.True(on.Compute());
            Assert.Equal(0.01, on.UsedTolerance);
            Assert.Equal(0.2, on.UsedExcessTolerance);
            Assert.Equal(off.UsedTolerance, on.UsedTolerance);
            Assert.Equal(off.UsedExcessTolerance, on.UsedExcessTolerance);
            Assert.NotEmpty(on.Lines);
            Assert.Equal(off.Lines.Count, on.Lines.Count);
            for (int k = 0; k < off.Lines.Count; ++k)
                Assert.Equal(off.Lines[k], on.Lines[k]);
            Assert.Equal(off.Certified, on.Certified);
            Assert.Equal(off.MaxExcess, on.MaxExcess);
        }

        // off, the fields are read (a changed field changes the used value); on, they are not
        [Fact]
        public void SafetyLines_Off_ReadsTheFields_On_IgnoresThem()
        {
            DMesh3 t = Bumpy(21, out int v0);
            var off = Lines(t, t.GetVertex(v0), 4, TerrainSafetyLines.Modes.Guaranteed, false);
            off.Tolerance = 0.03; off.ExcessTolerance = 0.5;
            Assert.True(off.Compute());
            Assert.Equal(0.03, off.UsedTolerance);
            Assert.Equal(0.5, off.UsedExcessTolerance);
            off.TolerancesRelativeToSafetyDistance = true;
            Assert.True(off.Compute());
            Assert.Equal(4.0 / 500, off.UsedTolerance);
            Assert.Equal(4.0 / 25, off.UsedExcessTolerance);
            // a refusal before the tolerances leaves 0
            off.SafetyDistance = double.NaN;
            Assert.False(off.Compute());
            Assert.Equal(0, off.UsedTolerance);
            Assert.Equal(0, off.UsedExcessTolerance);
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        // with the opt-in, the caller passes only the scaled SafetyDistance: the lines are the same in every frame (bit for bit at the
        // power-of-two scales), the certificate too. Gentle bumps, where the upper bound is certified (MaxExcess about 0.14 of the
        // ExcessTolerance 0.16), so the bound and its sampling take part
        [Theory]
        [MemberData(nameof(Frames))]
        public void SafetyLines_Relative_IsInvariantUnderSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 t = Bumpy(21, out int v0, 0.25);
            DMesh3 moved = Invariance.Transformed(t, s);
            TerrainSafetyLines a = Lines(t, t.GetVertex(v0), 4, TerrainSafetyLines.Modes.Guaranteed, true);
            TerrainSafetyLines b = Lines(moved, moved.GetVertex(v0), s.ApplyLength(4), TerrainSafetyLines.Modes.Guaranteed, true);
            Assert.True(a.Compute());
            Assert.NotEmpty(a.Lines);
            Assert.True(a.Certified);
            Assert.True(a.MinLineDistance >= 4 && a.MaxExcess <= a.UsedExcessTolerance, "MinLineDistance " + a.MinLineDistance + ", MaxExcess " + a.MaxExcess);
            Assert.True(b.Compute(), b.Error);
            Assert.Equal(s.ApplyLength(4) / 500, b.UsedTolerance);
            Assert.Equal(a.Certified, b.Certified);
            if (s.IsExact) {
                Assert.Equal(s.Scale * a.UsedTolerance, b.UsedTolerance);
                Assert.Equal(a.Lines.Count, b.Lines.Count);
                for (int k = 0; k < a.Lines.Count; ++k)
                    Assert.Equal(a.Lines[k], b.Lines[k].Select(s.Inverse).ToList());
                Assert.Equal(s.Scale * a.MaxExcess, b.MaxExcess);
                Assert.Equal(s.Scale * a.MinLineDistance, b.MinLineDistance);
            } else {
                Assert.InRange(b.MinLineDistance / s.Scale, a.MinLineDistance - 1e-6, a.MinLineDistance + 1e-6);
                Assert.InRange(b.MaxExcess / s.Scale, a.MaxExcess - 1e-3, a.MaxExcess + 1e-3);
            }
        }

        // the absolute defaults do not scale (at 2^-10 the line is drawn 0.01 outside a SafetyDistance of 4 / 1024, more than twice
        // the distance), the relative ones do
        [Fact]
        public void SafetyLines_Relative_ScalesWithTheInput_TheDefaultsDoNot()
        {
            Similarity s = Similarity.Pow2Small;
            DMesh3 t = Bumpy(21, out int v0), small = Invariance.Transformed(t, s);
            TerrainSafetyLines unit = Lines(t, t.GetVertex(v0), 4, TerrainSafetyLines.Modes.Guaranteed, true);
            TerrainSafetyLines rel = Lines(small, small.GetVertex(v0), s.ApplyLength(4), TerrainSafetyLines.Modes.Guaranteed, true);
            TerrainSafetyLines abs = Lines(small, small.GetVertex(v0), s.ApplyLength(4), TerrainSafetyLines.Modes.Guaranteed, false);
            Assert.True(unit.Compute());
            Assert.True(rel.Compute());
            Assert.True(abs.Compute());
            Assert.Equal(s.Scale * unit.MinLineDistance, rel.MinLineDistance);
            Assert.True(abs.MinLineDistance > 2 * s.ApplyLength(4), abs.MinLineDistance + " against " + s.ApplyLength(4));

            // at 2^24 the lines are about 4e8 long: the absolute ExcessTolerance would sample them every 0.025 (more than
            // MaxCertifySteps samples, TooLarge); the relative one samples every SafetyDistance / 200, as at unit scale
            Similarity big = new Similarity("scale 2^24", 16777216, Matrix3d.Identity, Vector3d.Zero);
            DMesh3 large = Invariance.Transformed(t, big);
            TerrainSafetyLines relBig = Lines(large, large.GetVertex(v0), big.ApplyLength(4), TerrainSafetyLines.Modes.Guaranteed, true);
            Assert.True(relBig.Compute(), relBig.Error);
            Assert.Equal(big.Scale * unit.MinLineDistance, relBig.MinLineDistance);
            Assert.Equal(big.Scale * unit.MaxExcess, relBig.MaxExcess);
        }

        // ---- ClothSimulationFilter

        // a plane with a slope of 0.05 on a jittered grid of the given spacing, with a 4 high box (6 x 6 cells) on it
        static List<Vector3d> Cloud(double spacing = 1, int n = 30)
        {
            var rnd = new Random(7);
            var pts = new List<Vector3d>();
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    double x = spacing * (i + 0.2 * (rnd.NextDouble() - 0.5)), y = spacing * (j + 0.2 * (rnd.NextDouble() - 0.5));
                    bool box = i >= 12 && i < 18 && j >= 12 && j < 18;
                    pts.Add(new Vector3d(x, y, 0.05 * x + (box ? 4 * spacing : 0)));
                }
            return pts;
        }

        static int BoxPoints(ClothSimulationFilter f, int n = 30)
        {
            int nonGround = 0;
            for (int j = 12; j < 18; ++j) for (int i = 12; i < 18; ++i) if (!f.IsGround[j * n + i]) nonGround++;
            return nonGround;
        }

        // about one point per square metre: the spacing is about 1, and the classification is that of the absolute defaults
        [Fact]
        public void Cloth_AtOneMetreSpacing_RelativeEqualsTheDefaults()
        {
            var off = new ClothSimulationFilter(Cloud());
            var on = new ClothSimulationFilter(Cloud()) { LengthsInPointSpacings = true };
            Assert.True(off.Compute());
            Assert.True(on.Compute());
            Assert.Equal(0, off.PointSpacing);
            Assert.InRange(on.PointSpacing, 0.95, 1.1);
            Assert.Equal(off.IsGround, on.IsGround);
            Assert.Equal(36, BoxPoints(on));
            Assert.Equal(30 * 30 - 36, on.IsGround.Count(g => g));
        }

        public static IEnumerable<object[]> Frames2D() => Similarity.Names2D();

        // the cloth works along z (a height field): the similarities of the plane (All2D: scales, UTM, rotations about z), not the
        // tilting rotations of All(). With the opt-in the caller sets no length: the same classification in every frame, bit for bit
        // (with the same iterations and the spacing scaled exactly) at the power-of-two scales
        [Theory]
        [MemberData(nameof(Frames2D))]
        public void Cloth_Relative_IsInvariantUnderSimilaritiesOfThePlane(string name)
        {
            Similarity s = Similarity.ByName(name);
            var a = new ClothSimulationFilter(Cloud()) { LengthsInPointSpacings = true };
            var b = new ClothSimulationFilter(Cloud().Select(s.Apply).ToList()) { LengthsInPointSpacings = true };
            Assert.True(a.Compute());
            Assert.True(b.Compute(), b.Error);
            if (s.IsExact) {
                Assert.Equal(s.Scale * a.PointSpacing, b.PointSpacing);
                Assert.Equal(a.Iterations, b.Iterations);
                Assert.Equal(a.IsGround, b.IsGround);
            } else {
                Assert.InRange(b.PointSpacing / s.Scale, a.PointSpacing * (1 - 1e-6), a.PointSpacing * (1 + 1e-6));
                int different = 0;
                for (int k = 0; k < a.IsGround.Length; ++k) if (a.IsGround[k] != b.IsGround[k]) different++;
                Assert.True(different <= 0.02 * a.IsGround.Length, different + " points classified differently");
                Assert.Equal(36, BoxPoints(b));
            }
        }

        // a cloud in units of about a millimetre (2^10 per metre, so the comparison is bit for bit): the absolute defaults (a 1 unit
        // cloth, about 9e8 particles) are refused by MaxCells; with the opt-in it is the classification at 1 m
        [Fact]
        public void Cloth_Relative_ScalesWithTheCloud_TheDefaultsDoNot()
        {
            var metres = new ClothSimulationFilter(Cloud()) { LengthsInPointSpacings = true };
            var rel = new ClothSimulationFilter(Cloud(1024)) { LengthsInPointSpacings = true };
            Assert.True(metres.Compute());
            Assert.True(rel.Compute());
            Assert.Equal(metres.IsGround, rel.IsGround);
            Assert.Equal(1024 * metres.PointSpacing, rel.PointSpacing);
            var abs = new ClothSimulationFilter(Cloud(1024));
            Assert.False(abs.Compute());
            Assert.Contains("MaxCells", abs.Error);
        }

        // a crest at x = 15 with a face falling 3 per unit (71 degrees) down to a lower plain: the stiff cloth bridges the face, and the
        // post-processing settles it down the face (falls of less than SlopeStepDown per cell are terrain)
        static List<Vector3d> Crest(double spacing)
        {
            var rnd = new Random(3);
            var pts = new List<Vector3d>();
            for (int j = 0; j < 30; ++j)
                for (int i = 0; i < 40; ++i) {
                    double x = i + 0.2 * (rnd.NextDouble() - 0.5), y = j + 0.2 * (rnd.NextDouble() - 0.5);
                    double z = x < 15 ? 0.05 * x : 0.75 - 3 * Math.Min(x - 15, 6);
                    pts.Add(new Vector3d(spacing * x, spacing * y, spacing * z));
                }
            return pts;
        }

        // the face is followed in every unit: SlopeStepDown is a multiple of the spacing too
        [Fact]
        public void Cloth_Relative_SteepFace_SameInMetresAndMillimetres()
        {
            var metres = new ClothSimulationFilter(Crest(1)) { LengthsInPointSpacings = true };
            var mm = new ClothSimulationFilter(Crest(1024)) { LengthsInPointSpacings = true };
            Assert.True(metres.Compute());
            Assert.True(mm.Compute());
            // the face (15 < x < 21) is ground
            int faceGround = 0, face = 0;
            for (int k = 0; k < metres.Points.Count; ++k) {
                double x = metres.Points[k].x;
                if (x > 15.5 && x < 20.5) { face++; if (metres.IsGround[k]) faceGround++; }
            }
            Assert.True(faceGround > 0.9 * face, faceGround + " of " + face + " face points are ground");
            Assert.Equal(metres.IsGround, mm.IsGround);
        }

        // valid options whose products with the spacing overflow are refused like the invalid options (an infinite cloth made an
        // infinite origin, an infinite threshold made every point ground)
        [Fact]
        public void Cloth_Relative_OverflowingLengths_AreRefused()
        {
            var f = new ClothSimulationFilter(Cloud(1e10)) { LengthsInPointSpacings = true, ClothResolution = 1e300 };
            Assert.False(f.Compute());
            Assert.Contains("ClothResolution * PointSpacing", f.Error);
            Assert.Null(f.IsGround);
            f = new ClothSimulationFilter(Cloud(1e10)) { LengthsInPointSpacings = true, ClassThreshold = 1e300 };
            Assert.False(f.Compute());
            Assert.Contains("ClassThreshold * PointSpacing", f.Error);
            f.ClassThreshold = 0.5;
            Assert.True(f.Compute());
            Assert.Equal(36, BoxPoints(f));
        }

        // positive options whose products with a tiny spacing underflow are refused (a SlopeStep of 0 switched the slope pass off, a
        // ClassThreshold of 0 changed the classification, silently)
        [Theory]
        [InlineData("ClothResolution")]
        [InlineData("ClassThreshold")]
        [InlineData("SlopeStep")]
        [InlineData("SlopeStepDown")]
        public void Cloth_Relative_UnderflowingLengths_AreRefused(string option)
        {
            var f = new ClothSimulationFilter(Cloud(1e-300)) { LengthsInPointSpacings = true };
            switch (option) {
                case "ClothResolution": f.ClothResolution = 1e-10; break;
                case "ClassThreshold": f.ClassThreshold = 1e-10; break;
                case "SlopeStep": f.SlopeStep = 1e-10; break;
                case "SlopeStepDown": f.SlopeStepDown = 1e-10; break;
            }
            Assert.False(f.Compute());
            Assert.Contains(option + " * PointSpacing underflows", f.Error);
            Assert.Null(f.IsGround);
            // the defaults at this spacing are fine, and a SlopeStep of 0 (off) is not an underflow
            f = new ClothSimulationFilter(Cloud(1e-300)) { LengthsInPointSpacings = true };
            Assert.True(f.Compute(), f.Error);
            Assert.Equal(36, BoxPoints(f));
            f.SlopeStep = 0;
            Assert.True(f.Compute(), f.Error);
        }

        // the cloth's spacing is PointCloudNormals' estimate (one shared implementation): on a cloud where every point has a normal
        // axis (Spacing then uses every distinct point), the same bits
        [Fact]
        public void Cloth_PointSpacing_IsThatOfPointCloudNormals()
        {
            var f = new ClothSimulationFilter(Cloud()) { LengthsInPointSpacings = true };
            var pn = new PointCloudNormals(Cloud()) { Orient = false };     // (the spacing does not depend on the orientation)
            Assert.True(f.Compute());
            Assert.True(pn.Compute(), pn.Error);
            Assert.Equal(pn.AxisCount, Cloud().Count);
            Assert.Equal(pn.Spacing, f.PointSpacing);
        }

        [Fact]
        public void Cloth_Relative_ComputeTwice_SameResult_AndTooFewPointsIsRefused()
        {
            var f = new ClothSimulationFilter(Cloud()) { LengthsInPointSpacings = true };
            Assert.True(f.Compute());
            bool[] first = (bool[])f.IsGround.Clone();
            double spacing = f.PointSpacing;
            Assert.True(f.Compute());
            Assert.Equal(first, f.IsGround);
            Assert.Equal(spacing, f.PointSpacing);

            // 6 different points (duplicates do not count): no 6th neighbour
            var few = new List<Vector3d>();
            for (int k = 0; k < 6; ++k) { few.Add(new Vector3d(k, k % 2, 0)); few.Add(new Vector3d(k, k % 2, 0)); }
            f.Points = few;      // (the same instance: nothing of the run before survives)
            Assert.False(f.Compute());
            Assert.Contains("point spacing", f.Error);
            Assert.Equal(0, f.PointSpacing);
            Assert.Null(f.IsGround);
            few.Add(new Vector3d(7, 0, 0));
            Assert.True(new ClothSimulationFilter(few) { LengthsInPointSpacings = true }.Compute());
        }
    }
}
