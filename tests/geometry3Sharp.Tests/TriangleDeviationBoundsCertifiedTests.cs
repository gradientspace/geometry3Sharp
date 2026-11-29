using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> TriangleDeviationBounds.MaxDistanceCertified (#1814): the certified bound of one triangle, white-box (a new internal member) </summary>
    public class TriangleDeviationBoundsCertifiedTests
    {
        // the corner bounds as MeshDeviation computes them: certified upper bound of the distance to the nearest triangle
        static double CornerUpper(DMeshAABBTree3 tree, Vector3d p, out double d, out int tid)
        {
            tid = tree.FindNearestTriangleByClosestPoint(p, out d);
            DistPoint3Triangle3 q = MeshQueries.TriangleDistance(tree.Mesh, tid, p);
            return CertifiedTriangleBounds.PointTriangleUpper(p, q.Triangle.V0, q.Triangle.V1, q.Triangle.V2, q.TriangleBaryCoords.y, q.TriangleBaryCoords.z);
        }

        /// <summary>
        /// (Tightness, not soundness: a bound without the term would still be an upper bound of the rounded pieces, only not of the exact
        /// triangle by the last bits, which no black-box oracle resolves; the test pins that the allowance is in the bound.)
        /// The rounding allowance of the subdivision points (off, HausdorffRounding.Midpoint / MidOff) is part of the piece bounds: a
        /// triangle far from the origin, whose midpoints are not representable, gets an upper bound above its computed maximum by the
        /// rounding (about an ulp of the coordinates), not just by the last bits of a distance; without the term the bound would be
        /// that of the rounded pieces only (#738 for MeshHausdorffDistance). Near the origin (exact midpoints) the margin is the last bits only.
        /// </summary>
        [Theory]
        [InlineData(1e9, true)]
        [InlineData(0.0, false)]
        public void MaxDistanceCertified_RoundedSubdivisionPoints_WidenTheBoundByTheRounding(double far, bool rounded)
        {
            // reference: the plane z = 0 (two big triangles); source: a tilted triangle 1..2 above it, midpoints of its corners not representable at 1e9
            var reference = new DMesh3();
            double r = 1e4;
            int a0 = reference.AppendVertex(new Vector3d(far - r, far - r, 0)), a1 = reference.AppendVertex(new Vector3d(far + r, far - r, 0)),
                a2 = reference.AppendVertex(new Vector3d(far + r, far + r, 0)), a3 = reference.AppendVertex(new Vector3d(far - r, far + r, 0));
            reference.AppendTriangle(a0, a1, a2); reference.AppendTriangle(a0, a2, a3);
            var tree = new DMeshAABBTree3(reference, true);
            Vector3d p0 = new Vector3d(far + 0.1234567, far + 0.7654321, 1), p1 = new Vector3d(far + 1.3333333, far + 0.1111111, 1.5), p2 = new Vector3d(far + 0.6666667, far + 1.9999999, 2);
            double d0, d1, d2; int n0, n1, n2;
            double u0 = CornerUpper(tree, p0, out d0, out n0), u1 = CornerUpper(tree, p1, out d1, out n1), u2 = CornerUpper(tree, p2, out d2, out n2);
            var bounds = new TriangleDeviationBounds(reference) { Certified = true, PointDistance = true };
            double lower, upper; Vector3d worst;
            bounds.MaxDistanceCertified(tree, p0, p1, p2, d0, d1, d2, u0, u1, u2, n0, n1, n2, 1e-13, 1000, out lower, out upper, out worst);
            // never below the exact distance of a corner, and the largest corner is the maximum (the distance is the height)
            Assert.True(CertifiedPointMeshDistance.AtLeastDistance(reference, p2, upper));
            Assert.True(upper >= lower);
            if (rounded)
                Assert.True(upper - lower > 1e-9, $"upper {upper:R} lower {lower:R}: the rounding of the subdivision points is not in the bound");
            else
                Assert.True(upper - lower < 1e-9, $"upper {upper:R} lower {lower:R}");
        }
    }
}
