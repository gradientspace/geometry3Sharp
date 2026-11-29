// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The default ordering of <see cref="SparseCholesky"/> and <see cref="SparseHermitianCholesky"/> (issue 1774): nested dissection
    /// from <see cref="CholeskyDefaultOrdering.NestedDissectionMinBlocks"/> blocks, minimum degree below. The caller tests run each
    /// caller of the solvers on an input above the threshold twice, with the old default (minimum degree, through the test switch
    /// <see cref="CholeskyDefaultOrdering.Override"/>) and with the new one, check the result of the new one and compare the two
    /// within a stated tolerance; each also checks that the two differ in their bits (the new default ran). The tolerances: 1e-9 of
    /// the largest entry for a linear solve of a well conditioned system (the differences are rounding, measured 1e-15 to 1e-11);
    /// 1e-8 for results of an eigenvector or of an iteration that stops on a tolerance (CrossField's Lanczos eigenvector, spectral
    /// conformal, IntegrableFrames, LSCM), whose rounding is amplified by the inverse eigenvalue gap or the number of steps (measured
    /// up to 1.5e-9). The orderings' bits are the same on every platform, so the measured differences are too.
    /// </summary>
    public class CholeskyDefaultOrderingTests
    {
        readonly ITestOutputHelper output;
        public CholeskyDefaultOrderingTests(ITestOutputHelper output) { this.output = output; }

        const CholeskyOrdering MD = CholeskyOrdering.MinimumDegree, ND = CholeskyOrdering.NestedDissection;

        static T With<T>(CholeskyOrdering? o, Func<T> f)
        {
            CholeskyOrdering? old = CholeskyDefaultOrdering.Override.Value;
            CholeskyDefaultOrdering.Override.Value = o;
            try { return f(); } finally { CholeskyDefaultOrdering.Override.Value = old; }
        }

        static DMesh3 Sphere(int edgeVertices)
        {
            var gen = new Sphere3Generator_NormalizedCube { Radius = 1.0, EdgeVertices = edgeVertices };
            gen.Generate();
            return gen.MakeDMesh();
        }

        // an open, curved n x n vertex patch of side 1 (a disc)
        static DMesh3 Patch(int n)
        {
            var m = new DMesh3();
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    double x = (double)i / (n - 1), y = (double)j / (n - 1);
                    m.AppendVertex(new Vector3d(x, y, 0.15 * Math.Sin(3 * x) * Math.Cos(2 * y)));
                }
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    int a = j * n + i;
                    m.AppendTriangle(a, a + 1, a + n + 1); m.AppendTriangle(a, a + n + 1, a + n);
                }
            return m;
        }

        static bool SameBits(double[] a, double[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; ++i)
                if (BitConverter.DoubleToInt64Bits(a[i]) != BitConverter.DoubleToInt64Bits(b[i])) return false;
            return true;
        }

        static double MaxAbsDiff(double[] a, double[] b)
        {
            Assert.Equal(a.Length, b.Length);
            double d = 0;
            for (int i = 0; i < a.Length; ++i) {
                Assert.True(MathUtil.IsFinite(a[i]) && MathUtil.IsFinite(b[i]), "non-finite entry " + i);
                d = Math.Max(d, Math.Abs(a[i] - b[i]));
            }
            return d;
        }

        static double MaxAbs(double[] a) { double m = 0; foreach (double v in a) m = Math.Max(m, Math.Abs(v)); return m; }

        static double[] Flat(Vector2d[] v) { var r = new double[2 * v.Length]; for (int i = 0; i < v.Length; ++i) { r[2 * i] = v[i].x; r[2 * i + 1] = v[i].y; } return r; }

        static double[] Flat(DMesh3 m) { var r = new List<double>(); foreach (int v in m.VertexIndices()) { Vector3d p = m.GetVertex(v); r.Add(p.x); r.Add(p.y); r.Add(p.z); } return r.ToArray(); }

        // compares the results of the old and the new default: not the same bits (the new default ran), and within rel * scale
        void AssertClose(string what, double[] md, double[] nd, double rel)
        {
            double scale = Math.Max(MaxAbs(md), 1e-300), diff = MaxAbsDiff(md, nd);
            output.WriteLine($"{what}: max |nd - md| = {diff:E3} ({diff / scale:E3} of the largest entry {scale:E3}), tolerance {rel:E1}");
            Assert.False(SameBits(md, nd), what + ": the same bits, the nested dissection default did not run");
            Assert.True(diff <= rel * scale, $"{what}: {diff / scale:E3} > {rel:E1}");
        }

        // ------------------------------------------------------------------------------------------ the default itself

        [Fact]
        public void Default_IsNestedDissectionFromTheThreshold_MinimumDegreeBelow_AndAnExplicitChoiceIsKept()
        {
            int t = CholeskyDefaultOrdering.NestedDissectionMinBlocks;
            Assert.Equal(5000, t);
            Assert.Equal(MD, new SparseCholesky(t - 1).Ordering);
            Assert.Equal(ND, new SparseCholesky(t).Ordering);
            Assert.Equal(MD, new SparseCholesky(2 * (t - 1), 2).Ordering);    // blocks, not unknowns
            Assert.Equal(ND, new SparseCholesky(2 * t, 2).Ordering);
            Assert.Equal(MD, new SparseCholesky(0).Ordering);
            Assert.Equal(MD, new SparseHermitianCholesky(t - 1).Ordering);
            Assert.Equal(ND, new SparseHermitianCholesky(t).Ordering);
            Assert.Equal(MD, new SparseHermitianCholesky(0).Ordering);
            Assert.Equal(MD, new SparseCholesky(t) { Ordering = MD }.Ordering);
            Assert.Equal(ND, new SparseCholesky(16) { Ordering = ND }.Ordering);
            Assert.Equal(MD, With(MD, () => new SparseCholesky(2 * t).Ordering));
            Assert.Equal(ND, With(ND, () => new SparseHermitianCholesky(3).Ordering));
            // the switch flows with the execution context: to tasks and thread pool items (which gParallel uses for its helpers)
            Assert.Equal(MD, With(MD, () => System.Threading.Tasks.Task.Run(() => new SparseCholesky(t).Ordering).Result));
            Assert.Equal(MD, With(MD, () => {
                CholeskyOrdering got = ND; var done = new System.Threading.ManualResetEventSlim();
                System.Threading.ThreadPool.QueueUserWorkItem(_ => { got = new SparseCholesky(t).Ordering; done.Set(); });
                done.Wait(); return got;
            }));
            var seen = new CholeskyOrdering[256];
            With<object>(MD, () => { gParallel.ForEach(Enumerable.Range(0, 256), i => seen[i] = new SparseCholesky(t + i).Ordering); return null; });
            Assert.All(seen, o => Assert.Equal(MD, o));
        }

        // the entries of a triangulated nx x nx grid Laplacian plus a mass term (bs = 1)
        static List<(int r, int c, double v)> GridEntries(int nx)
        {
            ulong s = 1;
            var e = new List<(int, int, double)>();
            for (int y = 0; y < nx; ++y)
                for (int x = 0; x < nx; ++x) {
                    int a = y * nx + x;
                    e.Add((a, a, 8.0 + (double)((s = s * 6364136223846793005UL + 1442695040888963407UL) >> 11) % 64 / 64.0));
                    if (x + 1 < nx) e.Add((a + 1, a, -1.0));
                    if (y + 1 < nx) e.Add((a + nx, a, -1.0));
                    if (x + 1 < nx && y + 1 < nx) e.Add((a + nx + 1, a, -0.5));
                }
            return e;
        }

        static double[] Factor(int n, List<(int r, int c, double v)> e, CholeskyOrdering? ord, double[] b, out double[] x, out double relRes)
        {
            var c = new SparseCholesky(n);
            if (ord.HasValue) c.Ordering = ord.Value;
            foreach (var (r, col, v) in e) c.Add(r, col, v);
            Assert.True(c.Factorize(), c.Error);
            x = new double[n];
            c.Solve(b, x);
            var ax = new double[n];
            foreach (var (r, col, v) in e) { ax[r] += v * x[col]; if (r != col) ax[col] += v * x[r]; }
            double rn = 0, bn = 0;
            for (int i = 0; i < n; ++i) { rn += (ax[i] - b[i]) * (ax[i] - b[i]); bn += b[i] * b[i]; }
            relRes = Math.Sqrt(rn / bn);
            return (double[])c.FactorValues.Clone();
        }

        [Fact]
        public void DefaultFactor_IsTheExplicitOrderingsFactor_OnBothSidesOfTheThreshold()
        {
            foreach (int nx in new[] { 70, 71 }) {     // 4900 and 5041 unknowns
                int n = nx * nx;
                var e = GridEntries(nx);
                var b = new double[n]; for (int i = 0; i < n; ++i) b[i] = 1 + (i % 7) / 7.0;
                double[] def = Factor(n, e, null, b, out double[] xd, out double rd);
                double[] exp = Factor(n, e, n >= 5000 ? ND : MD, b, out double[] xe, out _);
                double[] other = Factor(n, e, n >= 5000 ? MD : ND, b, out double[] xo, out double ro);
                Assert.True(SameBits(def, exp), "default factor is not the explicit one, n = " + n);
                Assert.True(SameBits(xd, xe));
                Assert.False(SameBits(xd, xo));
                Assert.True(rd <= 1e-14 && ro <= 1e-14, $"residuals {rd:E2} {ro:E2}");
                // the two orderings solve the same well conditioned system: solutions within a few ulps of each other
                Assert.True(MaxAbsDiff(xd, xo) <= 1e-14 * MaxAbs(xd), "solutions differ by " + MaxAbsDiff(xd, xo));
            }
        }

        // ------------------------------------------------------------------------------------------ the callers

        [Fact]
        public void CrossField_NestedDissectionDefault_SameFieldAndSingularities()
        {
            DMesh3 mesh = Sphere(31);          // 5402 vertices, one component
            Assert.True(mesh.VertexCount >= 5000);
            CrossField run(CholeskyOrdering? o) => With(o, () => { var cf = new CrossField(mesh); Assert.Equal(CrossFieldStatus.Success, cf.Compute()); return cf; });
            CrossField md = run(MD), nd = run(null);
            Assert.Equal(md.SingularFaces, nd.SingularFaces);
            Assert.Equal(8, nd.SingularFaces.Count);
            int[] fi(CrossField cf) => mesh.TriangleIndices().Select(cf.FaceIndex).ToArray();
            Assert.Equal(fi(md), fi(nd));
            AssertClose("CrossField vertex angles", mesh.VertexIndices().Select(md.VertexAngle).ToArray(), mesh.VertexIndices().Select(nd.VertexAngle).ToArray(), 1e-8);
        }

        [Fact]
        public void IntegrableFrames_NestedDissectionDefault_SameSpacingAndRotation()
        {
            DMesh3 mesh = Sphere(31);
            IntegrableFrames run(CholeskyOrdering? o) => With(o, () => {
                var cf = new CrossField(mesh); Assert.Equal(CrossFieldStatus.Success, cf.Compute());
                var fr = new IntegrableFrames(mesh, cf) { TargetEdgeLength = 0.05 };
                Assert.Equal(IntegrableFramesStatus.Success, fr.Compute());
                return fr;
            });
            IntegrableFrames md = run(MD), nd = run(null);
            Assert.True(nd.CurlAfter <= nd.CurlBefore && MathUtil.IsFinite(nd.CurlAfter));
            Assert.Equal(md.StepsTaken, nd.StepsTaken);
            AssertClose("IntegrableFrames spacing", md.Spacing, nd.Spacing, 1e-8);
            AssertClose("IntegrableFrames rotation", md.Rotation, nd.Rotation, 1e-8);
        }

        [Fact]
        public void MeshGeodesicDistance_NestedDissectionDefault_SameDistances()
        {
            DMesh3 mesh = Sphere(31);
            int src = mesh.VertexIndices().First();
            double[] run(CholeskyOrdering? o) => With(o, () => { var g = new MeshGeodesicDistance(mesh); Assert.True(g.Compute(new[] { src })); return (double[])g.Distance.Clone(); });
            double[] md = run(MD), nd = run(null);
            // the result: within the heat method's error of the great circle distance (as GeodesicDistanceTests)
            Vector3d ps = mesh.GetVertex(src);
            foreach (int v in mesh.VertexIndices()) {
                double exact = Math.Acos(Math.Max(-1, Math.Min(1, ps.Dot(mesh.GetVertex(v)))));
                Assert.True(Math.Abs(nd[v] - exact) < 0.03 * Math.PI, $"{v}: {nd[v]} vs {exact}");
            }
            AssertClose("MeshGeodesicDistance", md, nd, 1e-9);
        }

        [Fact]
        public void VectorHeatMethod_NestedDissectionDefault_SameTransportLogMapAndExtension()
        {
            DMesh3 mesh = Sphere(31);
            int s = mesh.VertexIndices().First();
            double[][] run(CholeskyOrdering? o) => With(o, () => {
                var vh = new VectorHeatMethod(mesh);
                return new[] { Flat(vh.TransportVector(s, new Vector2d(1, 0))), Flat(vh.ComputeLogMap(s)),
                    vh.ExtendScalar(new[] { new KeyValuePair<int, double>(s, 7), new KeyValuePair<int, double>(mesh.MaxVertexID - 1, -3) }) };
            });
            double[][] md = run(MD), nd = run(null);
            // the transport and the log map are not defined on the cut locus (the antipode of the source on the sphere), where
            // their rounding is amplified (there 4.7e-8): compared away from it, and only bounded on it
            Vector3d p0 = mesh.GetVertex(s);
            var away = new List<int>(); var cut = new List<int>();
            for (int v = 0; v < mesh.MaxVertexID; ++v)
                (Math.Acos(Math.Max(-1, Math.Min(1, p0.Dot(mesh.GetVertex(v))))) < Math.PI - 0.1 ? away : cut).Add(v);
            Assert.True(cut.Count > 0 && cut.Count < 20, "cut locus vertices " + cut.Count);
            double[] pick(double[] f, List<int> vs) => vs.SelectMany(v => new[] { f[2 * v], f[2 * v + 1] }).ToArray();
            AssertClose("VectorHeatMethod transport", pick(md[0], away), pick(nd[0], away), 1e-9);
            AssertClose("VectorHeatMethod log map", pick(md[1], away), pick(nd[1], away), 1e-9);
            Assert.True(MaxAbsDiff(pick(md[0], cut), pick(nd[0], cut)) <= 1e-6);
            Assert.True(MaxAbsDiff(pick(md[1], cut), pick(nd[1], cut)) <= 1e-6 * MaxAbs(md[1]));
            AssertClose("VectorHeatMethod extension", md[2], nd[2], 1e-9);
            foreach (double v in nd[2]) Assert.True(v >= -3 - 1e-9 && v <= 7 + 1e-9);
        }

        static Dictionary<int, Vector3d> PatchHandles(DMesh3 mesh, int n, double lift = 0.3)
        {
            var h = new Dictionary<int, Vector3d>();
            for (int j = 0; j < n; ++j) {
                h[j * n] = mesh.GetVertex(j * n);
                h[j * n + n - 1] = mesh.GetVertex(j * n + n - 1) + new Vector3d(0, 0, lift);
            }
            return h;
        }

        [Fact]
        public void ArapMeshDeformer_NestedDissectionDefault_SameDeformation()
        {
            int n = 74; DMesh3 mesh = Patch(n);       // 5476 vertices, 5328 free
            var handles = PatchHandles(mesh, n);
            ArapMeshDeformer.ResultInfo run(CholeskyOrdering? o) => With(o, () => new ArapMeshDeformer(mesh) { Options = { RelativeTolerance = 1e-6 } }.Compute(PatchHandles(mesh, n, 0.03)));
            var md = run(MD); var nd = run(null);
            output.WriteLine($"ARAP iterations md {md.Iterations} nd {nd.Iterations}, residual md {md.Residual:E3} nd {nd.Residual:E3}");
            Assert.Equal(ArapMeshDeformer.Status.Success, nd.Status);
            Assert.True(nd.Mesh.CheckValidity(eFailMode: FailMode.ReturnOnly));
            Assert.Equal(md.Iterations, nd.Iterations);
            AssertClose("ArapMeshDeformer positions", Flat(md.Mesh), Flat(nd.Mesh), 1e-9);
        }

        [Fact]
        public void BiharmonicMeshDeformer_NestedDissectionDefault_SameDeformation()
        {
            int n = 74; DMesh3 mesh = Patch(n);
            var handles = PatchHandles(mesh, n);
            BiharmonicMeshDeformer.ResultInfo run(CholeskyOrdering? o) => With(o, () => new BiharmonicMeshDeformer(mesh).Compute(handles));
            var md = run(MD); var nd = run(null);
            Assert.True(nd.Converged, $"{nd.Status} {nd.Residual:R}");
            Assert.True(nd.Residual <= 1e-8);
            Assert.True(nd.Mesh.CheckValidity(eFailMode: FailMode.ReturnOnly));
            AssertClose("BiharmonicMeshDeformer positions", Flat(md.Mesh), Flat(nd.Mesh), 1e-9);
        }

        [Fact]
        public void Parameterizations_NestedDissectionDefault_SameUV()
        {
            int n = 74; DMesh3 mesh = Patch(n);
            foreach (var (name, make) in new (string, Func<ParameterizationResult>)[] {
                ("LSCM", () => new LSCMParameterization(mesh).Compute()),                   // ConstrainedQuadratic, blocks of 2
                ("BFF", () => new BoundaryFirstFlattening(mesh).Compute()),                 // ConstrainedQuadratic, blocks of 1
                ("spectral", () => new SpectralConformalParameterization(mesh).Compute()), // SparseCholesky(2 V, 2)
            }) {
                ParameterizationResult md = With(MD, make), nd = With(null, make);
                Assert.True(nd.Succeeded, name + ": " + nd.Error);
                Assert.Equal(0, nd.Distortion.FlippedTriangles);
                AssertClose(name + " UV", Flat(md.UV), Flat(nd.UV), 1e-8);
            }
        }

        [Fact]
        public void QuadRemesherPureQuads_NestedDissectionDefault_ClosedQuadMesh()
        {
            // the pipeline of CrossField, IntegrableFrames, PositionField and QuadFlowRepair (whose position solve has one unknown per
            // output vertex) on a sphere with more than 5000 output vertices: the extraction is decided by single bits, so the
            // result is checked, not compared
            DMesh3 mesh = Sphere(31);
            var q = new QuadRemesher(mesh) { TargetEdgeLength = 0.042, PureQuads = true };
            Assert.Equal(QuadRemeshStatus.Success, q.Compute());
            Assert.Equal(PureQuadStatus.Success, q.PureQuadStatus);
            Assert.Equal(0, q.InvertedTriangles);
            Assert.Equal(0, q.FlippedQuads);
            Assert.True(q.Result.Validate().IsValid);
            PolyMeshMetrics m = PolyMeshMetrics.Compute(q.Result);
            output.WriteLine($"output vertices {q.Result.VertexCount}, quads {m.Quads}");
            Assert.True(q.Result.VertexCount >= 5000, "output vertices " + q.Result.VertexCount);
            Assert.Equal(1.0, m.QuadFraction);
            Assert.True(m.IsManifold);
            Assert.Equal(0, m.BoundaryVertices);
            Assert.Equal(2, m.EulerCharacteristic);
            for (int v = 0; v < q.Result.VertexCount; ++v) Assert.True(q.Result.GetVertex(v).IsFinite);
        }

        // ------------------------------------------------------------------------------------------ invariance and determinism

        // invariance over Similarity.All() of two callers on the nested dissection default (the ordering depends on the pattern only,
        // so the 2^k scales give the same bits: the distances scaled, the field the same); the other frames: the distances within the
        // input's rounding and the same singular faces
        [Fact]
        public void NestedDissectionDefault_GeodesicDistanceAndCrossField_Invariance()
        {
            DMesh3 input = Sphere(31);
            int src = input.VertexIndices().First();
            double[] geo(DMesh3 m) { var g = new MeshGeodesicDistance(m); Assert.True(g.Compute(new[] { src })); return (double[])g.Distance.Clone(); }
            CrossField field(DMesh3 m) { var cf = new CrossField(m); Assert.Equal(CrossFieldStatus.Success, cf.Compute()); return cf; }
            double[] d0 = geo(input);
            CrossField f0 = field(input);
            double[] a0 = input.VertexIndices().Select(f0.VertexAngle).ToArray();
            foreach (Similarity s in Similarity.All()) {
                DMesh3 m = Invariance.Transformed(input, s);
                double[] d = geo(m);
                CrossField f = field(m);
                // (in the rotated millimetre UTM frame the eight singular faces of the symmetric sphere move to neighbours, with
                // minimum degree as well: the input's rounding there, not the ordering)
                Assert.Equal(8, f.SingularFaces.Count);
                if (s != Similarity.RotatedUtmMillimetre) Assert.Equal(f0.SingularFaces, f.SingularFaces);
                double dd = 0;
                for (int v = 0; v < d0.Length; ++v) dd = Math.Max(dd, Math.Abs(d[v] / s.Scale - d0[v]));
                output.WriteLine($"{s.Name}: max |d / scale - d0| = {dd:E3}");
                // the input's coordinates rounded in the frame: 1e-6 of the sphere's size covers the rotated millimetre UTM frame
                Assert.True(dd <= 1e-6 * MaxAbs(d0), s.Name + ": " + dd);
                if (s.IsExact) {
                    for (int v = 0; v < d0.Length; ++v) Assert.Equal(d0[v] * s.Scale, d[v]);
                    Assert.True(SameBits(a0, input.VertexIndices().Select(f.VertexAngle).ToArray()), s.Name + ": field angles");
                }
            }
        }

        // the nested dissection ordering has parallel loops: the callers' results are the same bits serially (in the given order and
        // in an adversarial one), in parallel and on a repeated run
        [Fact]
        public void NestedDissectionDefault_Callers_SerialParallelAndRepeatedRuns_BitIdentical()
        {
            DMesh3 mesh = Sphere(31);
            int src = mesh.VertexIndices().First();
            double[] run() {
                var g = new MeshGeodesicDistance(mesh); Assert.True(g.Compute(new[] { src }));
                var cf = new CrossField(mesh); Assert.Equal(CrossFieldStatus.Success, cf.Compute());
                return g.Distance.Concat(mesh.VertexIndices().Select(cf.VertexAngle)).ToArray();
            }
            double[] par = run(), again = run(), ser, adv;
            gParallel.SerialOnThisThread = true;
            try {
                ser = run();
                gParallel.SerialOrderOnThisThread = 12345;
                adv = run();
            } finally { gParallel.SerialOrderOnThisThread = 0; gParallel.SerialOnThisThread = false; }
            Assert.True(SameBits(par, again), "repeated run");
            Assert.True(SameBits(par, ser), "serial");
            Assert.True(SameBits(par, adv), "adversarial order");
        }
    }
}
