using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stabilisation scenario S6 (#1786): curvature, geodesics and offsets on the results of other operations, not on clean spheres.
    /// The inputs are the output of MarchingCubes (a torus), of the Remesher and the Reducer on it, of a MeshOffset (a rounded box)
    /// and of MeshRobustRepair (an unwelded soup with holes). On each: MeshPrincipalCurvature and MeshCurvature (finite, ordered,
    /// Gauss-Bonnet), the heat method against the exact polyhedral distance, a FlipOut path, and MeshOffset outward and inward
    /// (docs/guides/geodesics-and-uv.md, contouring-and-offsets.md, analysis-and-queries.md).
    ///
    /// The torus radii are off the MarchingCubes grid: where the surface passes through grid nodes MarchingCubes leaves slivers
    /// (#1599), and a source vertex on one makes PolyhedralGeodesicDistance run into WindowLimit (#1792).
    /// </summary>
    public class StabilisationScenarioS6Tests : IClassFixture<StabilisationScenarioS6Tests.Prepared>
    {
        /// <summary> builds the shared inputs once per class, before its tests (their cost is not charged to the first test that needs them) </summary>
        public sealed class Prepared
        {
            public Prepared() { foreach (string n in new[] { "contoured", "remeshed", "decimated", "offset", "repaired" }) Input(n); }
        }

        static readonly ScenarioInputs.TorusImplicit Torus = new ScenarioInputs.TorusImplicit { R = 1.013, r = 0.4071 };

        static DMesh3 Contoured() => ScenarioInputs.ContouredTorus(Torus, 0.08);

        static DMesh3 Decimated()
        {
            DMesh3 m = Contoured();
            ScenarioInputs.Remesh(m, 0.06, 10, fixBoundary: false);
            return ScenarioInputs.Reduce(new DMesh3(m, true), 800, fixBoundary: false);
        }

        static DMesh3 OffsetBox()
        {
            DMesh3 box = new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(1, 0.7, 0.5)) }.Generate().MakeDMesh();
            var op = new MeshOffset(box, 0.2) { RelativeCellSize = 0.35 };
            Assert.True(op.Compute(), op.ResultStatus.ToString());
            return op.Result;
        }

        static DMesh3 RepairedSoup()
        {
            DMesh3 sph = ScenarioInputs.BumpySphere(16, 0.1);
            var soup = new DMesh3();
            int k = 0;
            foreach (int t in sph.TriangleIndices()) {
                if (k++ % 37 == 0) continue;    // holes
                Index3i tri = sph.GetTriangle(t);
                soup.AppendTriangle(soup.AppendVertex(sph.GetVertex(tri.a)), soup.AppendVertex(sph.GetVertex(tri.b)), soup.AppendVertex(sph.GetVertex(tri.c)));
            }
            var repair = new MeshRobustRepair(soup);
            Assert.True(repair.Apply());
            return repair.Mesh;
        }

        // each input is built once per run (shared work) and handed out as a copy
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<DMesh3>> Inputs =
            new System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<DMesh3>>();

        static DMesh3 Input(string name) => new DMesh3(Inputs.GetOrAdd(name, n => new Lazy<DMesh3>(() => Build(n))).Value);

        static DMesh3 Build(string name)
        {
            switch (name) {
                case "contoured": {
                    DMesh3 m = Contoured();
                    Assert.Equal("", MeshRobustRepair.NotCleanReason(m));     // closed, manifold, no slivers off the grid nodes
                    Assert.Equal(0, m.VertexCount - m.EdgeCount + m.TriangleCount);   // a torus
                    return m;
                }
                case "remeshed": { DMesh3 m = Contoured(); ScenarioInputs.Remesh(m, 0.06, 10, false); return new DMesh3(m, true); }
                case "decimated": return Decimated();
                case "offset": return OffsetBox();
                case "repaired": return RepairedSoup();
                default: throw new ArgumentException(name);
            }
        }

        [Theory]
        [InlineData("contoured")]
        [InlineData("remeshed")]
        [InlineData("decimated")]
        [InlineData("offset")]
        [InlineData("repaired")]
        public void Curvature_OnOutputs_IsFiniteOrderedAndGaussBonnet(string name)
        {
            DMesh3 m = Input(name);
            Assert.True(ScenarioInputs.Finite(m));
            var pc = MeshPrincipalCurvature.Compute(m);
            foreach (int v in m.VertexIndices()) {
                Assert.True(pc.Valid[v], $"vertex {v} not valid");
                Assert.True(ScenarioInputs.IsFinite(pc.K1[v]) && ScenarioInputs.IsFinite(pc.K2[v]), $"vertex {v}");
                Assert.True(pc.K1[v] >= pc.K2[v]);
            }
            var mc = MeshCurvature.Compute(m);
            Assert.Equal(m.VertexCount, mc.ValidVertices);
            double deficit = m.VertexIndices().Sum(v => mc.AngleDeficit[v]);
            int chi = m.VertexCount - m.EdgeCount + m.TriangleCount;
            // Gauss-Bonnet holds for any closed mesh: this checks that every vertex is valid and its AngleDeficit is complete, not the geometry
            Assert.True(Math.Abs(deficit / (2 * Math.PI) - chi) < 1e-9, $"sum of angle deficits / 2 pi = {deficit / (2 * Math.PI)}, chi = {chi}");
            if (name == "contoured" || name == "remeshed" || name == "decimated") {
                // against the torus (the geometry): the median error, measured 0.08 to 0.18 on these inputs, limit 0.3
                var err = m.VertexIndices().Select(v => {
                    var (k1, k2) = ScenarioInputs.TorusCurvatures(Torus, m.GetVertex(v));
                    return Math.Max(Math.Abs(pc.K1[v] - k1), Math.Abs(pc.K2[v] - k2));
                }).OrderBy(x => x).ToArray();
                Assert.True(err[err.Length / 2] < 0.3, $"median curvature error {err[err.Length / 2]} (1 / r = {1 / Torus.r})");
            }
        }

        [Theory]
        [InlineData("contoured")]
        [InlineData("remeshed")]
        [InlineData("decimated")]
        [InlineData("offset")]
        [InlineData("repaired")]
        public void Geodesics_OnOutputs_HeatExactAndFlipOutAgree(string name)
        {
            DMesh3 m = Input(name);
            int src = m.VertexIndices().First();
            var exact = new PolyhedralGeodesicDistance(m);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, exact.Compute(new[] { src }));
            var heat = new MeshGeodesicDistance(m);
            Assert.True(heat.Compute(new[] { src }));
            Vector3d ps = m.GetVertex(src);
            double maxD = 0; int far = src;
            foreach (int v in m.VertexIndices()) {
                double d = exact.Distance[v];
                Assert.True(ScenarioInputs.IsFinite(d) && ScenarioInputs.IsFinite(heat.Distance[v]), $"vertex {v}");
                // a path on the surface is never shorter than the straight line (class contract, 5e-15 relative)
                double chord = m.GetVertex(v).Distance(ps);
                Assert.True(d >= chord * (1 - 1e-14), $"vertex {v}: {d} below the chord {chord}");
                if (d > maxD) { maxD = d; far = v; }
            }
            Assert.Equal(0, heat.Distance[src]);
            // the heat method is an approximation without a documented bound: measured at most 6 % here (15 % on the coarser
            // decimation of 400 vertices); the limit catches a broken field, not the method's accuracy
            double maxRel = m.VertexIndices().Where(v => exact.Distance[v] > 0.25 * maxD)
                .Max(v => Math.Abs(heat.Distance[v] - exact.Distance[v]) / exact.Distance[v]);
            Assert.True(maxRel < 0.25, $"heat vs exact: {maxRel}");
            var path = new MeshGeodesicPath(m);
            Assert.Equal(GeodesicPathStatus.Success, path.Compute(src, far));
            Assert.True(path.Length >= exact.Distance[far] * (1 - 1e-12), $"FlipOut {path.Length} shorter than the shortest {exact.Distance[far]}");
            Assert.True(path.Length <= path.InitialLength);
            Assert.True(path.Path.All(p => ScenarioInputs.IsFinite(p.x) && ScenarioInputs.IsFinite(p.y) && ScenarioInputs.IsFinite(p.z)));
        }

        // MeshOffset needs a closed input without self-intersections: the plain Remesher's output does not promise that, so it is left out
        [Theory]
        [InlineData("contoured")]
        [InlineData("decimated")]
        [InlineData("offset")]
        [InlineData("repaired")]
        public void Offset_OnOutputs_IsCleanAndCertified(string name)
        {
            DMesh3 m = Input(name);
            double d = 0.05 * m.CachedBounds.MaxDim;
            foreach (double dist in new[] { d, -d }) {
                var op = new MeshOffset(m, dist) { RelativeCellSize = 0.4 };
                Assert.True(op.Compute(), $"{dist}: {op.ResultStatus}");
                Assert.Equal(MeshOffset.Status.Success, op.ResultStatus);
                Assert.Equal("", MeshRobustRepair.NotCleanReason(op.Result));
                Assert.True(op.SelfIntersectionFree);
                Assert.True(op.BandCertified, $"{dist}: band deviation {op.BandDeviation}");
                Assert.True(ScenarioInputs.Finite(op.Result));
                double v0 = ResultChecks.Volume(m), v1 = ResultChecks.Volume(op.Result);
                Assert.True(dist > 0 ? v1 > v0 : v1 < v0, $"{dist}: volume {v0} -> {v1}");
            }
        }

        // the chain decimated torus -> curvature, heat, exact, FlipOut, offset: 2^k scales give the same bits at every step
        [Theory]
        [InlineData(-10)]
        [InlineData(10)]
        public void DecimatedTorus_Chain_IsBitInvariantUnderPowerOfTwoScale(int exponent)
        {
            double s = Math.Pow(2, exponent);
            DMesh3 a = Input("decimated"), b = Invariance.Transformed(a, new Similarity("2^k", s, Matrix3d.Identity, Vector3d.Zero));
            var pa = MeshPrincipalCurvature.Compute(a); var pb = MeshPrincipalCurvature.Compute(b);
            foreach (int v in a.VertexIndices()) { Assert.Equal(pa.K1[v] / s, pb.K1[v]); Assert.Equal(pa.K2[v] / s, pb.K2[v]); }
            var ha = new MeshGeodesicDistance(a); var hb = new MeshGeodesicDistance(b);
            Assert.True(ha.Compute(new[] { 0 }) && hb.Compute(new[] { 0 }));
            var ea = new PolyhedralGeodesicDistance(a); var eb = new PolyhedralGeodesicDistance(b);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, ea.Compute(new[] { 0 }));
            Assert.Equal(PolyhedralGeodesicStatus.Ok, eb.Compute(new[] { 0 }));
            foreach (int v in a.VertexIndices()) { Assert.Equal(ha.Distance[v] * s, hb.Distance[v]); Assert.Equal(ea.Distance[v] * s, eb.Distance[v]); }
            var ga = new MeshGeodesicPath(a); var gb = new MeshGeodesicPath(b);
            Assert.Equal(GeodesicPathStatus.Success, ga.Compute(0, 200));
            Assert.Equal(GeodesicPathStatus.Success, gb.Compute(0, 200));
            Assert.Equal(ga.Length * s, gb.Length);
            var oa = new MeshOffset(a, 0.1) { RelativeCellSize = 0.5 }; var ob = new MeshOffset(b, 0.1 * s) { RelativeCellSize = 0.5 };
            Assert.True(oa.Compute() && ob.Compute());
            Assert.Equal(oa.Result.VertexCount, ob.Result.VertexCount);
            foreach (int v in oa.Result.VertexIndices()) Assert.Equal(s * oa.Result.GetVertex(v), ob.Result.GetVertex(v));
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        // the other frames: the exact distances agree up to the rounding of the moved coordinates
        [Theory]
        [MemberData(nameof(Frames))]
        public void DecimatedTorus_ExactGeodesic_IsInvariant(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 a = Input("decimated"), b = Invariance.Transformed(a, s);
            var ea = new PolyhedralGeodesicDistance(a); var eb = new PolyhedralGeodesicDistance(b);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, ea.Compute(new[] { 0 }));
            Assert.Equal(PolyhedralGeodesicStatus.Ok, eb.Compute(new[] { 0 }));
            // the rounding of the moved coordinates: measured at most 4.7 x Resolution(3) over these frames (3.3e-15 to 6.7e-7 absolute)
            double tol = 1e-12 + 16 * s.Resolution(3);
            foreach (int v in a.VertexIndices())
                Assert.True(Math.Abs(eb.Distance[v] / s.Scale - ea.Distance[v]) <= tol, $"{name} vertex {v}: {eb.Distance[v] / s.Scale} vs {ea.Distance[v]}");
        }
    }
}
