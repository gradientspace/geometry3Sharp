// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    public class MeshDeviationSimilarityTests
    {
        static DMesh3 Triangle(Vector3d a, Vector3d b, Vector3d c)
        {
            var mesh = new DMesh3();
            mesh.AppendTriangle(mesh.AppendVertex(a), mesh.AppendVertex(b), mesh.AppendVertex(c));
            return mesh;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Compute_MapsSignedDistancesAndClosestPointsBackToTheInputFrame(string frameName)
        {
            DMesh3 reference = Triangle(new Vector3d(-4, -4, 0), new Vector3d(8, -4, 0), new Vector3d(-4, 8, 0));
            DMesh3 source = Triangle(new Vector3d(-1, -1, -0.25), new Vector3d(1, -1, 0.5), new Vector3d(-1, 1, 0.125));
            Similarity frame = Similarity.ByName(frameName);
            double tolerance = 32 * frame.Resolution(reference.CachedBounds.DiagonalLength);
            var baseline = new MeshDeviation(source, reference);
            var actual = new MeshDeviation(Invariance.Transformed(source, frame), Invariance.Transformed(reference, frame)) {
                ComputeTriangleBounds = true, CertifiedTolerance = frame.ApplyLength(1e-3)
            };
            Assert.True(baseline.Compute());
            Assert.True(actual.Compute());
            Assert.Equal(source.VertexCount, actual.VertexStatistics.Count);
            foreach (int vid in source.VertexIndices()) {
                Vector3d p = source.GetVertex(vid);
                double deviation = actual.VertexDeviation[vid] / frame.Scale;
                Assert.InRange(deviation, p.z - tolerance, p.z + tolerance);
                Assert.InRange(frame.Inverse(actual.ClosestPoint[vid]).Distance(new Vector3d(p.x, p.y, 0)), 0, tolerance);
                Assert.Equal(0, actual.ClosestTriangle[vid]);
                if (frame.IsExact)
                    Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.VertexDeviation[vid]), BitConverter.DoubleToInt64Bits(deviation));
            }
            // All three feet lie within the reference triangle. The maximal absolute height is at a vertex.
            Assert.Equal(0, actual.TriangleBoundsUnconverged);
            Assert.InRange(actual.TriangleDeviationLower[0] / frame.Scale, 0.5 - tolerance, 0.5 + tolerance);
            Assert.InRange(actual.TriangleDeviationUpper[0] / frame.Scale, 0.5 - tolerance, 0.5 + 1e-3 + tolerance);
        }
    }
}
