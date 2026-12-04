// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Similarity invariance of the sphere fit of PrimitiveFit3. The six symmetric points of the first test make the
    /// closed-form start exact, so the Levenberg-Marquardt refinement never takes a step there; the noisy clouds make it
    /// iterate (its step size, its stop test), and the default InlierDistance and MaxRadius (0: relative to the size of
    /// the cloud) are checked with the RANSAC path, where the inlier distance decides, and without it, where the radius
    /// limit does.
    /// </summary>
    public class PrimitiveFit3SimilarityTests
    {
        static readonly Vector3d Center = new Vector3d(0.5, -0.75, 1.25);
        const double Radius = 2;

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
            Vector3d[] points = {
                Center + Radius * Vector3d.AxisX, Center - Radius * Vector3d.AxisX,
                Center + Radius * Vector3d.AxisY, Center - Radius * Vector3d.AxisY,
                Center + Radius * Vector3d.AxisZ, Center - Radius * Vector3d.AxisZ
            };
            Similarity frame = Similarity.ByName(frameName);
            var actual = Fit(points, frame);
            Vector3d mappedCenter = frame.Inverse(actual.SphereCenter);
            double mappedRadius = actual.SphereRadius / frame.Scale;
            // The cloud has the size (diameter) 4; the factor 16 covers the roundings of the transformed coordinates and
            // of the small linear system of the closed-form start.
            double tolerance = 16 * frame.Resolution(4);
            Assert.InRange(mappedCenter.Distance(Center), 0, tolerance);
            Assert.InRange(mappedRadius, Radius - tolerance, Radius + tolerance);
            if (frame.IsExact) {
                var baseline = Fit(points, Similarity.Identity);
                AssertBitwise(baseline, mappedCenter, mappedRadius);
            }
        }

        static void AssertBitwise(PrimitiveFit3 baseline, Vector3d mappedCenter, double mappedRadius)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.SphereRadius), BitConverter.DoubleToInt64Bits(mappedRadius));
            for (int axis = 0; axis < 3; ++axis)
                Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.SphereCenter[axis]), BitConverter.DoubleToInt64Bits(mappedCenter[axis]));
        }

        // 40 points of the sphere in golden-angle directions, each pushed radially by a fixed pattern of +-noise (mean 0)
        static Vector3d[] NoisySphere(double noise)
        {
            const int n = 40;
            double[] pattern = { 1, -1, 0.5, -0.5 };
            double golden = Math.PI * (3 - Math.Sqrt(5));
            var points = new Vector3d[n];
            for (int i = 0; i < n; ++i) {
                double z = 1 - 2 * (i + 0.5) / n, s = Math.Sqrt(1 - z * z), phi = i * golden;
                var dir = new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), z);
                points[i] = Center + (Radius + noise * pattern[i % 4]) * dir;
            }
            return points;
        }

        // the noise 1e-3 is far above the closed-form error, so the refinement takes steps; 1e-9 is near the rounding
        // level of the closed form
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void NoisySphereFit_RefinesToTheSameSphereInEveryFrame(string frameName)
        {
            CheckNoisySphere(Similarity.ByName(frameName));
        }

        // The squared residuals of the fit (cost, about 2.5e-5 at the scale 1 for the noise 1e-3) are about 2e-23 at 2^-30, below the floor 1e-20 of
        // the stop test of the refinement: with an absolute floor it stops earlier there than at the scale 1, and the
        // result differs in the last bits; a relative test makes the result the same at every power of two.
        [Theory]
        [InlineData(-30)]
        [InlineData(-40)]
        public void NoisySphereFit_AtTinyPowersOfTwo_IsTheSameBitForBit(int exponent)
        {
            CheckNoisySphere(new Similarity("scale 2^" + exponent, Math.Pow(2, exponent), Matrix3d.Identity, Vector3d.Zero));
        }

        static void CheckNoisySphere(Similarity frame)
        {
            foreach (double noise in new[] { 1e-3, 1e-9 }) {
                Vector3d[] points = NoisySphere(noise);
                foreach (bool defaults in new[] { false, true }) {
                    PrimitiveFit3 Run(Similarity f)
                    {
                        var fit = new PrimitiveFit3(points.Select(f.Apply)) {
                            Primitive = PrimitiveFit3.Primitives.Sphere, UseRansac = false,
                            // 0: the relative defaults, 0.01 and 10 times the size of the cloud
                            InlierDistance = defaults ? 0 : f.ApplyLength(0.01), MaxRadius = defaults ? 0 : f.ApplyLength(3)
                        };
                        Assert.True(fit.Compute());
                        Assert.Equal(points.Length, fit.InlierCount);
                        return fit;
                    }
                    var actual = Run(frame);
                    Vector3d mappedCenter = frame.Inverse(actual.SphereCenter);
                    double mappedRadius = actual.SphereRadius / frame.Scale;
                    // the least squares fit of points within +-noise of the sphere: center and radius within a few noise
                    // (4 is a bound with room, the pattern has mean 0 over 40 well spread points); the rest as above
                    double tolerance = 4 * noise + 16 * frame.Resolution(4);
                    Assert.InRange(mappedCenter.Distance(Center), 0, tolerance);
                    Assert.InRange(mappedRadius, Radius - tolerance, Radius + tolerance);
                    if (frame.IsExact)
                        AssertBitwise(Run(Similarity.Identity), mappedCenter, mappedRadius);
                }
            }
        }

        // RANSAC with the default inlier distance (0.01 of the size of the cloud): the noise 1e-3 of the sphere is inside, four
        // points 0.25 to 0.5 off the sphere (the cloud has the size 4) are outside, in every frame
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void RansacWithDefaultLimits_SeparatesTheOutliersInEveryFrame(string frameName)
        {
            Similarity frame = Similarity.ByName(frameName);
            Vector3d[] sphere = NoisySphere(1e-3);
            double[] off = { 0.3, -0.4, 0.5, -0.25 };
            Vector3d[] points = sphere.Concat(off.Select((o, k) => {
                Vector3d dir = (new Vector3d(1 + k, 2 - k, 0.5 * k - 1)).Normalized;
                return Center + (Radius + o) * dir;
            })).ToArray();

            PrimitiveFit3 Run(Similarity f)
            {
                var fit = new PrimitiveFit3(points.Select(f.Apply)) {
                    Primitive = PrimitiveFit3.Primitives.Sphere, UseRansac = true, Seed = 3, InlierDistance = 0, MaxRadius = 0
                };
                Assert.True(fit.Compute());
                Assert.Equal(sphere.Length, fit.InlierCount);
                for (int i = 0; i < points.Length; ++i)
                    Assert.Equal(i < sphere.Length, fit.IsInlier[i]);
                return fit;
            }
            var actual = Run(frame);
            Vector3d mappedCenter = frame.Inverse(actual.SphereCenter);
            double mappedRadius = actual.SphereRadius / frame.Scale;
            double tolerance = 4e-3 + 16 * frame.Resolution(5);
            Assert.InRange(mappedCenter.Distance(Center), 0, tolerance);
            Assert.InRange(mappedRadius, Radius - tolerance, Radius + tolerance);
            if (frame.IsExact)
                AssertBitwise(Run(Similarity.Identity), mappedCenter, mappedRadius);
        }
    }
}
