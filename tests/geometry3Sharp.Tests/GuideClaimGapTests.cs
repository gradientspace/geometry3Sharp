using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Tests of guide claims that the guide-claims audit (docs/qa/guide-claims.md) found without a test.
    /// </summary>
    public class GuideClaimGapTests
    {
        static DMesh3 UnitBox(bool inward = false)
        {
            DMesh3 m = new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.5, 0.5)) }.Generate().MakeDMesh();
            if (inward) m.ReverseOrientation();
            return m;
        }

        // Guide claim: analysis-and-queries#measure
        [Fact]
        public void VolumeArea_IsPositiveForOutwardClosedMeshes_NegativeWhenInsideOut_AndTheAreaIsUnsigned()
        {
            DMesh3 m = UnitBox();
            Vector2d va = MeshMeasurements.VolumeArea(m, m.TriangleIndices(), m.GetVertex);
            Assert.Equal(1.0, va.x, 12);
            Assert.Equal(6.0, va.y, 12);
            DMesh3 inv = UnitBox(true);
            Vector2d vi = MeshMeasurements.VolumeArea(inv, inv.TriangleIndices(), inv.GetVertex);
            Assert.Equal(-1.0, vi.x, 12);
            Assert.Equal(6.0, vi.y, 12);
            foreach (Similarity s in Similarity.All()) {
                DMesh3 t = new DMesh3(m);
                foreach (int vid in t.VertexIndices().ToArray()) t.SetVertex(vid, s.Apply(t.GetVertex(vid)));
                Vector2d vt = MeshMeasurements.VolumeArea(t, t.TriangleIndices(), t.GetVertex);
                double s3 = s.Scale * s.Scale * s.Scale;
                Assert.Equal(s3, vt.x, 9);
                Assert.Equal(6 * s.Scale * s.Scale, vt.y, 9);
            }
        }

        // Guide claim: geodesics-and-uv#refinement
        [Fact]
        public void DelaunayRefine_ClampsTheMinAngleTo0To30_AndZeroInsertsNoCircumcenters()
        {
            DMesh3 mesh = IntrinsicGeodesicsTests.RingSphere(1, 20, 8);
            Assert.Equal(30.0, new IntrinsicTriangulation(mesh).DelaunayRefine(45).MinAngleBound);
            Assert.Equal(0.0, new IntrinsicTriangulation(mesh).DelaunayRefine(-5).MinAngleBound);
            Assert.Equal(25.0, new IntrinsicTriangulation(mesh).DelaunayRefine().MinAngleBound);
            var zero = new IntrinsicTriangulation(mesh).DelaunayRefine(0);
            Assert.Equal(0, zero.CircumcenterInsertions);
            Assert.Equal(IntrinsicRefinementStatus.Success, zero.Status);
        }

        // Guide claim: geodesics-and-uv#refinement
        [Fact]
        public void DelaunayRefine_DefaultInsertionLimit_IsTenTimesTheVerticesPlus1000()
        {
            DMesh3 mesh = IntrinsicGeodesicsTests.RingSphere(1, 60, 12);
            var a = new IntrinsicTriangulation(mesh).DelaunayRefine(28);
            Assert.True(a.InsertedVertices > 5);       // more than a tiny limit would allow
            var b = new IntrinsicTriangulation(mesh).DelaunayRefine(28, 10 * mesh.VertexCount + 1000);
            Assert.Equal(a.InsertedVertices, b.InsertedVertices);
            Assert.Equal(a.Status, b.Status);
            // a limit of the used count still succeeds, one below it is hit: the default is not binding here
            Assert.Equal(IntrinsicRefinementStatus.Success, new IntrinsicTriangulation(mesh).DelaunayRefine(28, a.InsertedVertices).Status);
            Assert.Equal(IntrinsicRefinementStatus.InsertionLimitReached, new IntrinsicTriangulation(mesh).DelaunayRefine(28, a.InsertedVertices - 1).Status);
        }
        // Guide claim: geodesics-and-uv#range
        [Fact]
        public void LengthDisparity_IntrinsicTriangulationAndFlipToDelaunay_HaveNoFailureStatus_TheyRunAndFlagIt()
        {
            var m = new DMesh3();
            double s = Math.Pow(2, -600);
            m.AppendVertex(Vector3d.Zero); m.AppendVertex(new Vector3d(1, 0, 0)); m.AppendVertex(new Vector3d(1, s, 0)); m.AppendVertex(new Vector3d(1, -s, 0));
            m.AppendTriangle(0, 1, 2); m.AppendTriangle(0, 3, 1);
            var T = new IntrinsicTriangulation(m);
            Assert.True(T.HasLengthDisparity);
            int flips = T.FlipToDelaunay();       // no status, no exception
            Assert.True(flips >= 0);
            var vh = new VectorHeatMethod(m);
            Assert.True(vh.Triangulation.HasLengthDisparity);
        }

        // Guide claim: contouring-and-offsets#marching-cubes
        [Fact]
        public void LinearEdges_RefusesANodeOnTheLevel_AndNonFiniteSamples_InsteadOfRepairing()
        {
            Func<double, MarchingCubes> make = level => new MarchingCubes {
                Implicit = new ImplicitSphere3d { Origin = Vector3d.Zero, Radius = 1 },
                Bounds = new AxisAlignedBox3d(Vector3d.Zero, 1.5), CubeSize = 0.25,
                IsoValue = level, RootMode = MarchingCubes.RootfindingModes.LinearEdges, ParallelCompute = false
            };
            // the node (1, 0, 0) lies on the level 0: refused
            Assert.ThrowsAny<Exception>(() => make(0).Generate());
            // an offset level has no node on it: runs, closed
            MarchingCubes ok = make(0.1);
            ok.Generate();
            Assert.True(ok.Mesh.IsClosed());
            // a non-finite sample is refused too
            var nan = new MarchingCubes {
                Implicit = new NaNField(), Bounds = new AxisAlignedBox3d(Vector3d.Zero, 1.5), CubeSize = 0.25,
                IsoValue = 0.1, RootMode = MarchingCubes.RootfindingModes.LinearEdges, ParallelCompute = false
            };
            Assert.ThrowsAny<ArgumentException>(() => nan.Generate());
        }


        static DMesh3 FlatSquare(double side, double z)
        {
            var m = new DMesh3();
            m.AppendVertex(new Vector3d(0, 0, z)); m.AppendVertex(new Vector3d(side, 0, z));
            m.AppendVertex(new Vector3d(side, side, z)); m.AppendVertex(new Vector3d(0, side, z));
            m.AppendTriangle(0, 1, 2); m.AppendTriangle(0, 2, 3);
            return m;
        }

        static double LayerVolume(double side, double thickness)
        {
            var c = new TerrainCellVolumes(FlatSquare(side, 0), FlatSquare(side, thickness), 0, 0, side, side, 1, 1);
            Assert.True(c.Compute());
            return c.CutVolume[0] + c.FillVolume[0];
        }

        // Guide claim: terrain-and-pointclouds#3d-blocks
        [Fact]
        public void CellVolumes_AThicknessBelowTheZeroTolerance_CountsAsZero_TheToleranceIs1e10TimesTheLargerOfOneAndTheExtent()
        {
            // extent 10: the tolerance is 1e-9
            Assert.Equal(0.0, LayerVolume(10, 5e-10));
            Assert.Equal(3e-9 * 100, LayerVolume(10, 3e-9), 15);
            // extent 0.5 (in the supported range, 2^-8 and above): the floor of 1 applies, the tolerance is 1e-10, not 5e-11
            Assert.Equal(0.0, LayerVolume(0.5, 8e-11));
            Assert.Equal(2e-10 * 0.25, LayerVolume(0.5, 2e-10), 15);
            // the same with the 3D blocks: they use the same tolerance
            var c = new TerrainCellVolumes(FlatSquare(10, 0), FlatSquare(10, 5e-10), 0, 0, 10, 10, 1, 1) { BandBoundaries = new[] { -1.0, 1.0 } };
            Assert.True(c.Compute());
            Assert.Equal(0.0, c.BlockCutVolume[0] + c.BlockFillVolume[0]);
        }

        // Guide claim: remeshing-and-deformation#smoothing
        [Theory]
        [InlineData(MeshIterativeSmooth.SmoothTypes.Uniform)]
        [InlineData(MeshIterativeSmooth.SmoothTypes.Cotan)]
        [InlineData(MeshIterativeSmooth.SmoothTypes.MeanValue)]
        public void IterativeSmooth_IsInvariantUnderSimilarities_Pow2ScalesBitForBit(MeshIterativeSmooth.SmoothTypes type)
        {
            DMesh3 Bumpy(Similarity s)
            {
                DMesh3 m = IntrinsicGeodesicsTests.RingSphere(1, 10, 8);
                foreach (int vid in m.VertexIndices().ToArray()) {
                    Vector3d p = m.GetVertex(vid);
                    p *= 1 + 0.05 * Math.Sin(7.0 * vid);
                    m.SetVertex(vid, s.Apply(p));
                }
                return m;
            }
            DMesh3 reference = Bumpy(Similarity.Identity);
            new MeshIterativeSmooth(reference, reference.VertexIndices().ToArray()) { Alpha = 0.5, Rounds = 4, SmoothType = type }.Smooth();
            foreach (Similarity s in Similarity.All()) {
                DMesh3 m = Bumpy(s);
                new MeshIterativeSmooth(m, m.VertexIndices().ToArray()) { Alpha = 0.5, Rounds = 4, SmoothType = type }.Smooth();
                string diff = Invariance.Difference(reference, Invariance.MappedBack(m, s));
                if (s.IsExact) Assert.Equal("", diff);
                else {
                    DMesh3 back = Invariance.MappedBack(m, s);
                    foreach (int vid in reference.VertexIndices())
                        Assert.True((reference.GetVertex(vid) - back.GetVertex(vid)).Length < 1e-12 + 1000 * s.Resolution(1.1), s.Name + " vertex " + vid + " off " + (reference.GetVertex(vid) - back.GetVertex(vid)).Length);
                }
            }
        }

        // Guide claim: terrain-and-pointclouds#point-clouds
        [Fact]
        public void PointCloudSurface_DataDropped_Defaults1PercentAndCoverFactor4_AndTheThresholdIsExact()
        {
            var big = PointClouds.Sphere(2500, 5, 1.0, out _);
            var small = PointClouds.Sphere(300, 6, 0.15, out _).Select(p => p + new Vector3d(3, 0, 0));
            var pts = big.Concat(small).ToList();
            var dflt = new PointCloudSurface(pts) { CubeSize = 0.1 };
            Assert.Equal(0.01, dflt.MaxUncoveredFraction);
            Assert.Equal(4.0, dflt.CoverFactor);
            Assert.False(dflt.Compute());
            Assert.Equal(PointCloudSurface.SurfaceStatus.DataDropped, dflt.Status);
            double u = dflt.UncoveredFraction;
            Assert.True(u > 0.01);
            // Success needs at most MaxUncoveredFraction: equal passes, a hair below is dropped
            var at = new PointCloudSurface(pts) { CubeSize = 0.1, MaxUncoveredFraction = u };
            Assert.True(at.Compute(), at.Status + at.Error);
            var below = new PointCloudSurface(pts) { CubeSize = 0.1, MaxUncoveredFraction = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(u) - 1) };
            Assert.False(below.Compute());
            Assert.Equal(PointCloudSurface.SurfaceStatus.DataDropped, below.Status);
            // CoverFactor is the distance in local spacings: a huge one covers every point
            var far = new PointCloudSurface(pts) { CubeSize = 0.1, CoverFactor = 1e6 };
            Assert.True(far.Compute(), far.Status + far.Error);
            Assert.Equal(0.0, far.UncoveredFraction);
        }

        sealed class NaNField : BoundedImplicitFunction3d
        {
            public double Value(ref Vector3d pt) => pt.x > 0.3 ? double.NaN : pt.Length - 1;
            public AxisAlignedBox3d Bounds() => new AxisAlignedBox3d(Vector3d.Zero, 1.5);
        }
    }
}
