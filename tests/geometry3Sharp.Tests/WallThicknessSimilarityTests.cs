// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Similarity invariance of MeshWallThickness. InvarianceTests.WallThickness_ScalesWithTheInput covers a scale
    /// of the thickness values; this adds the analytic check (a slab, and a bar where the ball must shrink), the
    /// per-triangle values (TriangleThickness) in every frame (also UTM and rotated), the explicit MaxDistance, and
    /// the shrinking inscribed ball: on a slab the first ball already touches both faces, so a bar with walls close to
    /// the first ball is needed to exercise its tolerance.
    /// </summary>
    public class WallThicknessSimilarityTests
    {
        static DMesh3 Bar()
        {
            return new GridBox3Generator {
                Box = new Box3d(Vector3d.Zero, new Vector3d(1, 0.25, 2)), EdgeVertices = 5
            }.Generate().MakeDMesh();
        }

        // the triangles on the large faces x = +-1 of the bar, away from the end walls z = +-2 (the side walls are the
        // nearest contacts there)
        static bool OnLargeFace(Vector3d center)
        {
            return Math.Abs(Math.Abs(center.x) - 1) <= 1e-12 && Math.Abs(center.z) <= 1.5;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void RayAndInscribedSphere_MeasureTheSameSlabThickness(string frameName)
        {
            var slab = new GridBox3Generator {
                Box = new Box3d(Vector3d.Zero, new Vector3d(4, 4, 0.25)), EdgeVertices = 5
            }.Generate().MakeDMesh();
            Similarity frame = Similarity.ByName(frameName);
            DMesh3 transformed = Invariance.Transformed(slab, frame);
            // The thickness 0.5 is not a small difference of large numbers, so the plain Resolution applies; the factor 32
            // covers the roundings of the transformed coordinates, the ray and the back map.
            double tolerance = 32 * frame.Resolution(slab.CachedBounds.DiagonalLength);

            foreach (var method in new[] { MeshWallThickness.Methods.Ray, MeshWallThickness.Methods.InscribedSphere }) {
                var reference = new MeshWallThickness(slab) { Method = method, ComputeVertices = false, MaxDistance = 2 };
                var actual = new MeshWallThickness(transformed) {
                    Method = method, ComputeVertices = false, MaxDistance = frame.ApplyLength(2)
                };
                Assert.True(reference.Compute());
                Assert.True(actual.Compute());
                int checkedTriangles = 0;
                foreach (int tid in slab.TriangleIndices()) {
                    Vector3d center = slab.GetTriCentroid(tid);
                    // The central top and bottom faces are farther from a side wall than from the opposite face.
                    if (Math.Abs(center.z) != 0.25 || Math.Abs(center.x) > 2 || Math.Abs(center.y) > 2)
                        continue;
                    double measured = actual.TriangleThickness[tid] / frame.Scale;
                    Assert.InRange(measured, 0.5 - tolerance, 0.5 + tolerance);
                    if (frame.IsExact)
                        Assert.Equal(BitConverter.DoubleToInt64Bits(reference.TriangleThickness[tid]), BitConverter.DoubleToInt64Bits(measured));
                    ++checkedTriangles;
                }
                Assert.Equal(16, checkedTriangles);
            }
        }

        // A bar of 2 x 0.5 x 4 (half extents 1, 0.25, 2). On a large face (x = +-1) the ray crosses the bar, 2, but the
        // inscribed ball of radius 1 is cut by the side walls y = +-0.25: it shrinks to the ball tangent at the
        // centroid and to the nearer side wall, diameter 2 * (0.25 - |y|), in several iterations.
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void InscribedSphere_ShrinksToTheNearSideWallOfABar(string frameName)
        {
            DMesh3 bar = Bar();
            Similarity frame = Similarity.ByName(frameName);
            DMesh3 transformed = Invariance.Transformed(bar, frame);
            // The diameters are at least 0.25, so the plain Resolution applies. The iteration of the ball stops when a step
            // gains less than 1e-12 relative, so its result is within 1e-9 of the tangent ball; the factor 32 as above.
            double tolerance = 32 * frame.Resolution(bar.CachedBounds.DiagonalLength) + 1e-9;

            var reference = new MeshWallThickness(bar) {
                Method = MeshWallThickness.Methods.InscribedSphere, ComputeVertices = false, MaxDistance = 3
            };
            var actual = new MeshWallThickness(transformed) {
                Method = MeshWallThickness.Methods.InscribedSphere, ComputeVertices = false, MaxDistance = frame.ApplyLength(3)
            };
            var ray = new MeshWallThickness(transformed) {
                Method = MeshWallThickness.Methods.Ray, ComputeVertices = false, MaxDistance = frame.ApplyLength(3)
            };
            Assert.True(reference.Compute());
            Assert.True(actual.Compute());
            Assert.True(ray.Compute());
            int shrunk = 0;
            foreach (int tid in bar.TriangleIndices()) {
                if (!OnLargeFace(bar.GetTriCentroid(tid)))
                    continue;
                double expected = 2 * (0.25 - Math.Abs(bar.GetTriCentroid(tid).y));
                double measured = actual.TriangleThickness[tid] / frame.Scale;
                Assert.InRange(measured, expected - tolerance, expected + tolerance);
                // the ray goes through the whole bar
                Assert.InRange(ray.TriangleThickness[tid] / frame.Scale, 2 - tolerance, 2 + tolerance);
                if (frame.IsExact)
                    Assert.Equal(BitConverter.DoubleToInt64Bits(reference.TriangleThickness[tid]), BitConverter.DoubleToInt64Bits(measured));
                if (expected < 0.5 - 1e-9)
                    ++shrunk;
            }
            Assert.True(shrunk >= 8, "not enough triangles in the shrinking case: " + shrunk);
        }

        // A MaxDistance below the thickness of the bar leaves no opposite wall: no value, in every frame
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void ExplicitMaxDistance_BelowTheThickness_GivesNoValue(string frameName)
        {
            DMesh3 bar = Bar();
            Similarity frame = Similarity.ByName(frameName);
            DMesh3 transformed = Invariance.Transformed(bar, frame);
            foreach (var method in new[] { MeshWallThickness.Methods.Ray, MeshWallThickness.Methods.InscribedSphere }) {
                var actual = new MeshWallThickness(transformed) {
                    Method = method, ComputeVertices = false, MaxDistance = frame.ApplyLength(1.5)
                };
                Assert.True(actual.Compute());
                int count = 0;
                foreach (int tid in bar.TriangleIndices()) {
                    if (!OnLargeFace(bar.GetTriCentroid(tid)))
                        continue;
                    Assert.True(double.IsNaN(actual.TriangleThickness[tid]), method + " " + tid);
                    ++count;
                }
                Assert.True(count > 0);
            }
        }
    }
}
