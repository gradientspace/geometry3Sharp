// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    public class PrimitiveFit3SimilarityTests
    {
        static PrimitiveFit3 Fit(Vector3d[] points, Similarity frame)
        {
            var fit = new PrimitiveFit3(points.Select(frame.Apply)) {
                Primitive = PrimitiveFit3.Primitives.Sphere, UseRansac = false,
                InlierDistance = frame.ApplyLength(0.01), MaxRadius = frame.ApplyLength(3)
            };
            Assert.True(fit.Compute());
            Assert.Equal(points.Length, fit.InlierCount);
            return fit;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void SphereFit_ReturnsTheSameCenterAndRadiusInModelUnits(string frameName)
        {
            var center = new Vector3d(0.5, -0.75, 1.25);
            const double radius = 2;
            Vector3d[] points = {
                center + radius * Vector3d.AxisX, center - radius * Vector3d.AxisX,
                center + radius * Vector3d.AxisY, center - radius * Vector3d.AxisY,
                center + radius * Vector3d.AxisZ, center - radius * Vector3d.AxisZ
            };
            Similarity frame = Similarity.ByName(frameName);
            var actual = Fit(points, frame);
            Vector3d mappedCenter = frame.Inverse(actual.SphereCenter);
            double mappedRadius = actual.SphereRadius / frame.Scale;
            double tolerance = 16 * frame.Resolution(4);
            Assert.InRange(mappedCenter.Distance(center), 0, tolerance);
            Assert.InRange(mappedRadius, radius - tolerance, radius + tolerance);
            if (frame.IsExact) {
                var baseline = Fit(points, Similarity.Identity);
                Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.SphereRadius), BitConverter.DoubleToInt64Bits(mappedRadius));
                for (int axis = 0; axis < 3; ++axis)
                    Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.SphereCenter[axis]), BitConverter.DoubleToInt64Bits(mappedCenter[axis]));
            }
        }
    }
}
