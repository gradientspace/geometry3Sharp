using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2037: Guaranteed safety lines lie on the safe side, MinLineDistance >= SafetyDistance, also when not certified. The line is the level
    /// SafetyDistance + Tolerance of the 3D distance, its chords at most Tolerance inside it, which needs every edge of a triangle the line
    /// crosses to be split to the chord length, or to be far enough out. The refinement measured the reach horizontally: an edge steep enough to
    /// be long in 3D and short in xy was not split, and a chord across its triangle went below SafetyDistance (with every edge within the
    /// default MaxTerrainSlope of 100). The reproducers are such triangles (found by a search), with a point source at the origin.
    /// </summary>
    public class TerrainSafetyGuaranteedCliffTests
    {
        // the cliff triangles of the issue: (Tolerance, V, A, B) for SafetyDistance 8; before the fix MinLineDistance 7.98703 and 7.72896
        static readonly double[][] Cliffs = {
            new[] { 0.01, 7.667465214418439, -0.0351470615530645, -0.2840748667810096, 8.016662356945881, 0.1479209971729376, 0.40281282887718967, 8.030475449275233, 0.1476318299688785, -0.9638489477541349 },
            new[] { 1.0, 3.9343345759774304, -1.6722881235982834, -3.103990082719983, 7.898897324393705, -4.5562074973010205, -9.631575418356322, 7.873794115345232, -4.425844545737041, 3.4946074888767398 },
        };

        // the triangle with its normal up (a height field)
        internal static DMesh3 Triangle(Vector3d v, Vector3d a, Vector3d b)
        {
            var m = new DMesh3();
            int iv = m.AppendVertex(v), ia = m.AppendVertex(a), ib = m.AppendVertex(b);
            double up = (a.x - v.x) * (b.y - v.y) - (a.y - v.y) * (b.x - v.x);
            if (up > 0) m.AppendTriangle(iv, ia, ib); else m.AppendTriangle(iv, ib, ia);
            return m;
        }

        internal static DMesh3 Cliff(int k, out double tol)
        {
            double[] c = Cliffs[k];
            tol = c[0];
            return Triangle(new Vector3d(c[1], c[2], c[3]), new Vector3d(c[4], c[5], c[6]), new Vector3d(c[7], c[8], c[9]));
        }

        internal static TerrainSafetyLines Guaranteed(DMesh3 terrain, Vector3d source, double d, double tol)
        {
            return new TerrainSafetyLines(terrain, new[] { new List<Vector3d> { source } }, d) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, Tolerance = tol, ExcessTolerance = double.PositiveInfinity };
        }

        public static IEnumerable<object[]> Cases()
        {
            foreach (Similarity s in Similarity.All2D())
                for (int k = 0; k < Cliffs.Length; ++k)
                    yield return new object[] { s.Name, k };
        }

        // in every frame of the plane (the rotations about z keep a height field), with the lengths scaled: a successful run is on the safe
        // side, and the sampled line is not inside SafetyDistance either
        [Theory]
        [MemberData(nameof(Cases))]
        public void CliffTriangle_LineStaysOnTheSafeSide(string name, int k)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 terrain = Invariance.Transformed(Cliff(k, out double tol), s);
            Vector3d source = s.Apply(Vector3d.Zero);
            double d = s.ApplyLength(8);
            var safety = Guaranteed(terrain, source, d, s.ApplyLength(tol));
            Assert.True(safety.Compute(), $"{name}: {safety.Status} {safety.Error}");
            Assert.NotEmpty(safety.Lines);
            Assert.True(safety.MinLineDistance >= d, $"{name}: MinLineDistance {safety.MinLineDistance / d} D");
            double eps = 64 * s.Resolution(16) * s.Scale;
            foreach (var line in safety.Lines)
                for (int i = 0; i + 1 < line.Count; ++i)
                    for (int j = 0; j <= 64; ++j)
                        Assert.True(Vector3d.Lerp(line[i], line[i + 1], j / 64.0).Distance(source) >= d - eps, name);
        }

        // the 2^k frames give the same lines, scaled, bit for bit
        [Fact]
        public void CliffTriangle_PowerOfTwoScales_BitForBit()
        {
            for (int k = 0; k < Cliffs.Length; ++k) {
                Func<double, List<List<Vector3d>>> run = (f) => {
                    DMesh3 t = Invariance.Transformed(Cliff(k, out double tol), new Similarity("2^k", f, Matrix3d.Identity, Vector3d.Zero));
                    var safety = Guaranteed(t, Vector3d.Zero, 8 * f, tol * f);
                    Assert.True(safety.Compute(), safety.Error);
                    return safety.Lines.Select(l => l.ToList()).ToList();
                };
                var one = run(1);
                foreach (double f in new[] { 1.0 / 1024, 1024.0 }) {
                    var other = run(f);
                    Assert.Equal(one.Count, other.Count);
                    for (int i = 0; i < one.Count; ++i)
                        Assert.Equal(one[i].Select(p => f * p), other[i]);
                }
            }
        }

        // random steep triangles near the level (every edge within MaxTerrainSlope, a height field): every successful run is on the safe side
        // (a property test: the search that found the cliffs needed a local optimization, so these mostly pass before the fix too)
        // with a point source, and with a polyline of two segments (a union of convex sources: the proof of the chord bound is for one)
        [Theory]
        [InlineData(0.01, false)]
        [InlineData(1.0, false)]
        [InlineData(0.01, true)]
        [InlineData(1.0, true)]
        public void RandomSteepTriangles_SuccessIsOnTheSafeSide(double tol, bool polyline)
        {
            var rnd = new Random(31);
            double d = 8, level = d + tol, l = 2 * Math.Sqrt(tol * (2 * level - tol));
            Func<Vector3d> point = () => {
                double r = level + (2 * rnd.NextDouble() - 1) * l, t = (2 * rnd.NextDouble() - 1) * l / level, z = (2 * rnd.NextDouble() - 1) * 1.5 * l;
                double rr = Math.Sqrt(Math.Max(r * r - z * z, 0));
                return new Vector3d(rr * Math.Cos(t), rr * Math.Sin(t), z);
            };
            int runs = 0, successes = 0;
            for (int n = 0; n < 400; ++n) {
                Vector3d v = point(), a = point(), b = point();
                double area = (a.x - v.x) * (b.y - v.y) - (a.y - v.y) * (b.x - v.x);
                if (Math.Abs(area) < 1e-6) continue;
                var safety = polyline
                    ? new TerrainSafetyLines(Triangle(v, a, b), new[] { new List<Vector3d> { new Vector3d(-3, 4, 0), Vector3d.Zero, new Vector3d(-3, -4, 0) } }, d) {
                        Mode = TerrainSafetyLines.Modes.Guaranteed, Tolerance = tol, ExcessTolerance = double.PositiveInfinity }
                    : Guaranteed(Triangle(v, a, b), Vector3d.Zero, d, tol);
                runs++;
                if (safety.Compute() == false) continue;     // (eg OutlierVertex: an edge steeper than MaxTerrainSlope)
                successes++;
                Assert.True(safety.Lines.Count == 0 || safety.MinLineDistance >= d, $"{v} {a} {b}: MinLineDistance {safety.MinLineDistance}");
            }
            Assert.True(successes > 50, $"{successes} of {runs}");
        }
    }
}
