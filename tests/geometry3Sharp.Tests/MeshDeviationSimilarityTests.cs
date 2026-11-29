// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Similarity invariance of MeshDeviation. InvarianceTests.Deviation_ScalesWithTheInput covers the vertex values
    /// under scales; this adds the far-from-origin frames (UTM, rotated), the closest points, the per-triangle
    /// intervals (TriangleDeviationLower / Upper) and their worst points against analytic values, a triangle whose
    /// maximum lies inside it (not at a corner), the default relative CertifiedTolerance (0), and bit-for-bit
    /// equality of all of these under the 2^k scales.
    /// </summary>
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
            // The distances are at least 0.125 (no cancellation to a small value), so the plain Resolution applies; the
            // factor 32 covers the few roundings of a transformed coordinate, the projection and the map back.
            double tolerance = 32 * frame.Resolution(reference.CachedBounds.DiagonalLength);
            var baseline = new MeshDeviation(source, reference) { ComputeTriangleBounds = true, CertifiedTolerance = 1e-3 };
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
                    AssertBitwiseVertex(baseline, actual, frame, vid);
            }
            // All three feet lie within the reference triangle. The maximal absolute height is at a vertex.
            Assert.Equal(0, actual.TriangleBoundsUnconverged);
            Assert.InRange(actual.TriangleDeviationLower[0] / frame.Scale, 0.5 - tolerance, 0.5 + tolerance);
            Assert.InRange(actual.TriangleDeviationUpper[0] / frame.Scale, 0.5 - tolerance, 0.5 + 1e-3 + tolerance);
            Assert.InRange(frame.Inverse(actual.TriangleWorstPoint[0]).Distance(new Vector3d(1, -1, 0.5)), 0, tolerance);
            if (frame.IsExact)
                AssertBitwiseTriangle(baseline, actual, frame, 0);
        }

        static void AssertBitwiseVertex(MeshDeviation baseline, MeshDeviation actual, Similarity frame, int vid)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.VertexDeviation[vid]),
                BitConverter.DoubleToInt64Bits(actual.VertexDeviation[vid] / frame.Scale));
            for (int k = 0; k < 3; ++k)
                Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.ClosestPoint[vid][k]),
                    BitConverter.DoubleToInt64Bits(actual.ClosestPoint[vid][k] / frame.Scale));
        }

        // power-of-two frames: every output of the triangle bounds equals the baseline's, bit for bit
        static void AssertBitwiseTriangle(MeshDeviation baseline, MeshDeviation actual, Similarity frame, int tid)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.TriangleDeviationLower[tid]),
                BitConverter.DoubleToInt64Bits(actual.TriangleDeviationLower[tid] / frame.Scale));
            Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.TriangleDeviationUpper[tid]),
                BitConverter.DoubleToInt64Bits(actual.TriangleDeviationUpper[tid] / frame.Scale));
            for (int k = 0; k < 3; ++k)
                Assert.Equal(BitConverter.DoubleToInt64Bits(baseline.TriangleWorstPoint[tid][k]),
                    BitConverter.DoubleToInt64Bits(actual.TriangleWorstPoint[tid][k] / frame.Scale));
        }

        // A valley z = |y| (four triangles, x in [-4, 4]).
        static DMesh3 Valley()
        {
            var mesh = new DMesh3();
            int a = mesh.AppendVertex(new Vector3d(-4, -4, 4)), b = mesh.AppendVertex(new Vector3d(4, -4, 4));
            int c = mesh.AppendVertex(new Vector3d(-4, 0, 0)), d = mesh.AppendVertex(new Vector3d(4, 0, 0));
            int e = mesh.AppendVertex(new Vector3d(-4, 4, 4)), f = mesh.AppendVertex(new Vector3d(4, 4, 4));
            mesh.AppendTriangle(a, c, b); mesh.AppendTriangle(b, c, d);
            mesh.AppendTriangle(c, e, d); mesh.AppendTriangle(d, e, f);
            return mesh;
        }

        // A horizontal triangle at z = 2 over the valley: the distance is largest over the valley floor, y = 0, where the
        // triangle's edges cross it. The maximum sqrt(2) is inside the triangle, not at a corner (the corners are at
        // 1 / sqrt(2)), so the corner values cannot give it.
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void TriangleBounds_FindAMaximumInsideATriangleInEveryFrame(string frameName)
        {
            DMesh3 reference = Valley();
            DMesh3 source = Triangle(new Vector3d(-1, -1, 2), new Vector3d(1, -1, 2), new Vector3d(0, 1, 2));
            Similarity frame = Similarity.ByName(frameName);
            // distances are at least 0.7, so the plain Resolution applies; 32 covers the roundings as above
            double tolerance = 32 * frame.Resolution(reference.CachedBounds.DiagonalLength);
            double max = Math.Sqrt(2);
            // 1e-3 explicit, and 0: the relative default, 1e-4 times the diagonal of both meshes
            foreach (double certified in new[] { 1e-3, 0 }) {
                var baseline = new MeshDeviation(source, reference) { ComputeTriangleBounds = true, CertifiedTolerance = certified };
                var actual = new MeshDeviation(Invariance.Transformed(source, frame), Invariance.Transformed(reference, frame)) {
                    ComputeTriangleBounds = true, CertifiedTolerance = frame.ApplyLength(certified)
                };
                Assert.True(baseline.Compute());
                Assert.True(actual.Compute());
                Assert.Equal(0, actual.TriangleBoundsUnconverged);
                AxisAlignedBox3d box = source.CachedBounds;
                box.Contain(reference.CachedBounds);
                double bound = certified > 0 ? certified : 1e-4 * box.DiagonalLength;
                double lower = actual.TriangleDeviationLower[0] / frame.Scale, upper = actual.TriangleDeviationUpper[0] / frame.Scale;
                Assert.InRange(lower, max - bound - tolerance, max + tolerance);
                Assert.InRange(upper, max - tolerance, max + bound + tolerance);
                Assert.InRange(upper - lower, 0, bound + tolerance);
                // the lower bound is attained at the worst point: on the valley floor at height 2, within the triangle's span in x
                Vector3d worst = frame.Inverse(actual.TriangleWorstPoint[0]);
                Assert.InRange(Math.Abs(worst.y), 0, bound + tolerance);
                Assert.InRange(worst.z, 2 - bound - tolerance, 2 + tolerance);
                Assert.InRange(worst.x, -0.5 - tolerance, 0.5 + tolerance);
                if (frame.IsExact)
                    AssertBitwiseTriangle(baseline, actual, frame, 0);
            }
        }

        // The default CertifiedTolerance (0) is 1e-4 times the diagonal of both meshes, not 1e-4 in absolute units: the
        // result equals the one with that tolerance given explicitly, bit for bit, and differs from the absolute 1e-4
        // (the diagonal is 11.7, so the relative default stops earlier, at a wider interval).
        [Fact]
        public void DefaultCertifiedTolerance_IsRelativeToTheDiagonalOfTheMeshes()
        {
            DMesh3 reference = Valley();
            DMesh3 source = Triangle(new Vector3d(-1, -1.3, 2), new Vector3d(1.7, -0.8, 2.1), new Vector3d(0.2, 1.1, 1.9));
            AxisAlignedBox3d box = source.CachedBounds;
            box.Contain(reference.CachedBounds);
            MeshDeviation Run(double tolerance)
            {
                var m = new MeshDeviation(source, reference) { ComputeTriangleBounds = true, CertifiedTolerance = tolerance };
                Assert.True(m.Compute());
                return m;
            }
            MeshDeviation byDefault = Run(0), relative = Run(1e-4 * box.DiagonalLength), absolute = Run(1e-4);
            Assert.Equal(BitConverter.DoubleToInt64Bits(relative.TriangleDeviationLower[0]), BitConverter.DoubleToInt64Bits(byDefault.TriangleDeviationLower[0]));
            Assert.Equal(BitConverter.DoubleToInt64Bits(relative.TriangleDeviationUpper[0]), BitConverter.DoubleToInt64Bits(byDefault.TriangleDeviationUpper[0]));
            Assert.True(byDefault.TriangleDeviationUpper[0] - byDefault.TriangleDeviationLower[0] > absolute.TriangleDeviationUpper[0] - absolute.TriangleDeviationLower[0]);
            Assert.InRange(byDefault.TriangleDeviationUpper[0] - byDefault.TriangleDeviationLower[0], 0, 1e-4 * box.DiagonalLength);
        }
    }
}
