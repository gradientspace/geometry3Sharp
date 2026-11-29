using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1814: the upper bounds of MeshDeviation (HausdorffUpperBound, TriangleDeviationUpper) are certified: never below the
    /// exact distance of a corner (the oracle of HausdorffCertifiedUpperTests).
    /// </summary>
    public class MeshDeviationUpperBoundTests
    {
        static DMesh3 Tri(Vector3d a, Vector3d b, Vector3d c)
        {
            var m = new DMesh3();
            m.AppendTriangle(m.AppendVertex(a), m.AppendVertex(b), m.AppendVertex(c));
            return m;
        }

        static DMesh3 Source() => Tri(
            new Vector3d(0.478203257558291, 1.3356114607780178, 1.3381487724764287),
            new Vector3d(0.48932930387458223, 1.3499461409247113, 1.3521346891198256),
            new Vector3d(0.478475545610783, 1.355448982707236, 1.3542748045737525));

        static DMesh3 Reference() => Tri(
            new Vector3d(0.30722824219019534, 0.8230284302602654, 0.8864695405990209),
            new Vector3d(0.8635305580047568, 1.539762437594944, 1.5857653727688665),
            new Vector3d(0.32084264481479424, 1.8149045267211759, 1.6927711454652115));

        static MeshDeviation Run(DMesh3 source, DMesh3 reference)
        {
            var dev = new MeshDeviation(source, reference) {
                Sign = MeshDeviation.Signs.Unsigned, ComputeCertifiedBound = true, ComputeTriangleBounds = true
            };
            Assert.True(dev.Compute());
            return dev;
        }

        static void AssertBoundsHold(DMesh3 source, DMesh3 reference, MeshDeviation dev)
        {
            foreach (int v in source.VertexIndices()) {
                Vector3d p = source.GetVertex(v);
                Assert.True(CertifiedPointMeshDistance.AtLeastDistance(reference, p, dev.HausdorffUpperBound), "global bound below a corner distance");
                foreach (int tid in source.VtxTrianglesItr(v))
                    Assert.True(CertifiedPointMeshDistance.AtLeastDistance(reference, p, dev.TriangleDeviationUpper[tid]), "triangle bound below a corner distance");
            }
        }

        [Fact]
        public void Bounds_AreNotBelowTheDistanceOfACorner()
        {
            DMesh3 source = Source(), reference = Reference();
            MeshDeviation dev = Run(source, reference);
            AssertBoundsHold(source, reference, dev);
            var h = new MeshHausdorffDistance(source, reference) { Symmetric = false, CertifiedUpper = true };
            Assert.True(h.Compute());
            Assert.True(dev.HausdorffUpperBound >= h.UpperBound || dev.HausdorffUpperBound >= h.LowerBound);
            Assert.True(dev.TriangleDeviationUpper[0] >= h.LowerBound);
        }

        [Fact]
        public void Bounds_UnderEverySimilarity_HoldAndScaleBitForBitInThePowerOfTwoFrames()
        {
            MeshDeviation expected = Run(Source(), Reference());
            foreach (Similarity sim in Similarity.All()) {
                DMesh3 source = Invariance.Transformed(Source(), sim), reference = Invariance.Transformed(Reference(), sim);
                MeshDeviation dev = Run(source, reference);
                AssertBoundsHold(source, reference, dev);
                if (sim.IsExact) {
                    Assert.Equal(expected.HausdorffUpperBound * sim.Scale, dev.HausdorffUpperBound);
                    Assert.Equal(expected.TriangleDeviationUpper[0] * sim.Scale, dev.TriangleDeviationUpper[0]);
                }
            }
        }

        [Fact]
        public void Compute_Twice_GivesTheSameBounds()
        {
            var dev = new MeshDeviation(Source(), Reference()) { Sign = MeshDeviation.Signs.Unsigned, ComputeCertifiedBound = true, ComputeTriangleBounds = true };
            Assert.True(dev.Compute());
            double h = dev.HausdorffUpperBound, t = dev.TriangleDeviationUpper[0];
            Assert.True(dev.Compute());
            Assert.Equal(h, dev.HausdorffUpperBound);
            Assert.Equal(t, dev.TriangleDeviationUpper[0]);
        }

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

        static void TranslationCase(out DMesh3 reference, out DMesh3 source, out Vector3d p)
        {
            // far from the origin (the reference's center is translated away): coordinates not within a factor of 2 of the center round in the
            // translation; the two reference planes y = 0.1 and 1.1 translate to the same value, the source corner y is the next double above 0.1
            double X = 1e6, s = 1e-6;
            reference = new DMesh3();
            reference.AppendTriangle(reference.AppendVertex(new Vector3d(X, 0.1, 0)), reference.AppendVertex(new Vector3d(X + s, 0.1, 0)), reference.AppendVertex(new Vector3d(X, 0.1, s)));
            reference.AppendTriangle(reference.AppendVertex(new Vector3d(X, 1.1, 0)), reference.AppendVertex(new Vector3d(X + s, 1.1, 0)), reference.AppendVertex(new Vector3d(X, 1.1, s)));
            double y1 = System.BitConverter.Int64BitsToDouble(System.BitConverter.DoubleToInt64Bits(0.1) + 1);
            source = new DMesh3();
            p = new Vector3d(X + 1e-7, y1, 1e-7);
            source.AppendTriangle(source.AppendVertex(p), source.AppendVertex(new Vector3d(X + 3e-7, y1, 1e-7)), source.AppendVertex(new Vector3d(X + 1e-7, y1, 3e-7)));
        }

        [Fact]
        public void Bounds_FarFromTheOrigin_IncludeTheRoundingOfTheTranslation()
        {
            DMesh3 reference, source; Vector3d p;
            TranslationCase(out reference, out source, out p);
            var dev = new MeshDeviation(source, reference) { Sign = MeshDeviation.Signs.Unsigned, ComputeCertifiedBound = true, ComputeTriangleBounds = true };
            Assert.True(dev.Compute());
            Assert.True(CertifiedPointMeshDistance.AtLeastDistance(reference, p, dev.HausdorffUpperBound), "global bound " + dev.HausdorffUpperBound.ToString("R"));
            Assert.True(CertifiedPointMeshDistance.AtLeastDistance(reference, p, dev.TriangleDeviationUpper[0]), "triangle bound " + dev.TriangleDeviationUpper[0].ToString("R"));
            // the lower bound is never above the exact distance of the worst point either
            Assert.True(dev.HausdorffLowerBound <= dev.HausdorffUpperBound);
        }

        [Fact]
        public void Bounds_FarFromTheOrigin_UnderEverySimilarity_Hold()
        {
            foreach (Similarity sim in Similarity.All()) {
                DMesh3 reference, source; Vector3d p;
                TranslationCase(out reference, out source, out p);
                DMesh3 r = Invariance.Transformed(reference, sim), sc = Invariance.Transformed(source, sim);
                var dev = new MeshDeviation(sc, r) { Sign = MeshDeviation.Signs.Unsigned, ComputeCertifiedBound = true, ComputeTriangleBounds = true };
                Assert.True(dev.Compute());
                foreach (int v in sc.VertexIndices()) {
                    Assert.True(CertifiedPointMeshDistance.AtLeastDistance(r, sc.GetVertex(v), dev.HausdorffUpperBound), sim.Name + ": global bound");
                    Assert.True(CertifiedPointMeshDistance.AtLeastDistance(r, sc.GetVertex(v), dev.TriangleDeviationUpper[0]), sim.Name + ": triangle bound");
                }
            }
        }

        /// <summary>
        /// The triangle bound alone (no global cap): a flat square reference, a triangle 1 above it; the largest distance is 1 at every point, so
        /// the interval must close (hi - lo tiny) and hold. A certified cascade that took the cheap bound u1 / u2 even where it is
        /// far from the cascade's value would leave the pieces too wide to converge within the tolerance.
        /// </summary>
        [Fact]
        public void TriangleBounds_OnAFlatReference_CloseWithoutTheGlobalCap()
        {
            var reference = new DMesh3();
            int a = reference.AppendVertex(new Vector3d(-2, -2, 0)), b = reference.AppendVertex(new Vector3d(2, -2, 0)),
                c = reference.AppendVertex(new Vector3d(2, 2, 0)), d = reference.AppendVertex(new Vector3d(-2, 2, 0));
            reference.AppendTriangle(a, b, c); reference.AppendTriangle(a, c, d);
            var source = new DMesh3();
            Vector3d p0 = new Vector3d(0.5, -0.5, 1);
            source.AppendTriangle(source.AppendVertex(p0), source.AppendVertex(new Vector3d(-0.25, 0.5, 1)), source.AppendVertex(new Vector3d(-0.6, -0.4, 1)));
            var dev = new MeshDeviation(source, reference) { Sign = MeshDeviation.Signs.Unsigned, ComputeTriangleBounds = true };
            Assert.True(dev.Compute());
            Assert.Equal(0, dev.TriangleBoundsUnconverged);
            Assert.True(dev.TriangleDeviationUpper[0] - dev.TriangleDeviationLower[0] < 1e-12,
                $"hi {dev.TriangleDeviationUpper[0]:R} lo {dev.TriangleDeviationLower[0]:R}");
            Assert.True(CertifiedPointMeshDistance.AtLeastDistance(reference, p0, dev.TriangleDeviationUpper[0]));
        }

        static double Ulps(double x, int n)
        {
            long bits = System.BitConverter.DoubleToInt64Bits(x);
            // (x != 0: the sign-magnitude order of the bits moves away from 0 with +bits for a positive x, towards it for a negative one)
            return System.BitConverter.Int64BitsToDouble(bits + (x > 0 ? n : -n));
        }

        /// <summary>
        /// The two terms of the translation's rounding (the vertices of Mesh: e, the reference: rho) are each needed: a bumpy sphere
        /// translated by (0, 1123.456789, 0) as reference, the same mesh with every coordinate moved by -3..3 ulps as source (distances of
        /// 1e-13 and below, the size of the rounding); the bounds must hold for every vertex against the exact oracle. Kills "rho dropped"
        /// and "e dropped" (each alone) in MeshDeviation.
        /// </summary>
        [Fact]
        public void Bounds_OfAMeshAFewUlpsFromTheTranslatedReference_Hold()
        {
            DMesh3 reference = new Sphere3Generator_NormalizedCube { EdgeVertices = 6, Radius = 1 }.Generate().MakeDMesh();
            foreach (int v in reference.VertexIndices().ToList()) {
                Vector3d p = reference.GetVertex(v);
                reference.SetVertex(v, p * (1 + 0.3 * Math.Sin(5 * p.x) * Math.Cos(4 * p.y) * Math.Sin(3 * p.z + 1)) + new Vector3d(0, 1.123456789e3, 0));
            }
            var rnd = new Random(7);
            var source = new DMesh3(reference);
            foreach (int v in source.VertexIndices().ToList()) {
                Vector3d p = source.GetVertex(v);
                source.SetVertex(v, new Vector3d(Ulps(p.x, rnd.Next(-3, 4)), Ulps(p.y, rnd.Next(-3, 4)), Ulps(p.z, rnd.Next(-3, 4))));
            }
            MeshDeviation dev = Run(source, reference);
            AssertBoundsHold(source, reference, dev);
        }
    }
}
