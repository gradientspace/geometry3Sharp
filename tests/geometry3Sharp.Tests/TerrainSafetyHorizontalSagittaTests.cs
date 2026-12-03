using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2028: Horizontal safety lines are at most Tolerance inside SafetyDistance D. The edges near the sources were refined to the
    /// first-order chord length sqrt(8 D tol) (capped at D), whose exact sagitta is tol + tol^2 / (2 D), and 0.134 D for a Tolerance above
    /// D / 8. The reproducer is a terrain of one triangle that the circle crosses next to the two ends of an edge of the full length, so the
    /// chord of the line is (nearly) that edge.
    /// </summary>
    public class TerrainSafetyHorizontalSagittaTests
    {
        // a triangle P Q R: P and Q just outside the circle of radius d around the origin, `chord` apart (an edge of the full length
        // when chord is the refinement limit), R inside, nearer than chord to both; the line crosses it from next to P to next to Q
        static DMesh3 FullChordTriangle(double d, double chord)
        {
            double rp = d * (1 + 1e-6), th = Math.Asin(chord / (2 * rp));
            var m = new DMesh3();
            int p = m.AppendVertex(new Vector3d(rp * Math.Cos(th), rp * Math.Sin(th), 0));
            int q = m.AppendVertex(new Vector3d(rp * Math.Cos(th), -rp * Math.Sin(th), 0));
            // (half a chord inside the edge PQ: its edges to P and Q are 0.71 chords, not split where PQ is not)
            int r = m.AppendVertex(new Vector3d(rp * Math.Cos(th) - 0.5 * chord, 0, 0));
            m.AppendTriangle(r, q, p);
            return m;
        }

        // the deepest point of the lines inside the circle of radius d around the source (sampled densely along each chord)
        static double DeepestInside(TerrainSafetyLines safety, Vector2d source, double d, out int segments)
        {
            double worst = double.NegativeInfinity; segments = 0;
            foreach (var line in safety.Lines)
                for (int i = 0; i + 1 < line.Count; ++i) {
                    segments++;
                    for (int k = 0; k <= 256; ++k)
                        worst = Math.Max(worst, d - Vector2d.Lerp(line[i].xy, line[i + 1].xy, k / 256.0).Distance(source));
                }
            return worst;
        }

        // the cases of the issue: a Tolerance above D / 8, where the cap D applied (0.128 D: a chord of 0.99 D went 1.024 Tolerances inside;
        // 0.13 D: 0.999 D, 1.028), and a small one at the first-order length (a chord of 0.05 D went 1.00016 Tolerances inside). In every
        // frame of the plane (Similarity.All2D: the rotations about z keep the terrain a height field), with the lengths scaled
        public static IEnumerable<object[]> Cases()
        {
            foreach (Similarity s in Similarity.All2D()) {
                yield return new object[] { s.Name, 0.128, 0.99 };
                yield return new object[] { s.Name, 0.13, 0.999 };
                yield return new object[] { s.Name, 0.05 * 0.05 / 8, 0.05 };
            }
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void FullLengthChord_IsNeverMoreThanToleranceInside(string name, double tolOverD, double chordOverD)
        {
            Similarity s = Similarity.ByName(name);
            double d = s.ApplyLength(8), tol = tolOverD * d;
            Vector3d source = s.Apply(Vector3d.Zero);
            DMesh3 terrain = Invariance.Transformed(FullChordTriangle(8, chordOverD * 8), s);
            var safety = new TerrainSafetyLines(terrain, new[] { new List<Vector3d> { source } }, d) { Tolerance = tol };
            Assert.True(safety.Compute(), safety.Error);
            Assert.True(safety.DistanceGuaranteed);
            double deepest = DeepestInside(safety, source.xy, d, out int segments);
            Assert.True(segments > 0, name);
            // (the rounding of the distances at the frame's coordinates: 64 rounding units)
            double eps = 64 * s.Resolution(8) * s.Scale;
            Assert.True(deepest <= tol + eps, $"{name}: {deepest / tol} Tolerances inside");
        }

        // a chord of the full length of the fix (2 sqrt(tol (2 D - tol)), here 0.999999 of it so that the edge is not split): one chord,
        // at most Tolerance inside and using it (the cases above split the edge PQ on the fixed code)
        [Theory]
        [InlineData(0.128)]
        [InlineData(0.01 / 8)]
        public void ExactFullLengthChord_OneChord_AtMostToleranceInside(double tolOverD)
        {
            double d = 8, tol = tolOverD * d, l = 2 * Math.Sqrt(tol * (2 * d - tol));
            var safety = new TerrainSafetyLines(FullChordTriangle(d, 0.999999 * l), new[] { new List<Vector3d> { Vector3d.Zero } }, d) { Tolerance = tol };
            Assert.True(safety.Compute(), safety.Error);
            double deepest = DeepestInside(safety, Vector2d.Zero, d, out int segments);
            Assert.Equal(1, segments);
            Assert.True(deepest <= tol, $"{deepest / tol} Tolerances inside");
            Assert.True(deepest > 0.99 * tol, $"{deepest / tol} Tolerances inside: the chord does not use the Tolerance");
        }

        // Guaranteed mode draws the line at the level D + Tolerance, its chords at most Tolerance inside the level, so on the safe side
        // (MinLineDistance >= SafetyDistance, also when not certified). The same first-order length let a chord of the full length dip
        // below D: Tolerance 0.145 D (above level / 8, the cap applied) and a chord of 0.99 level went 0.005 D inside D
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void Guaranteed_FullLengthChord_StaysOnTheSafeSide(string name)
        {
            Similarity s = Similarity.ByName(name);
            double d = s.ApplyLength(8), tol = 0.145 * d, level = d + tol;
            Vector3d source = s.Apply(Vector3d.Zero);
            DMesh3 terrain = Invariance.Transformed(FullChordTriangle(8 + 0.145 * 8, 0.99 * (8 + 0.145 * 8)), s);
            var safety = new TerrainSafetyLines(terrain, new[] { new List<Vector3d> { source } }, d) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, Tolerance = tol, ExcessTolerance = double.PositiveInfinity };
            Assert.True(safety.Compute(), safety.Error);
            double deepest = DeepestInside(safety, source.xy, d, out int segments);
            Assert.True(segments > 0, name);
            double eps = 64 * s.Resolution(10) * s.Scale;
            Assert.True(safety.MinLineDistance >= d - eps, $"{name}: MinLineDistance {safety.MinLineDistance / d} D");
            Assert.True(deepest <= eps, $"{name}: {deepest / d} D inside SafetyDistance");
        }

        // the 2^k frames give the same lines, scaled, bit for bit
        [Fact]
        public void FullLengthChord_PowerOfTwoScales_BitForBit()
        {
            Func<double, List<List<Vector3d>>> run = (k) => {
                var safety = new TerrainSafetyLines(Invariance.Transformed(FullChordTriangle(8, 0.99 * 8), new Similarity("2^k", k, Matrix3d.Identity, Vector3d.Zero)),
                    new[] { new List<Vector3d> { Vector3d.Zero } }, 8 * k) { Tolerance = 0.128 * 8 * k };
                Assert.True(safety.Compute(), safety.Error);
                return safety.Lines.Select(l => l.ToList()).ToList();
            };
            var one = run(1);
            foreach (double k in new[] { 1.0 / 1024, 1024.0 }) {
                var other = run(k);
                Assert.Equal(one.Count, other.Count);
                for (int i = 0; i < one.Count; ++i)
                    Assert.Equal(one[i].Select(p => k * p), other[i]);
            }
        }

        // the default case (Tolerance 0.01 at 8 m): a chord of the full exact length is at most the Tolerance inside, and uses it
        // (the edge functions of the fix: TerrainSafetyMaxChordLengthTests, apart, so that this file compiles against the code before #2028)
        [Fact]
        public void DefaultTolerance_FullLengthChord_AtMostToleranceInside()
        {
            double d = 8, tol = 0.01, l = 2 * Math.Sqrt(tol * (2 * d - tol));      // (the chord whose sagitta is the Tolerance)
            Assert.True(l > 0.99 * Math.Sqrt(8 * d * tol) && l < Math.Sqrt(8 * d * tol));
            var safety = new TerrainSafetyLines(FullChordTriangle(d, 0.999999 * l), new[] { new List<Vector3d> { Vector3d.Zero } }, d);
            Assert.Equal(tol, safety.Tolerance);
            Assert.True(safety.Compute(), safety.Error);
            double deepest = DeepestInside(safety, Vector2d.Zero, d, out int segments);
            Assert.Equal(1, segments);      // (the edge is not split: one chord of nearly the full length)
            Assert.True(deepest <= tol, $"{deepest / tol} Tolerances inside");
            Assert.True(deepest > 0.99 * tol, $"{deepest / tol} Tolerances inside: the chord does not use the Tolerance");
        }
    }
}
