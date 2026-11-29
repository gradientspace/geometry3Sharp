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
    }
}
