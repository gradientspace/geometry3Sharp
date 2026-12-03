using System;
using System.Collections.Generic;
using System.Threading;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786 (API pass, PR 3): the new Error strings (RemeshQualityResult.Error, TerrainSafetyLines.Error, CertifiedRemesher.Error,
    /// ClothSimulationFilter.Error, TerrainOffset.Error) name the cause of a refusal and are null after a success;
    /// WindingNumberOctree.Cancelled marks a cancelled build; TerrainSafetyLines' on-edge test is relative to the edge's coordinates.
    /// </summary>
    public class ApiPassErrorStringTests
    {
        static DMesh3 Sphere() => new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 6 }.Generate().MakeDMesh();

        [Fact]
        public void RemeshQualityPass_Error_NamesTheCause()
        {
            DMesh3 m = Sphere();
            Assert.Contains("MaxDeviation", new RemeshQualityPass(new DMesh3(m), m) { MaxDeviation = 0 }.Compute().Error);
            Assert.Contains("own reference", new RemeshQualityPass(m, m) { MaxDeviation = 0.01 }.Compute().Error);
            Assert.Contains("reference has no triangles", new RemeshQualityPass(new DMesh3(m), new DMesh3()) { MaxDeviation = 0.01 }.Compute().Error);
            Assert.Contains("MaxTriangleGrowth", new RemeshQualityPass(new DMesh3(m), m) { MaxDeviation = 0.01, MaxTriangleGrowth = double.NaN }.Compute().Error);
            RemeshQualityResult ok = new RemeshQualityPass(new DMesh3(m), m) { MaxDeviation = 0.01 }.Compute();
            Assert.NotEqual(RemeshQualityStatus.InvalidInput, ok.Status);
            Assert.Null(ok.Error);
        }

        static DMesh3 Square()
        {
            DMesh3 m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(100, 0, 0));
            int c = m.AppendVertex(new Vector3d(100, 100, 0)), d = m.AppendVertex(new Vector3d(0, 100, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            return m;
        }

        [Fact]
        public void TerrainSafetyLines_Error_NamesTheCause()
        {
            var src = new[] { new List<Vector3d> { new Vector3d(50, 50, 0) } };
            Func<TerrainSafetyLines, string> err = s => { Assert.False(s.Compute()); return s.Error; };
            Assert.Contains("no triangles", err(new TerrainSafetyLines(null, src, 10)));
            Assert.Contains("source vertex 99", err(new TerrainSafetyLines(Square(), new[] { 99 }, 10)));
            Assert.Contains("SafetyDistance", err(new TerrainSafetyLines(Square(), src, double.NaN)));
            Assert.Contains("ExcessTolerance", err(new TerrainSafetyLines(Square(), src, 10) { Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = 0 }));
            Assert.Contains("SteinerPoints", err(new TerrainSafetyLines(Square(), src, 10) { Mode = TerrainSafetyLines.Modes.Guaranteed, SteinerPoints = int.MaxValue / 2, MaxSteinerPoints = int.MaxValue }));
            var ok = new TerrainSafetyLines(Square(), src, 10);
            Assert.True(ok.Compute());
            Assert.Null(ok.Error);
        }

        [Fact]
        public void CertifiedRemesher_Error_NamesTheCause()
        {
            var r = new CertifiedRemesher { MaxBallRadius = double.NaN };
            r.Compute(Sphere());
            Assert.Equal(CertifiedRemesher.ResultStatus.InvalidInput, r.Status);
            Assert.Contains("MaxBallRadius", r.Error);
            // an open mesh: the cause from NotCleanReason
            DMesh3 open = Sphere();
            open.RemoveTriangle(0, false, false);
            r = new CertifiedRemesher { MaxBallRadius = 0.5 };
            r.Compute(open);
            Assert.Equal(CertifiedRemesher.ResultStatus.InvalidInput, r.Status);
            Assert.Contains("not clean: not closed", r.Error);
            // a separation below 2^-100 of the largest coordinate
            r = new CertifiedRemesher { MaxBallRadius = 0.5, MinSeparation = 1e-40 };
            r.Compute(Sphere());
            Assert.Equal(CertifiedRemesher.ResultStatus.InvalidInput, r.Status);
            Assert.Contains("2^-100", r.Error);
        }

        // the on-edge test of the certificate: a point 1 mm off an edge at UTM coordinates is not on it (the old tolerance
        // 1e-18 (1 + |p|^2) took up to 5.7 mm there, and a chord across the fold then made the upper bound up to 7 mm too low); a point
        // on the edge up to rounding is; near the origin and at 2^k scales the same
        [Fact]
        public void TerrainSafetyLines_OnEdge_IsRelativeToTheEdgesCoordinates()
        {
            Vector3d o = new Vector3d(632117.25, 5712043.5, 113.75);
            Vector3d a = o + new Vector3d(1, 2, 0.25), b = o + new Vector3d(2, 3, 0.75);
            Vector3d mid = Vector3d.Lerp(a, b, 1.0 / 3);
            Assert.True(TerrainSafetyLines.OnEdgeUpToRounding(a, b, mid));
            Vector3d n = new Vector3d(1, -1, 0).Normalized;
            Assert.False(TerrainSafetyLines.OnEdgeUpToRounding(a, b, mid + 1e-3 * n));
            Assert.False(TerrainSafetyLines.OnEdgeUpToRounding(a, b, mid + 1e-6 * n));
            foreach (int k in new[] { -10, 0, 10 }) {
                double s = Math.Pow(2, k);
                Vector3d a0 = s * new Vector3d(1, 2, 0.25), b0 = s * new Vector3d(2, 3, 0.75);
                Assert.True(TerrainSafetyLines.OnEdgeUpToRounding(a0, b0, Vector3d.Lerp(a0, b0, 0.25)));
                Assert.False(TerrainSafetyLines.OnEdgeUpToRounding(a0, b0, Vector3d.Lerp(a0, b0, 0.25) + 1e-9 * s * n));
            }
        }

        // a gently sloping plane with a box on it
        static List<Vector3d> Cloud()
        {
            var pts = new List<Vector3d>();
            for (int j = 0; j < 30; ++j)
                for (int i = 0; i < 30; ++i)
                    pts.Add(new Vector3d(i, j, 0.05 * i + ((i >= 12 && i < 18 && j >= 12 && j < 18) ? 4 : 0)));
            return pts;
        }

        [Theory]
        [InlineData("ClothResolution")]
        [InlineData("TimeStep")]
        [InlineData("ClassThreshold")]
        [InlineData("SlopeStep")]
        [InlineData("SlopeStepDown")]
        public void ClothSimulationFilter_Error_NamesTheOption(string option)
        {
            var c = new ClothSimulationFilter(Cloud());
            Assert.True(c.Compute());
            Assert.Null(c.Error);
            switch (option) {
                case "ClothResolution": c.ClothResolution = -1; break;
                case "TimeStep": c.TimeStep = 0; break;
                case "ClassThreshold": c.ClassThreshold = double.NaN; break;
                case "SlopeStep": c.SlopeStep = double.NaN; break;
                case "SlopeStepDown": c.SlopeStepDown = double.NaN; break;
            }
            Assert.False(c.Compute());
            Assert.StartsWith(option, c.Error);
            // reuse: a valid run after the refusal clears it
            c = new ClothSimulationFilter(Cloud()) { ClothResolution = -1 };
            Assert.False(c.Compute());
            c.ClothResolution = 1;
            Assert.True(c.Compute());
            Assert.Null(c.Error);
        }

        [Fact]
        public void ClothSimulationFilter_Error_NamesTheOtherRefusals()
        {
            var c = new ClothSimulationFilter(new List<Vector3d>());
            Assert.False(c.Compute());
            Assert.Equal("no points", c.Error);
            c = new ClothSimulationFilter(new List<Vector3d> { new Vector3d(double.NaN, 0, 0) });
            Assert.False(c.Compute());
            Assert.Equal("no point is finite", c.Error);
            c = new ClothSimulationFilter(Cloud()) { ClothResolution = 1e-4 };
            Assert.False(c.Compute());
            Assert.Contains("MaxCells", c.Error);
            int calls = 0;
            c = new ClothSimulationFilter(Cloud()) { CancelF = () => ++calls > 1 };
            Assert.False(c.Compute());
            Assert.Equal("cancelled", c.Error);
            c = new ClothSimulationFilter(Cloud()) { CancelF = () => true };
            Assert.False(c.Compute());
            Assert.Equal("cancelled", c.Error);
            c = new ClothSimulationFilter(Cloud()) { CancelF = null };
            Assert.False(c.Compute());
            Assert.Equal("CancelF is null", c.Error);
        }

        static DMesh3 Bumps(double scale = 1)
        {
            DMesh3 m = new DMesh3();
            const int n = 9;
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i)
                    m.AppendVertex(scale * new Vector3d(i, j, ((i * 7 + j * 3) % 5) * 0.25));
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    int a = i + n * j;
                    m.AppendTriangle(a, a + 1, a + n + 1);
                    m.AppendTriangle(a, a + n + 1, a + n);
                }
            return m;
        }

        [Fact]
        public void TerrainOffset_Error_NamesTheCause()
        {
            Assert.Equal("Terrain is null", Fail(new TerrainOffset(null, 1)));
            Assert.Equal("the terrain has no triangles", Fail(new TerrainOffset(new DMesh3(), 1)));
            Assert.StartsWith("Distance", Fail(new TerrainOffset(Bumps(), 0)));
            Assert.StartsWith("Distance", Fail(new TerrainOffset(Bumps(), double.NaN)));
            Assert.Contains("extent is below 2^-8", Fail(new TerrainOffset(Bumps(1e-4), 1e-5)));
            Assert.Contains("above 2^200", Fail(new TerrainOffset(Bumps(), 1e61)));
            Assert.Contains("2^-40", Fail(new TerrainOffset(Bumps(), 1e-13)));
            Assert.Contains("CellSize", Fail(new TerrainOffset(Bumps(), 1) { CellSize = double.NaN }));
            Assert.Equal("cancelled", Fail(new TerrainOffset(Bumps(), 1) { GridResolution = 8, CancelF = () => true }));

            var off = new TerrainOffset(Bumps(), 0.5) { GridResolution = 8 };
            Assert.True(off.Compute());
            Assert.Null(off.Error);
            off.Distance = 0;
            Assert.False(off.Compute());
            Assert.NotNull(off.Error);
            off.Distance = 0.5;
            Assert.True(off.Compute());
            Assert.Null(off.Error);
        }

        static string Fail(TerrainOffset off)
        {
            Assert.False(off.Compute());
            Assert.Null(off.Result);
            return off.Error;
        }

        [Fact]
        public void WindingNumberOctree_Cancelled_MarksACancelledBuild()
        {
            DMesh3 m = Sphere();
            var oct = new WindingNumberOctree(m, new DMeshAABBTree3(m, true)) { MaxDepth = 5 };
            Assert.False(oct.Cancelled);
            oct.Build();
            Assert.False(oct.Cancelled);
            int full = oct.SurfaceCells.Count;
            Assert.True(full > 0);
            int calls = 0;
            oct.CancelF = () => Interlocked.Increment(ref calls) > 20;
            oct.Build();
            Assert.True(oct.Cancelled);
            Assert.True(oct.SurfaceCells.Count < full);
            // reuse: the next build without a cancel clears it and has every cell
            oct.CancelF = () => false;
            oct.Build();
            Assert.False(oct.Cancelled);
            Assert.Equal(full, oct.SurfaceCells.Count);
        }
    }
}
