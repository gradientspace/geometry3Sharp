// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    public class WallThicknessSimilarityTests
    {
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void RayAndInscribedSphere_MeasureTheSameSlabThickness(string frameName)
        {
            var slab = new GridBox3Generator {
                Box = new Box3d(Vector3d.Zero, new Vector3d(4, 4, 0.25)), EdgeVertices = 5
            }.Generate().MakeDMesh();
            Similarity frame = Similarity.ByName(frameName);
            DMesh3 transformed = Invariance.Transformed(slab, frame);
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
    }
}
