using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>#1854: gravity step and the stop of ClothSimulationFilter are relative to ClothResolution: the classification does not depend on the scale.</summary>
    public class ClothSimulationScaleTests
    {
        // 40 x 40 jittered terrain points plus 48 points 3-4 units above it (trees)
        static List<Vector3d> Cloud()
        {
            var rnd = new Random(5);
            var pts = new List<Vector3d>();
            for (int j = 0; j < 40; ++j)
                for (int i = 0; i < 40; ++i) {
                    double x = 0.5 * i + 0.1 * (rnd.NextDouble() - 0.5), y = 0.5 * j + 0.1 * (rnd.NextDouble() - 0.5);
                    pts.Add(new Vector3d(x, y, 0.05 * x + 0.3 * Math.Sin(0.3 * y)));
                }
            for (int k = 0; k < 48; ++k) {
                double x = 2 + 0.35 * k % 17, y = 3 + 0.4 * (k % 11);
                pts.Add(new Vector3d(x, y, 0.05 * x + 0.3 * Math.Sin(0.3 * y) + 3 + rnd.NextDouble()));
            }
            return pts;
        }

        static ClothSimulationFilter Run(Similarity s)
        {
            var pts = Cloud().Select(p => s.Apply(p)).ToList();
            var f = new ClothSimulationFilter(pts) { ClothResolution = s.Scale, ClassThreshold = 0.5 * s.Scale, SlopeStep = 1.5 * s.Scale, SlopeStepDown = 20 * s.Scale };
            Assert.True(f.Compute());
            return f;
        }

        public static IEnumerable<object[]> Frames() => Similarity.All2D().Select(s => new object[] { s.Name }).Concat(new[] { new object[] { "scale 1e6" } });

        [Theory]
        [MemberData(nameof(Frames))]
        public void Classification_InEveryFrame_SameAsAtUnitScale(string similarity)
        {
            Similarity s = similarity == "scale 1e6" ? new Similarity("scale 1e6", 1e6, Matrix3d.Identity, Vector3d.Zero) : Similarity.ByName(similarity);
            ClothSimulationFilter reference = Run(Similarity.Identity), f = Run(s);
            Assert.True(reference.IsGround.Count(g => g) > 1500);
            int different = 0;
            for (int k = 0; k < reference.IsGround.Length; ++k) if (reference.IsGround[k] != f.IsGround[k]) different++;
            if (s.IsExact) {
                Assert.Equal(0, different);
                Assert.Equal(reference.Iterations, f.Iterations);
            } else {
                Assert.True(different <= 0.02 * reference.IsGround.Length, $"{different} points classified differently");
                Assert.True(f.Iterations < 100, $"{f.Iterations} iterations");
            }
        }

        [Fact]
        public void Compute_Twice_SameResult()
        {
            var f = new ClothSimulationFilter(Cloud()) { ClothResolution = 1, ClassThreshold = 0.5 };
            Assert.True(f.Compute());
            bool[] first = (bool[])f.IsGround.Clone();
            Assert.True(f.Compute());
            Assert.Equal(first, f.IsGround);
        }
    }
}
