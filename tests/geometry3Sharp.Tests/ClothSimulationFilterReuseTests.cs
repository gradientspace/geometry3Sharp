using System;
using System.Collections.Generic;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786 (API pass): a failed ClothSimulationFilter.Compute() kept the outputs of the run before (IsGround of another cloud), and
    /// options that make the classification meaningless (a zero or NaN time step, an infinite resolution, a NaN threshold) returned
    /// true. Uses only members that exist before the fix.
    /// </summary>
    public class ClothSimulationFilterReuseTests
    {
        // a gently sloping plane with a box on it
        static List<Vector3d> Cloud(double dx = 0)
        {
            var pts = new List<Vector3d>();
            for (int j = 0; j < 30; ++j)
                for (int i = 0; i < 30; ++i) {
                    double x = i, y = j, z = 0.05 * x;
                    if (i >= 12 && i < 18 && j >= 12 && j < 18) z += 4;
                    pts.Add(new Vector3d(x + dx, y, z));
                }
            return pts;
        }

        static void AssertReset(ClothSimulationFilter c)
        {
            Assert.Null(c.IsGround);
            Assert.Null(c.ClothHeight);
            Assert.Equal(Vector2d.Zero, c.ClothOrigin);
            Assert.Equal(0, c.Iterations);
        }

        static ClothSimulationFilter Succeeded()
        {
            var c = new ClothSimulationFilter(Cloud());
            Assert.True(c.Compute());
            Assert.NotNull(c.IsGround); Assert.NotNull(c.ClothHeight); Assert.True(c.Iterations > 0);
            return c;
        }

        [Fact]
        public void AFailedRun_KeepsNothingOfTheRunBefore()
        {
            // the five refusals: no points, a bad resolution, no finite point, a cloth larger than MaxCells, a cancel
            var c = Succeeded(); c.Points = new List<Vector3d>(); Assert.False(c.Compute()); AssertReset(c);
            c = Succeeded(); c.ClothResolution = 0; Assert.False(c.Compute()); AssertReset(c);
            c = Succeeded(); c.Points = new List<Vector3d> { new Vector3d(double.NaN, 0, 0) }; Assert.False(c.Compute()); AssertReset(c);
            c = Succeeded(); c.Points = new List<Vector3d> { Vector3d.Zero, new Vector3d(70000, 70000, 0) }; Assert.False(c.Compute()); AssertReset(c);
            c = Succeeded(); c.CancelF = () => true; Assert.False(c.Compute()); AssertReset(c);
            // a cancel inside the iterations (after the collision heights)
            c = Succeeded(); int calls = 0; c.CancelF = () => ++calls > 3; Assert.False(c.Compute()); AssertReset(c);
        }

        [Fact]
        public void Reuse_TheSecondRunEqualsAFreshOne()
        {
            var c = Succeeded();
            c.Points = Cloud(0.5);
            Assert.True(c.Compute());
            var fresh = new ClothSimulationFilter(Cloud(0.5));
            Assert.True(fresh.Compute());
            Assert.Equal(fresh.IsGround, c.IsGround);
            Assert.Equal(fresh.ClothHeight, c.ClothHeight);
            Assert.Equal(fresh.ClothOrigin, c.ClothOrigin);
            Assert.Equal(fresh.Iterations, c.Iterations);
        }

        public static IEnumerable<object[]> InvalidOptions()
        {
            foreach (double v in new[] { 0.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity }) yield return new object[] { "TimeStep", v };
            foreach (double v in new[] { double.NaN, double.PositiveInfinity, -1.0 }) yield return new object[] { "ClothResolution", v };
            foreach (double v in new[] { double.NaN, double.PositiveInfinity, -0.1 }) yield return new object[] { "ClassThreshold", v };
            yield return new object[] { "SlopeStep", double.NaN };
            yield return new object[] { "SlopeStepDown", double.NaN };
        }

        // each of these gave true with a meaningless classification (eg TimeStep 0: the cloth never falls, every point non-ground)
        [Theory]
        [MemberData(nameof(InvalidOptions))]
        public void InvalidOptions_AreRefused(string option, double value)
        {
            var c = Succeeded();
            switch (option) {
                case "TimeStep": c.TimeStep = value; break;
                case "ClothResolution": c.ClothResolution = value; break;
                case "ClassThreshold": c.ClassThreshold = value; break;
                case "SlopeStep": c.SlopeStep = value; break;
                case "SlopeStepDown": c.SlopeStepDown = value; break;
            }
            Assert.False(c.Compute());
            AssertReset(c);
        }

        // the boundary values that stay valid
        [Fact]
        public void ValidEdgeValues_StillRun()
        {
            Assert.True(new ClothSimulationFilter(Cloud()) { ClassThreshold = 0 }.Compute());
            Assert.True(new ClothSimulationFilter(Cloud()) { SlopeStep = 0 }.Compute());           // 0 = off, as documented
            Assert.True(new ClothSimulationFilter(Cloud()) { SlopeStep = double.PositiveInfinity }.Compute());
            // TimeStep is used squared: a negative one is the positive one (it ran before and still does), bit for bit
            var pos = new ClothSimulationFilter(Cloud()) { TimeStep = 0.5 };
            var neg = new ClothSimulationFilter(Cloud()) { TimeStep = -0.5 };
            Assert.True(pos.Compute()); Assert.True(neg.Compute());
            Assert.Equal(pos.IsGround, neg.IsGround);
            Assert.Equal(pos.ClothHeight, neg.ClothHeight);
            // a negative MaxIterations counts as 0 (the fall steps still run)
            var none = new ClothSimulationFilter(Cloud()) { MaxIterations = int.MinValue };
            var zero = new ClothSimulationFilter(Cloud()) { MaxIterations = 0 };
            Assert.True(none.Compute()); Assert.True(zero.Compute());
            Assert.Equal(zero.IsGround, none.IsGround);
        }
    }
}
