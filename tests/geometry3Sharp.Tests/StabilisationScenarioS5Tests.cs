using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stabilisation scenario S5 (#1786): parameterisation and attribute transfer on a remeshed and decimated mesh. Each step's
    /// output is the next step's input, and each step's contract (docs/guides/geodesics-and-uv.md) is checked on it:
    /// open patch: height field, then Remesher (boundary fixed), then Reducer (boundary fixed), then every single-chart parameterizer,
    /// then UVOverlap, then MeshAttributeTransfer onto a re-remeshed copy;
    /// closed surface: bumpy sphere, then Remesher, then Reducer, then UVAtlasGenerator (every method), then MeshDiscCut and BFF.
    /// </summary>
    public class StabilisationScenarioS5Tests
    {
        static double Bump(double x, double y) => 0.15 * Math.Sin(3 * x) * Math.Cos(2 * y);

        // the remeshed patch (about 6900 triangles) and its decimation to `triangles`, both open discs with the grid's boundary
        static DMesh3 RemeshedPatch()
        {
            DMesh3 m = ScenarioInputs.HeightGridMesh(40, 2.0, Bump);
            ScenarioInputs.Remesh(m, 0.04, 10, fixBoundary: true);
            return new DMesh3(m, true);
        }

        static readonly (string name, Func<DMesh3, ParameterizationResult> run)[] Parameterizers = {
            ("LSCM", d => new LSCMParameterization(d).Compute()),
            ("BFF", d => new BoundaryFirstFlattening(d).Compute()),
            ("SLIM", d => new SLIMParameterization(d).Compute()),
            ("ARAP", d => new ARAPParameterization(d).Compute()),
            ("Spectral", d => new SpectralConformalParameterization(d).Compute()),
            ("Tutte", d => new TutteEmbedding(d).Compute()),
        };

        static void AssertParameterization(string what, DMesh3 disc, ParameterizationResult r)
        {
            Assert.True(r.Succeeded, $"{what}: {r.Status} {r.Error}");
            foreach (int v in disc.VertexIndices())
                Assert.True(ScenarioInputs.IsFinite(r.UV[v].x) && ScenarioInputs.IsFinite(r.UV[v].y), $"{what}: UV of {v}");
            Assert.Equal(0, r.Distortion.FlippedTriangles);
            Assert.Equal(0, r.Distortion.DegenerateUVTriangles);
            // the decimated patch is a gentle bump: every method stays injective on it (SLIM and Tutte guarantee it)
            Assert.True(UVOverlap.Compute(disc, r.UV).IsInjective, $"{what}: not injective");
        }

        [Theory]
        [InlineData(600)]
        [InlineData(160)]   // aggressive: slivers of the Reducer
        public void OpenPatch_RemeshDecimate_EveryParameterizerSucceeds(int triangles)
        {
            DMesh3 patch = RemeshedPatch();
            Assert.True(ScenarioInputs.Finite(patch));
            DMesh3 disc = ScenarioInputs.Reduce(patch, triangles, fixBoundary: true);
            // the disc has 160 fixed boundary vertices: 158 triangles is the polygon without interior vertices, reached only by stars around a few vertices (before
            // the valence limit of PreventSelfIntersections, #1975: 160 triangles with a star of 142). The limit ends the stars at 64 and the reduction at 164 (a star of 61):
            // the target is reached, or the stars stopped it (the limit's reach, within 8 triangles)
            int maxValence = disc.VertexIndices().Max(v => disc.GetVtxTriangleCount(v));
            Assert.True(disc.TriangleCount <= triangles + 2 || (maxValence >= 48 && disc.TriangleCount <= triangles + 8), $"reduced to {disc.TriangleCount}, max valence {maxValence}");
            Assert.True(MeshDiscCut.IsDiscs(disc, out string why), why);
            foreach (var (name, run) in Parameterizers)
                AssertParameterization(name, disc, run(disc));
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        // the distortion of a parameterization does not depend on the frame: 2^k scales give the same bits, the others the same up to rounding
        [Theory]
        [MemberData(nameof(Frames))]
        public void OpenPatch_Parameterizers_AreInvariant(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 disc = ScenarioInputs.Reduce(RemeshedPatch(), 160, fixBoundary: true);
            DMesh3 moved = Invariance.Transformed(disc, s);
            foreach (var (pname, run) in Parameterizers) {
                ParameterizationResult a = run(disc), b = run(moved);
                AssertParameterization($"{pname} {name}", moved, b);
                double ca = a.Distortion.MeanConformal, cb = b.Distortion.MeanConformal;
                double aa = a.Distortion.MeanAreaDistortion, ab = b.Distortion.MeanAreaDistortion;
                if (s.IsExact) {
                    Assert.Equal(ca, cb);
                    Assert.Equal(aa, ab);
                } else {
                    // relative to the rounding of the moved coordinates (Resolution(2) = 1.3e-6 at "rotated, scale 1e-3, utm"): measured
                    // at most 1.1 x Resolution(2) relative (Tutte's area distortion there); 100 x for margin
                    double tol = 1e-9 + 100 * s.Resolution(2);
                    Assert.True(Math.Abs(ca - cb) <= tol * ca, $"{pname} {name}: conformal {cb} vs {ca}");
                    Assert.True(Math.Abs(aa - ab) <= tol * Math.Max(aa, 1e-3), $"{pname} {name}: area {ab} vs {aa}");
                }
            }
        }

        // UVs (here the xy position) of the remeshed patch carried to a re-remeshed copy of its decimation, with provenance from the
        // nearest source triangle: barycentric extrapolation reproduces a linear attribute up to the bump's curvature
        [Fact]
        public void OpenPatch_TransferToRemeshedDecimation_ReproducesLinearAttribute()
        {
            DMesh3 src = RemeshedPatch();
            src.EnableVertexUVs(Vector2f.Zero);
            foreach (int v in src.VertexIndices()) { Vector3d p = src.GetVertex(v); src.SetVertexUV(v, new Vector2f((float)p.x, (float)p.y)); }
            DMesh3 tgt = ScenarioInputs.Reduce(src, 600, fixBoundary: true);
            tgt.DiscardVertexUVs();
            ScenarioInputs.Remesh(tgt, 0.07, 5, fixBoundary: true);
            tgt = new DMesh3(tgt, true);
            var tree = new DMeshAABBTree3(src, true);
            var prov = new TriangleProvenance[tgt.MaxTriangleID];
            foreach (int t in tgt.TriangleIndices())
                prov[t] = new TriangleProvenance { MeshIndex = 0, SourceTriangle = tree.FindNearestTriangle(tgt.GetTriCentroid(t)) };
            var options = new AttributeTransferOptions { TransferNormals = false, TransferColors = false, ClampBarycentric = false };
            int split = MeshAttributeTransfer.Transfer(tgt, prov, new[] { src }, options, out int refused);
            Assert.Equal(0, split);
            Assert.Equal(0, refused);
            Assert.True(tgt.HasVertexUVs);
            double maxErr = 0;
            foreach (int v in tgt.VertexIndices()) {
                Vector3d p = tgt.GetVertex(v); Vector2f uv = tgt.GetVertexUV(v);
                maxErr = Math.Max(maxErr, Math.Max(Math.Abs(uv.x - p.x), Math.Abs(uv.y - p.y)));
            }
            Assert.True(maxErr < 2e-3, $"max UV error {maxErr} (measured 6.2e-4; source edge 0.04)");
        }

        static DMesh3 DecimatedSphere(int triangles)
        {
            DMesh3 s = ScenarioInputs.BumpySphere(24, 0.15);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(s));
            Assert.Equal(2, s.VertexCount - s.EdgeCount + s.TriangleCount);   // genus 0
            ScenarioInputs.Remesh(s, 0.06, 10, fixBoundary: false);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(s));
            DMesh3 d = ScenarioInputs.Reduce(s, triangles, fixBoundary: false);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(d));
            return d;
        }

        [Theory]
        [InlineData(UVAtlasGenerator.Methods.Auto)]
        [InlineData(UVAtlasGenerator.Methods.Cones)]
        [InlineData(UVAtlasGenerator.Methods.Charts)]
        [InlineData(UVAtlasGenerator.Methods.SingleChart)]
        public void ClosedSurface_RemeshDecimate_Atlas(UVAtlasGenerator.Methods method)
        {
            DMesh3 s = DecimatedSphere(1200);
            var atlas = new UVAtlasGenerator(s) { Method = method };
            bool ok = atlas.Compute();
            // a single chart of a closed surface has a higher distortion (documented), today above the limits (DistortionLimitExceeded);
            // either status, the layout must be valid
            if (method == UVAtlasGenerator.Methods.SingleChart)
                Assert.True(atlas.Status == UVAtlasStatus.Success || atlas.Status == UVAtlasStatus.DistortionLimitExceeded, atlas.Status.ToString());
            else
                Assert.True(ok, $"{atlas.Status} {atlas.Error}");
            Assert.True(atlas.Overlap.IsInjective);
            Assert.True(atlas.StoredOverlap.IsInjective);
            Assert.Equal(0, atlas.FloatRoundingDefects);
            Assert.Equal(s.TriangleCount, atlas.AtlasMesh.TriangleCount);
            foreach (int v in atlas.AtlasMesh.VertexIndices())
                Assert.True(atlas.UV[v].x >= 0 && atlas.UV[v].x <= 1 && atlas.UV[v].y >= 0 && atlas.UV[v].y <= 1, $"UV {atlas.UV[v]} outside [0, 1]^2");
            foreach (int t in atlas.AtlasMesh.TriangleIndices())
                Assert.True(s.IsTriangle(atlas.AtlasToInputTriangle[t]));
        }

        [Fact]
        public void ClosedSurface_Atlas_ComputeTwice_SameLayout()
        {
            DMesh3 s = DecimatedSphere(200);
            var atlas = new UVAtlasGenerator(s);
            Assert.True(atlas.Compute());
            Vector2d[] first = (Vector2d[])atlas.UV.Clone();
            int charts = atlas.ChartCount;
            Assert.True(atlas.Compute());
            Assert.Equal(charts, atlas.ChartCount);
            Assert.Equal(first, atlas.UV);
        }

        [Fact]
        public void ClosedSurface_DiscCutThenBff_IsInjective()
        {
            DMesh3 s = DecimatedSphere(1200);
            var cut = new MeshDiscCut(s) { FeatureWeight = 1 };
            Assert.True(cut.Compute(), cut.Error);
            Assert.True(MeshDiscCut.IsDiscs(cut.CutMesh, out string why), why);
            ParameterizationResult r = new BoundaryFirstFlattening(cut.CutMesh).Compute();
            AssertParameterization("BFF on cut", cut.CutMesh, r);
        }
    }
}
