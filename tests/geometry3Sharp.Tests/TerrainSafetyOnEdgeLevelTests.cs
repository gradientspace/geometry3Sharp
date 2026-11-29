using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// TerrainSafetyLines (Horizontal, Guaranteed) where the level runs along terrain edges (#1793): sources on grid lines and a
    /// distance of whole cells put terrain vertices exactly at the distance. MeshIsoCurves then added a chord across a triangle
    /// whose three values are 0 and segments on edges that the level only touches, so the line came out in pieces with a chord
    /// that is not at the distance. Flat 20 x 20 m terrain on a 1 m grid, an L source along grid lines: at D = 2 the inner line
    /// runs along the grid lines x = 8 and y = 12.
    /// </summary>
    public class TerrainSafetyOnEdgeLevelTests
    {
        static DMesh3 Flat()
        {
            var grid = new HeightGrid(new double[21 * 21], 21, 21, 0, 0, 1.0);
            return grid.BuildMesh();
        }

        static List<Vector3d> L() => new List<Vector3d> { new Vector3d(5, 10, 0), new Vector3d(10, 10, 0), new Vector3d(10, 15, 0) };

        static double HorizontalDistance(Vector2d q, List<Vector3d> src)
        {
            double best = double.MaxValue;
            for (int i = 0; i + 1 < src.Count; ++i)
                best = Math.Min(best, Math.Sqrt(new Segment2d(src[i].xy, src[i + 1].xy).DistanceSquared(q)));
            return best;
        }

        static double Length(List<Vector3d> line)
        {
            double s = 0;
            for (int i = 0; i + 1 < line.Count; ++i) s += line[i].xy.Distance(line[i + 1].xy);
            return s;
        }

        static TerrainSafetyLines Run(DMesh3 terrain, List<Vector3d> src, double d, TerrainSafetyLines.Modes mode, double tolerance = 0.01)
        {
            var sl = new TerrainSafetyLines(terrain, new[] { src }, d) { Mode = mode, Tolerance = tolerance };
            Assert.True(sl.Compute(), sl.Status.ToString());
            return sl;
        }

        // one line, every point and every segment's midpoint at the distance (within the chord tolerance inside it)
        static void AssertOneLineAtDistance(TerrainSafetyLines sl, List<Vector3d> src, double level, double tolerance)
        {
            Assert.Single(sl.Lines);
            var line = sl.Lines[0];
            foreach (var p in line)
                Assert.InRange(HorizontalDistance(p.xy, src), level - 1e-9, level + 1e-9);
            for (int i = 0; i + 1 < line.Count; ++i) {
                double dm = HorizontalDistance(0.5 * (line[i].xy + line[i + 1].xy), src);
                Assert.True(dm <= level + 1e-9 && dm >= level - tolerance - 1e-9, $"segment {i}: midpoint at {dm}, level {level}");
            }
        }

        [Fact]
        public void Horizontal_LevelAlongGridLines_GivesOneLineWithoutChords()
        {
            DMesh3 terrain = Flat();
            var sl = Run(terrain, L(), 2.0, TerrainSafetyLines.Modes.Horizontal);
            AssertOneLineAtDistance(sl, L(), 2.0, sl.Tolerance);
            // the same line as just off the grid lines, up to the change of the distance (the inner corner moves by 1e-4)
            double below = Length(Run(terrain, L(), 2.0 - 1e-4, TerrainSafetyLines.Modes.Horizontal).Lines.Single());
            double above = Length(Run(terrain, L(), 2.0 + 1e-4, TerrainSafetyLines.Modes.Horizontal).Lines.Single());
            double at = Length(sl.Lines[0]);
            Assert.InRange(at, Math.Min(below, above) - 0.2, Math.Max(below, above) + 0.2);
        }

        [Fact]
        public void Horizontal_RingAtWholeCells_GivesOneLineEachSide()
        {
            var ring = new List<Vector3d> { new Vector3d(6, 6, 0), new Vector3d(14, 6, 0), new Vector3d(14, 14, 0), new Vector3d(6, 14, 0), new Vector3d(6, 6, 0) };
            foreach (double d in new[] { 2.0, 3.0 }) {
                var sl = Run(Flat(), ring, d, TerrainSafetyLines.Modes.Horizontal);
                Assert.Equal(2, sl.Lines.Count);
                foreach (var line in sl.Lines) {
                    Assert.Equal(line[0], line[line.Count - 1]);      // closed
                    for (int i = 0; i + 1 < line.Count; ++i) {
                        double dm = HorizontalDistance(0.5 * (line[i].xy + line[i + 1].xy), ring);
                        Assert.True(dm <= d + 1e-9 && dm >= d - sl.Tolerance - 1e-9, $"D {d} segment {i}: midpoint at {dm}");
                    }
                }
            }
        }

        // the source 2 m outside the terrain: the region within the distance only reaches the terrain's boundary edge y = 0, which
        // has no triangle on the near side; that edge is not a border of the region on the terrain, so there is no line
        [Fact]
        public void Horizontal_LevelOnTerrainBoundary_GivesNoLine()
        {
            var src = new List<Vector3d> { new Vector3d(5, -2, 0), new Vector3d(15, -2, 0) };
            var sl = Run(Flat(), src, 2.0, TerrainSafetyLines.Modes.Horizontal);
            Assert.Empty(sl.Lines);
            // just beyond it the region enters the terrain and the line is there
            Assert.NotEmpty(Run(Flat(), src, 2.0 + 1e-4, TerrainSafetyLines.Modes.Horizontal).Lines);
        }

        [Fact]
        public void Guaranteed_LevelAlongGridLines_GivesOneLineWithoutChords()
        {
            // the line is drawn at SafetyDistance + Tolerance = 2, on the grid lines
            var sl = Run(Flat(), L(), 1.5, TerrainSafetyLines.Modes.Guaranteed, tolerance: 0.5);
            AssertOneLineAtDistance(sl, L(), 2.0, 0.5);
            Assert.True(sl.MinLineDistance >= 1.5);
        }

        [Fact]
        public void Horizontal_ComputeTwice_SameLines()
        {
            var sl = new TerrainSafetyLines(Flat(), new[] { L() }, 2.0);
            Assert.True(sl.Compute());
            var first = sl.Lines.Select(l => l.ToList()).ToList();
            Assert.True(sl.Compute());
            Assert.Equal(first.Count, sl.Lines.Count);
            for (int i = 0; i < first.Count; ++i)
                Assert.Equal(first[i], sl.Lines[i]);
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names2D();

        [Theory]
        [MemberData(nameof(Frames))]
        public void Horizontal_LevelAlongGridLines_IsInvariant(string name)
        {
            Similarity s = Similarity.ByName(name);
            var reference = Run(Flat(), L(), 2.0, TerrainSafetyLines.Modes.Horizontal);
            DMesh3 terrain = Invariance.Transformed(Flat(), s);
            var src = L().Select(s.Apply).ToList();
            var sl = Run(terrain, src, s.ApplyLength(2.0), TerrainSafetyLines.Modes.Horizontal, tolerance: s.ApplyLength(0.01));
            Assert.Single(sl.Lines);
            var back = sl.Lines[0].Select(s.Inverse).ToList();
            if (s.IsExact) {
                Assert.Equal(reference.Lines[0], back);              // 2^k: the same bits
            } else {
                Assert.InRange(Length(back), Length(reference.Lines[0]) - 0.2, Length(reference.Lines[0]) + 0.2);   // the chords of the arcs fall elsewhere (D +- 1e-4 moves it by 0.15)
                double tol = 1e-9 + 64 * s.Resolution(20);     // the rounding of the frame (1e-6 at UTM in millimetres)
                foreach (var p in back)
                    Assert.InRange(HorizontalDistance(p.xy, L()), 2.0 - tol, 2.0 + tol);
            }
        }
    }
}
