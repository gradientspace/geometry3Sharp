using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The claims of docs/guides/geodesics-and-uv.md that the contract audit (#1786 section 3) found without a test, or only partly
    /// pinned; each test names its claim. The mapping is in docs/qa/guide-claims.md.
    /// </summary>
    public class GuideGeodesicsClaimsTests
    {
        static DMesh3 Sphere(int n = 8) => new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = n }.Generate().MakeDMesh();

        // Guide claim: geodesics-and-uv#distances (the namespaces the guide names: the polyhedral geodesics are in g3, the intrinsic and
        // heat ones in gs, the UV classes in g3)
        [Fact]
        public void Guide_Namespaces()
        {
            foreach (Type t in new[] { typeof(MeshGeodesicDistance), typeof(VectorHeatMethod), typeof(IntrinsicTriangulation), typeof(IntrinsicCommonSubdivision),
                typeof(IntrinsicRefinementResult), typeof(MeshGeodesicPath), typeof(MeshGeodesicBezier) })
                Assert.Equal("gs", t.Namespace);
            foreach (Type t in new[] { typeof(PolyhedralGeodesicDistance), typeof(PolyhedralGeodesicPath), typeof(UVAtlasGenerator), typeof(MeshDiscCut),
                typeof(MeshChartSegmentation), typeof(ConeFlattening), typeof(UVOverlap), typeof(UVPacker), typeof(BoundaryFirstFlattening),
                typeof(LSCMParameterization), typeof(SpectralConformalParameterization), typeof(ARAPParameterization), typeof(SLIMParameterization),
                typeof(TutteEmbedding), typeof(FoldoverFreeParameterization) })
                Assert.Equal("g3", t.Namespace);
        }

        // Guide claim: geodesics-and-uv#distances (MeshGeodesicDistance: the heat method on the intrinsic Delaunay mesh by default, with the
        // obtuse boundary edges split; the refinement opt-in)
        [Fact]
        public void Guide_MeshGeodesicDistance_Defaults()
        {
            var g = new MeshGeodesicDistance(Sphere());
            Assert.True(g.IntrinsicDelaunay);
            Assert.True(g.SplitObtuseBoundaryEdges);
            Assert.False(g.IntrinsicRefine);
        }

        // Guide claim: geodesics-and-uv#foldover (FoldoverFreeParameterization options: MaxIterations 200, InitialEpsilon 1, MinimumEpsilon
        // 1e-12, EnergyDecreaseTolerance 1e-3)
        [Fact]
        public void Guide_FoldoverFree_Defaults()
        {
            DMesh3 m = Sphere();
            var uv = new Vector2d[m.MaxVertexID];
            var f = new FoldoverFreeParameterization(m, uv);
            Assert.Equal(200, f.MaxIterations);
            Assert.Equal(1.0, f.InitialEpsilon);
            Assert.Equal(1e-12, f.MinimumEpsilon);
            Assert.Equal(1e-3, f.EnergyDecreaseTolerance);
        }

        // Guide claim: geodesics-and-uv#atlas (DistortionLimitExceeded, with Compute() false, when a chart over the limits cannot be split,
        // eg a SingleChart sphere; AtlasMesh is still set and overlap-free; the UVs packed into [0, 1]^2 with Pack, the default)
        [Fact]
        public void Guide_Atlas_DistortionLimitExceeded_StillGivesAnOverlapFreePackedAtlas()
        {
            var atlas = new UVAtlasGenerator(Sphere()) { Method = UVAtlasGenerator.Methods.SingleChart };
            Assert.True(atlas.Pack);
            Assert.False(atlas.Compute());
            Assert.Equal(UVAtlasStatus.DistortionLimitExceeded, atlas.Status);
            Assert.False(string.IsNullOrEmpty(atlas.Error));
            DMesh3 a = atlas.AtlasMesh;
            Assert.NotNull(a);
            Assert.Equal(1, atlas.ChartCount);
            UVOverlap o = UVOverlap.Compute(a);
            Assert.Equal(0, o.OverlappingPairs);
            Assert.Equal(0, o.InvertedTriangles);
            foreach (int v in a.VertexIndices()) {
                Vector2f t = a.GetVertexUV(v);
                Assert.True(t.x >= 0 && t.x <= 1 && t.y >= 0 && t.y <= 1, $"uv {t}");
            }
        }

        // Guide claim: geodesics-and-uv#parameterisation (BoundaryFirstFlattening's boundary modes: minimal area distortion, disk, target
        // scale factors, target angles; ParameterizationResult has Status, UV and Distortion, a ParameterizationDistortion)
        [Fact]
        public void Guide_BoundaryModes_AndTheResultFields()
        {
            Assert.Equal(new[] { "MinimalAreaDistortion", "Disk", "TargetScaleFactors", "TargetAngles" }, Enum.GetNames(typeof(BoundaryFirstFlattening.BoundaryModes)));
            Assert.Equal(typeof(ParameterizationDistortion), typeof(ParameterizationResult).GetField("Distortion").FieldType);
            Assert.NotNull(typeof(ParameterizationResult).GetField("Status"));
            Assert.NotNull(typeof(ParameterizationResult).GetField("UV"));
        }
    }
}
