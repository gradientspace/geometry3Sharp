using System;
using System.Collections.Generic;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1823: DistPoint2Circle2 and DistPoint3Circle3 took a radial vector shorter than the absolute MathUtil.Epsilon (2.2e-16) for zero, so a
    /// point exactly on a circle of radius 2^-56 was treated as the centre (2D) or a point of the axis (3D): a positive distance and
    /// AllCirclePointsEquidistant. Now only an exactly zero radial vector is.
    /// </summary>
    public class DistPointCircleOnCircleTests
    {
        static Circle3d Circle3(Vector3d c, double r) => new Circle3d(c, r, Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ);

        // a point on the circle at every power of two from 1 to 2^-500 (the squared radial length stays a normal double): distance 0, the
        // closest point is the point, not equidistant (the radius 2^-56 is the repro of the issue)
        [Theory]
        [InlineData(0)]
        [InlineData(-30)]
        [InlineData(-56)]
        [InlineData(-200)]
        [InlineData(-500)]
        [InlineData(30)]
        public void PointOnTheCircle_HasDistanceZero_AtEveryPowerOfTwo(int k)
        {
            double r = ExactPoint3.ScaleB(1, k);
            var p2 = new Vector2d(0, r);
            var d2 = new DistPoint2Circle2(p2, new Circle2d(Vector2d.Zero, r)).Compute();
            Assert.Equal(0.0, d2.Get());
            Assert.False(d2.AllCirclePointsEquidistant);
            Assert.Equal(p2, d2.CircleClosest);
            var p3 = new Vector3d(0, r, 0);
            var d3 = new DistPoint3Circle3(p3, Circle3(Vector3d.Zero, r)).Compute();
            Assert.Equal(0.0, d3.Get());
            Assert.False(d3.AllCirclePointsEquidistant);
            Assert.Equal(p3, d3.CircleClosest);
        }

        // a point off a small circle: the same distance and closest point as at unit scale, scaled, bit for bit
        [Theory]
        [InlineData(-56)]
        [InlineData(-200)]
        public void PointOffASmallCircle_IsTheUnitCaseScaled(int k)
        {
            double s = ExactPoint3.ScaleB(1, k);
            var unit2 = new DistPoint2Circle2(new Vector2d(0.3, 0.4), new Circle2d(Vector2d.Zero, 1)).Compute();
            var small2 = new DistPoint2Circle2(new Vector2d(0.3, 0.4) * s, new Circle2d(Vector2d.Zero, s)).Compute();
            Assert.Equal(unit2.Get() * s, small2.Get());
            Assert.Equal(unit2.CircleClosest * s, small2.CircleClosest);
            var unit3 = new DistPoint3Circle3(new Vector3d(0.3, 0.4, 0.2), Circle3(Vector3d.Zero, 1)).Compute();
            var small3 = new DistPoint3Circle3(new Vector3d(0.3, 0.4, 0.2) * s, Circle3(Vector3d.Zero, s)).Compute();
            Assert.Equal(unit3.Get() * s, small3.Get());
            Assert.Equal(unit3.CircleClosest * s, small3.CircleClosest);
        }

        // a genuinely zero radial vector (the centre in 2D, a point of the axis in 3D) is still the equidistant case, at every scale
        [Theory]
        [InlineData(0)]
        [InlineData(-56)]
        [InlineData(-500)]
        public void CentreAndAxisPoints_AreStillEquidistant(int k)
        {
            double r = ExactPoint3.ScaleB(1, k);
            var d2 = new DistPoint2Circle2(Vector2d.Zero, new Circle2d(Vector2d.Zero, r)).Compute();
            Assert.True(d2.AllCirclePointsEquidistant);
            Assert.Equal(r, d2.Get());
            var d3 = new DistPoint3Circle3(new Vector3d(0, 0, 0.75 * r), Circle3(Vector3d.Zero, r)).Compute();
            Assert.True(d3.AllCirclePointsEquidistant);
            Assert.Equal(1.25 * r, d3.Get());
        }

        // a point near the axis but off it (a radial part of 1e-6 of |P - C|, far above the rounding threshold of 8 units): not equidistant,
        // the closest point in the direction of the offset; at unit scale and at 2^-56
        [Theory]
        [InlineData(0)]
        [InlineData(-56)]
        public void PointNearTheAxis_FollowsItsOffset(int k)
        {
            double s = ExactPoint3.ScaleB(1, k);
            var d3 = new DistPoint3Circle3(new Vector3d(2e-6, 0, 2) * s, Circle3(Vector3d.Zero, s)).Compute();
            Assert.False(d3.AllCirclePointsEquidistant);
            Assert.Equal(new Vector3d(s, 0, 0), d3.CircleClosest);
            var other = new DistPoint3Circle3(new Vector3d(0, -2e-6, 2) * s, Circle3(Vector3d.Zero, s)).Compute();
            Assert.False(other.AllCirclePointsEquidistant);
            Assert.Equal(new Vector3d(0, -s, 0), other.CircleClosest);
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        // over Similarity.All(): a point on a circle of radius 1.5 (built in the frame) is at a distance of the coordinate rounding only, not
        // equidistant, with the closest point at the point; the centre (2D) and an axis point (3D, frames without a translation) stay equidistant;
        // under 2^k the distance and the closest point are those of the identity scaled, bit for bit
        [Theory, MemberData(nameof(Frames))]
        public void OnCircleAndCentre_AreInvariantUnderSimilarities(string frame)
        {
            Similarity s = Similarity.ByName(frame);
            Vector3d c = new Vector3d(0.1, 0.2, 0.3), u = s.ApplyDirection(Vector3d.AxisX), v = s.ApplyDirection(Vector3d.AxisY), n = s.ApplyDirection(Vector3d.AxisZ);
            Vector3d onCircle = s.Apply(c + new Vector3d(0.9, 1.2, 0));       // (c + 1.5 (0.6, 0.8, 0): on the circle)
            var circle = new Circle3d(s.Apply(c), 1.5 * s.Scale, u, v, n);
            var d3 = new DistPoint3Circle3(onCircle, circle).Compute();
            Assert.False(d3.AllCirclePointsEquidistant);
            Assert.True(Math.Sqrt(d3.DistanceSquared) <= s.DistanceResolution(1.5 * s.Scale), frame + ": " + Math.Sqrt(d3.DistanceSquared));
            Assert.True(d3.CircleClosest.Distance(onCircle) <= 2 * s.DistanceResolution(1.5 * s.Scale), frame + ": closest point");
            // a point of the axis: equidistant in every frame without a translation (in a rotated frame it is off the axis by the rounding of the
            // projection only, below the relative threshold of 8 rounding units of |P - C|; a noise taken for a direction would give a closest
            // point off the plane). Far from the origin the rounding of the input coordinates (1e-9 at the UTM offset, against a circle of 1.5e-3)
            // moves it off the axis for real: not equidistant there, the distance the same to that rounding
            var axis = new DistPoint3Circle3(s.Apply(c + new Vector3d(0, 0, 2)), circle).Compute();
            if (s.Translation == Vector3d.Zero) Assert.True(axis.AllCirclePointsEquidistant, frame);
            Assert.True(Math.Abs(Math.Sqrt(axis.DistanceSquared) - 2.5 * s.Scale) <= 2 * s.DistanceResolution(2.5 * s.Scale), frame + ": axis distance");
            if (s.IsExact) {
                var id = new DistPoint3Circle3(c + new Vector3d(0.9, 1.2, 0), Circle3(c, 1.5)).Compute();
                Assert.Equal(id.DistanceSquared * s.Scale * s.Scale, d3.DistanceSquared);
                Assert.Equal(id.CircleClosest * s.Scale, d3.CircleClosest);
            }
        }

        public static IEnumerable<object[]> Frames2D() => Similarity.Names2D();

        [Theory, MemberData(nameof(Frames2D))]
        public void OnCircleAndCentre2D_AreInvariantUnderSimilarities(string frame)
        {
            Similarity s = Similarity.ByName(frame);
            Vector2d c = new Vector2d(0.1, 0.2), on = c + new Vector2d(0.9, 1.2);
            var circle = new Circle2d(s.Apply2d(c), 1.5 * s.Scale);
            var d2 = new DistPoint2Circle2(s.Apply2d(on), circle).Compute();
            Assert.False(d2.AllCirclePointsEquidistant);
            Assert.True(Math.Sqrt(d2.DistanceSquared) <= s.DistanceResolution(1.5 * s.Scale), frame + ": " + Math.Sqrt(d2.DistanceSquared));
            Assert.True(d2.CircleClosest.Distance(s.Apply2d(on)) <= 2 * s.DistanceResolution(1.5 * s.Scale), frame + ": closest point");
            var centre = new DistPoint2Circle2(s.Apply2d(c), circle).Compute();
            Assert.True(centre.AllCirclePointsEquidistant, frame);
            Assert.True(Math.Abs(Math.Sqrt(centre.DistanceSquared) - 1.5 * s.Scale) <= 2 * s.DistanceResolution(1.5 * s.Scale), frame);
            if (s.IsExact) {
                var id = new DistPoint2Circle2(on, new Circle2d(c, 1.5)).Compute();
                Assert.Equal(id.DistanceSquared * s.Scale * s.Scale, d2.DistanceSquared);
                Assert.Equal(id.CircleClosest * s.Scale, d2.CircleClosest);
            }
        }
    }
}
