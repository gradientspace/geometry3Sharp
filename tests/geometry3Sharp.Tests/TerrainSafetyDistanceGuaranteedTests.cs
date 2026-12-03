using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// TerrainSafetyLines.DistanceGuaranteed (#1833): Success says the lines were drawn, not that they keep the distance. The flag does:
    /// true for Horizontal, for Guaranteed only if Certified, never for AlongSurface (not even with the MeasureAlongSurface measurement).
    /// </summary>
    public class TerrainSafetyDistanceGuaranteedTests
    {
        // a flat n x n grid of 1 m cells, the source at the centre vertex
        static DMesh3 Flat(int n, out int v0)
        {
            var m = new DMesh3();
            for (int j = 0; j < n; ++j) for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(i, j, 0));
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) { int p = j * n + i; m.AppendTriangle(p, p + 1, p + n + 1); m.AppendTriangle(p, p + n + 1, p + n); }
            v0 = (n / 2) * n + n / 2;
            return m;
        }

        // the #1833 terrain (a rough 81 x 81 grid), where Guaranteed is not certified by default
        static DMesh3 Rough(out int v0)
        {
            var rnd = new Random(5);
            double a = rnd.NextDouble() * 6, b = rnd.NextDouble() * 6, c = rnd.NextDouble() * 6;
            int n = 81; var m = new DMesh3();
            for (int j = 0; j < n; ++j) for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(i, j, 3 * Math.Sin(.9 * i + a) * Math.Cos(.8 * j + b) + 1.5 * Math.Sin(2.1 * i + 1.3 * j + c)));
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) { int p = j * n + i; m.AppendTriangle(p, p + 1, p + n + 1); m.AppendTriangle(p, p + n + 1, p + n); }
            v0 = (n / 2) * n + n / 2;
            return m;
        }

        static TerrainSafetyLines Make(DMesh3 t, int v0, double d, TerrainSafetyLines.Modes mode, double scale = 1)
        {
            var sl = new TerrainSafetyLines(t, new[] { new List<Vector3d> { t.GetVertex(v0) } }, d) { Mode = mode };
            sl.Tolerance = 0.01 * scale; sl.ExcessTolerance = double.PositiveInfinity;
            return sl;
        }

        [Fact]
        public void Horizontal_IsGuaranteed()
        {
            DMesh3 t = Flat(21, out int v0);
            var sl = Make(t, v0, 5, TerrainSafetyLines.Modes.Horizontal);
            Assert.True(sl.Compute());
            Assert.NotEmpty(sl.Lines);
            Assert.True(sl.DistanceGuaranteed);
        }

        [Fact]
        public void Guaranteed_IsGuaranteedOnlyIfCertified()
        {
            DMesh3 t = Flat(21, out int v0);
            var sl = Make(t, v0, 5, TerrainSafetyLines.Modes.Guaranteed);
            Assert.True(sl.Compute());
            Assert.True(sl.Certified);
            Assert.True(sl.DistanceGuaranteed);
            // the #1833 terrain with the default ExcessTolerance: Success, not certified, no guarantee (the safe side holds: MinLineDistance >= SafetyDistance)
            DMesh3 rough = Rough(out int r0);
            var rl = new TerrainSafetyLines(rough, new[] { new List<Vector3d> { rough.GetVertex(r0) } }, 5) { Mode = TerrainSafetyLines.Modes.Guaranteed };
            Assert.True(rl.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.Success, rl.Status);
            Assert.False(rl.Certified);
            Assert.False(rl.DistanceGuaranteed);
            Assert.True(rl.MinLineDistance >= 5);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AlongSurface_IsNeverGuaranteed_AlsoWithTheMeasurement(bool measure)
        {
            DMesh3 rough = Rough(out int v0);
            var sl = new TerrainSafetyLines(rough, new[] { new List<Vector3d> { rough.GetVertex(v0) } }, 12.0) { Mode = TerrainSafetyLines.Modes.AlongSurface, MeasureAlongSurface = measure };
            Assert.True(sl.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.Success, sl.Status);
            Assert.NotEmpty(sl.Lines);
            Assert.False(sl.DistanceGuaranteed);
            if (measure) Assert.True(sl.AlongSurfaceMeasured && sl.LinePointsBelowSafetyDistance > 0);   // the #1833 repro: lines inside the distance
        }

        [Fact]
        public void AlongSurface_OnAFlatMesh_IsNeverGuaranteed()
        {
            // a flat plane, where the measurement finds the line a little inside the distance too: still false when it finds none
            DMesh3 flat = Flat(41, out int f0);
            var fl = new TerrainSafetyLines(flat, new[] { new List<Vector3d> { flat.GetVertex(f0) } }, 6.0) { Mode = TerrainSafetyLines.Modes.AlongSurface, MeasureAlongSurface = true, SafetyMargin = 3 };
            Assert.True(fl.Compute());
            Assert.False(fl.DistanceGuaranteed);
        }

        [Fact]
        public void Flag_FollowsTheLastCompute()
        {
            DMesh3 t = Flat(21, out int v0);
            var sl = Make(t, v0, 5, TerrainSafetyLines.Modes.Horizontal);
            Assert.False(sl.DistanceGuaranteed);        // before Compute
            Assert.True(sl.Compute()); Assert.True(sl.DistanceGuaranteed);
            Assert.True(sl.Compute()); Assert.True(sl.DistanceGuaranteed);      // twice
            sl.Mode = TerrainSafetyLines.Modes.AlongSurface;
            Assert.True(sl.Compute()); Assert.False(sl.DistanceGuaranteed);     // another mode
            sl.Mode = TerrainSafetyLines.Modes.Horizontal;
            Assert.True(sl.Compute()); Assert.True(sl.DistanceGuaranteed);
            sl.SafetyDistance = -1;                                             // an invalid Compute clears it
            Assert.False(sl.Compute());
            Assert.False(sl.DistanceGuaranteed);
            // Guaranteed with RequireCertified that fails (the rough terrain): no flag
            DMesh3 rough = Rough(out int r0);
            var rl = new TerrainSafetyLines(rough, new[] { new List<Vector3d> { rough.GetVertex(r0) } }, 5) { Mode = TerrainSafetyLines.Modes.Guaranteed, RequireCertified = true };
            Assert.False(rl.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.NotCertified, rl.Status);
            Assert.False(rl.DistanceGuaranteed);
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        // the flat plane in every frame: the flag of each mode is the same (rotated planes tilt, the distance is measured on them)
        [Theory]
        [MemberData(nameof(Frames))]
        public void Flag_IsInvariantUnderSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 t = Flat(21, out int v0);
            DMesh3 moved = Invariance.Transformed(t, s);
            foreach (var mode in new[] { TerrainSafetyLines.Modes.Horizontal, TerrainSafetyLines.Modes.Guaranteed, TerrainSafetyLines.Modes.AlongSurface }) {
                var a = Make(t, v0, 5, mode);
                var b = Make(moved, v0, 5 * s.Scale, mode, s.Scale);
                Assert.True(a.Compute());
                bool ok = b.Compute();
                if (!ok) { Assert.False(b.DistanceGuaranteed); continue; }   // (a frame that rounds the terrain too far is refused, with no flag)
                Assert.Equal(a.DistanceGuaranteed, b.DistanceGuaranteed);
                Assert.Equal(mode != TerrainSafetyLines.Modes.AlongSurface, b.DistanceGuaranteed);
            }
        }
    }
}
