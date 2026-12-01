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
    /// RemeshSizing.FromCurvature (Dunyach et al. 2013 sizing, graded): the formula, the crease rule, the grading, the gain on
    /// shapes of mixed curvature and none on shapes of constant largest curvature. Procedural inputs only.
    /// </summary>
    public class RemeshCurvatureSizingTests
    {
        readonly ITestOutputHelper output;
        public RemeshCurvatureSizingTests(ITestOutputHelper output) { this.output = output; }

        static double Dunyach(double eps, double k) => Math.Sqrt(6 * eps / k - 3 * eps * eps);

        static DMesh3 Sphere(double r, int n) => new Sphere3Generator_NormalizedCube() { Radius = r, EdgeVertices = n }.Generate().MakeDMesh();

        static DMesh3 Map(DMesh3 m, Func<Vector3d, Vector3d> f)
        {
            var c = new DMesh3(m);
            foreach (int v in c.VertexIndices()) c.SetVertex(v, f(c.GetVertex(v)));
            return c;
        }

        // a box with rounded edges and corners: cube grid points p -> clamp(p, -a, a) + r normalize(p - clamp(p, -a, a))
        static DMesh3 RoundedBox(int n, Vector3d a, double r)
        {
            DMesh3 g = new GridBox3Generator() { Box = new Box3d(Vector3d.Zero, a + new Vector3d(r, r, r)), EdgeVertices = n, NoSharedVertices = false }.Generate().MakeDMesh();
            return Map(g, p => {
                var c = new Vector3d(Math.Max(-a.x, Math.Min(a.x, p.x)), Math.Max(-a.y, Math.Min(a.y, p.y)), Math.Max(-a.z, Math.Min(a.z, p.z)));
                Vector3d d = p - c;
                return d.Length > 0 ? c + r * d.Normalized : p;
            });
        }

        static DMesh3 Torus(double R, double r, int nu, int nv)
        {
            var m = new DMesh3();
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    double u = 2 * Math.PI * i / nu, v = 2 * Math.PI * j / nv;
                    m.AppendVertex(new Vector3d((R + r * Math.Cos(v)) * Math.Cos(u), (R + r * Math.Cos(v)) * Math.Sin(u), r * Math.Sin(v)));
                }
            int id(int i, int j) => ((i % nu) * nv) + (j % nv);
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    m.AppendTriangle(id(i, j), id(i + 1, j), id(i + 1, j + 1));
                    m.AppendTriangle(id(i, j), id(i + 1, j + 1), id(i, j + 1));
                }
            return m;
        }

        static double[] Lengths(DMesh3 m, double eps) =>
            RemeshSizing.CurvatureLengths(m, eps, 1e-3 * m.CachedBounds.DiagonalLength, RemeshSizing.DefaultGradation,
                RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds);

        // a remesh of input with target length (and the field, if any), projected onto input, features kept, the safe preset
        static DMesh3 Remesh(DMesh3 input, double target, Func<Vector3d, double> field, int passes = 10)
        {
            DMesh3 m = new DMesh3(input);
            var r = new Remesher(m) { TargetEdgeLengthF = field };
            r.SetTargetEdgeLength(target);
            r.SetProjectionTarget(MeshProjectionTarget.Auto(input));
            MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 30);
            r.ApplySafePreset();
            for (int k = 0; k < passes; ++k) r.BasicRemeshPass();
            return m;
        }

        static DMesh3 SmallRoundedBox() => RoundedBox(17, new Vector3d(0.8, 0.5, 0.25), 0.25);
        static DMesh3 Ellipsoid() => Map(Sphere(1, 16), p => new Vector3d(p.x, 0.5 * p.y, 0.25 * p.z));

        /// <summary> on a sphere of radius r every vertex gets the formula's length for k = 1 / r (within the curvature estimate) </summary>
        [Fact]
        public void Sphere_LengthIsTheFormula()
        {
            DMesh3 s = Sphere(2, 24);
            double eps = 1e-3 * s.CachedBounds.DiagonalLength, expect = Dunyach(eps, 0.5);
            double[] L = Lengths(s, eps);
            foreach (int v in s.VertexIndices())
                Assert.True(Math.Abs(L[v] / expect - 1) < 0.05, $"{L[v] / expect}");
            var field = RemeshSizing.FromCurvature(s, eps);
            Vector3d p = s.GetTriCentroid(s.TriangleIndices().First());
            Assert.True(Math.Abs(field(p) / expect - 1) < 0.05);
            // oriented inward (both curvatures negative): the same lengths (the largest absolute curvature)
            DMesh3 inward = new DMesh3(s);
            inward.ReverseOrientation(false);
            double[] Li = Lengths(inward, eps);
            foreach (int v in s.VertexIndices())
                Assert.True(Math.Abs(Li[v] / L[v] - 1) < 1e-9, $"inward {Li[v] / L[v]}");
            // and minEdgeLength is a floor, of the vertex lengths too
            var floored = RemeshSizing.FromCurvature(s, eps, 2 * expect);
            Assert.True(Math.Abs(floored(p) / (2 * expect) - 1) < 1e-15, $"{floored(p) / (2 * expect)}");
            double[] Lf = RemeshSizing.CurvatureLengths(s, eps, 2 * expect, RemeshSizing.DefaultGradation, RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds);
            Assert.All(s.VertexIndices(), v => Assert.Equal(2 * expect, Lf[v]));
        }

        /// <summary>
        /// a capped cylinder: the rim vertices get the side's length (its patch, not the crease), the flat caps none of their own
        /// but the graded one (longer than the rim's by at most 0.3 per unit of edge path, so at the centre at most rim + 0.3 r)
        /// </summary>
        [Fact]
        public void Cylinder_RimFromTheSide_CapsGraded()
        {
            double r = 1;
            DMesh3 c = new CappedCylinderGenerator() { BaseRadius = (float)r, TopRadius = (float)r, Height = 2, Slices = 64, NoSharedVertices = false }.Generate().MakeDMesh();
            double eps = 1e-3 * c.CachedBounds.DiagonalLength, expect = Dunyach(eps, 1 / r);
            double[] L = Lengths(c, eps);
            int[] centres = c.VertexIndices().Where(v => new Vector2d(c.GetVertex(v).x, c.GetVertex(v).z).Length < 1e-9).ToArray();
            Assert.Equal(2, centres.Length);
            foreach (int v in c.VertexIndices()) {
                if (centres.Contains(v)) continue;
                Assert.True(Math.Abs(L[v] / expect - 1) < 0.1, $"rim {L[v] / expect}");
            }
            foreach (int v in centres)
                Assert.True(L[v] > expect && L[v] <= 1.1 * expect + RemeshSizing.DefaultGradation * r, $"centre {L[v]} rim {expect}");
        }

        /// <summary>
        /// a vertex on two curved patches gets the smaller of their lengths: a unit hemisphere joined at a crease (its equator)
        /// to a cap of a sphere of radius 2; the equator gets the hemisphere's length, whichever patch is found first
        /// (the triangles in both orders)
        /// </summary>
        [Fact]
        public void CreaseBetweenCurvedPatches_TheSmallerLength()
        {
            DMesh3 s = Sphere(1, 17);
            double h = Math.Sqrt(3);
            DMesh3 lens = Map(s, p => p.z >= 0 ? p : new Vector3d(p.x, p.y, -(Math.Sqrt(Math.Max(0, 4 - p.x * p.x - p.y * p.y)) - h)));
            // the triangles ordered hemisphere first, and cap first (the patches are found in triangle order)
            DMesh3 ordered(bool capFirst)
            {
                var o = new DMesh3();
                foreach (int v in lens.VertexIndices()) o.AppendVertex(lens.GetVertex(v));
                foreach (int t in lens.TriangleIndices().OrderBy(t => (lens.GetTriCentroid(t).z < 0) == capFirst ? 0 : 1).ThenBy(t => t))
                    o.AppendTriangle(lens.GetTriangle(t));
                return o;
            }
            double eps = 1e-3 * lens.CachedBounds.DiagonalLength, expect = Dunyach(eps, 1);
            foreach (DMesh3 m in new[] { ordered(false), ordered(true) }) {
                double[] L = Lengths(m, eps);
                int[] equator = m.VertexIndices().Where(v => m.GetVertex(v).z == 0).ToArray();
                Assert.True(equator.Length >= 16);
                foreach (int v in equator)
                    Assert.True(Math.Abs(L[v] / expect - 1) < 0.1, $"{L[v] / expect}");
            }
        }

        /// <summary>
        /// one smoothing round of the curvature before the lengths: on a sphere with vertices jittered by 5 % of the edge length,
        /// the 5 % shortest lengths stay within 15 % of the formula's (without it they drop to 80 %)
        /// </summary>
        [Fact]
        public void NoisyInput_LengthsSmoothed()
        {
            DMesh3 s = Sphere(1, 16);
            var rnd = new Random(3);
            double edge = 2.0 / 15;
            foreach (int v in s.VertexIndices()) s.SetVertex(v, s.GetVertex(v) * (1 + 0.05 * edge * (2 * rnd.NextDouble() - 1)));
            double eps = 1e-3 * s.CachedBounds.DiagonalLength;
            double[] L = Lengths(s, eps);
            var sorted = s.VertexIndices().Select(v => L[v]).OrderBy(x => x).ToList();
            Assert.True(sorted[sorted.Count / 20] / Dunyach(eps, 1) > 0.85, $"{sorted[sorted.Count / 20] / Dunyach(eps, 1)}");
        }

        /// <summary> a box: every patch is flat, no length anywhere (NaN: the remesher's global target) </summary>
        [Fact]
        public void FlatFaces_NoLength()
        {
            DMesh3 b = new GridBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(1, 0.6, 0.3)), EdgeVertices = 5, NoSharedVertices = false }.Generate().MakeDMesh();
            double[] L = Lengths(b, 1e-3);
            Assert.All(b.VertexIndices(), v => Assert.True(double.IsNaN(L[v])));
            var field = RemeshSizing.FromCurvature(b, 1e-3);
            Assert.True(double.IsNaN(field(new Vector3d(0.3, 0.1, 0.3))));
            // a remesh with it is the plain one, bit for bit
            Assert.Equal("", Invariance.Difference(Remesh(b, 0.2, null, 4), Remesh(b, 0.2, field, 4)));
        }

        /// <summary> the grading: along every edge the lengths differ by at most 0.3 times its length </summary>
        [Fact]
        public void Lengths_AreGraded()
        {
            DMesh3 m = SmallRoundedBox();
            double[] L = Lengths(m, 1e-3 * m.CachedBounds.DiagonalLength);
            int finite = 0;
            foreach (int e in m.EdgeIndices()) {
                Index2i ev = m.GetEdgeV(e);
                Assert.False(double.IsNaN(L[ev.a]) || double.IsNaN(L[ev.b]));
                double d = m.GetVertex(ev.a).Distance(m.GetVertex(ev.b));
                Assert.True(Math.Abs(L[ev.a] - L[ev.b]) <= RemeshSizing.DefaultGradation * d * (1 + 1e-12), $"{Math.Abs(L[ev.a] - L[ev.b]) / d}");
                finite++;
            }
            Assert.True(finite > 0);
            // and the fillets are finer than the faces
            Assert.True(m.VertexIndices().Max(v => L[v]) > 2 * m.VertexIndices().Min(v => L[v]));
        }

        /// <summary>
        /// the gain on mixed curvature: a rounded box (flat faces, round edges and corners) and an ellipsoid remeshed with the field
        /// (global target 10 % of the diagonal, maxDeviation 2e-3 of it) against uniform remeshes: under half the triangles of the uniform remesh at the
        /// field's smallest length, and a smaller Hausdorff distance than the uniform remesh with the same triangle count (its
        /// length sqrt(N_uniform / N_adaptive) times longer). All three are clean (RemeshCertificate), the first two within 5
        /// maxDeviation of the input. The measured deviation is about 3 to 5 times maxDeviation: the remesher splits only above 4/3 of
        /// the target ((4/3)^2 = 1.8 alone), and the curvature of a faceted input is estimated
        /// </summary>
        // Guide claim: remeshing-and-deformation#safeguards
        [Fact]
        public void MixedCurvature_RoundedBox_FewerTriangles_BetterThanUniformAtTheSameCount() => mixed_curvature("rounded box", SmallRoundedBox());

        /// <summary> as the rounded box: the ellipsoid 1 : 0.5 : 0.25 (its curvature varies smoothly from the tips to the flanks) </summary>
        [Fact]
        public void MixedCurvature_Ellipsoid_FewerTriangles_BetterThanUniformAtTheSameCount() => mixed_curvature("ellipsoid", Ellipsoid());

        void mixed_curvature(string name, DMesh3 input)
        {
            {
                double diag = input.CachedBounds.DiagonalLength, eps = 2e-3 * diag, lmax = 0.1 * diag;      // (2e-3: the uniform remeshes stay small)
                double[] L = Lengths(input, eps);
                double lu = Math.Min(lmax, input.VertexIndices().Min(v => L[v]));
                DMesh3 ad = Remesh(input, lmax, RemeshSizing.FromCurvature(input, eps), 5);
                DMesh3 un = Remesh(input, lu, null, 5);
                DMesh3 same = Remesh(input, lu * Math.Sqrt((double)un.TriangleCount / ad.TriangleCount), null, 5);
                double H(DMesh3 m, string what, double band)
                {
                    var c = RemeshCertificate.Compute(input, m, band);
                    Assert.True(c.Passed, $"{name} {what}: '{c.NotCleanReason}' {c.HausdorffResultToInput / eps} {c.HausdorffInputToResult / eps} {c.TopologyChanges}");
                    return Math.Max(c.HausdorffResultToInput, c.HausdorffInputToResult);
                }
                double hAd = H(ad, "adaptive", 5 * eps), hUn = H(un, "uniform", 5 * eps), hSame = H(same, "uniform, same count", 0);
                double ratio = (double)ad.TriangleCount / un.TriangleCount;
                output.WriteLine($"{name}: adaptive {ad.TriangleCount} H {hAd / eps:F2}; uniform {un.TriangleCount} H {hUn / eps:F2}; same count {same.TriangleCount} H {hSame / eps:F2} (eps)");
                Assert.True(ratio < 0.5, $"{name} {ratio}");
                Assert.True(Math.Abs((double)same.TriangleCount / ad.TriangleCount - 1) < 0.25, $"{name} counts {same.TriangleCount} {ad.TriangleCount}");
                Assert.True(hAd < hSame, $"{name} {hAd / hSame}");
            }
        }

        /// <summary>
        /// no gain where the largest curvature is the same everywhere: on a torus (the tube's curvature) the lengths are one
        /// length (within the curvature estimate), and the remesh has about the triangles of a uniform one at that length
        /// </summary>
        [Fact]
        public void ConstantLargestCurvature_NoGain()
        {
            DMesh3 t = Torus(1, 0.3, 48, 16);
            double eps = 1e-3 * t.CachedBounds.DiagonalLength;
            double[] L = Lengths(t, eps);
            double lo = t.VertexIndices().Min(v => L[v]), hi = t.VertexIndices().Max(v => L[v]);
            Assert.True(hi / lo < 1.15, $"{hi / lo}");
            DMesh3 ad = Remesh(t, 0.05 * t.CachedBounds.DiagonalLength, RemeshSizing.FromCurvature(t, eps), 6);
            DMesh3 un = Remesh(t, lo, null, 6);
            double ratio = (double)ad.TriangleCount / un.TriangleCount;
            Assert.True(ratio > 0.8 && ratio < 1.1, $"{ratio}");
            Assert.True(RemeshCertificate.Compute(t, ad, 5 * eps).Passed);
        }

        /// <summary>
        /// invariance over Similarity.All(): the lengths scale with the input (bit for bit at the 2^k scales, to rounding
        /// otherwise: 1e-4, the curvature estimate far from the origin), and a remesh with the field at the 2^k scales maps back to the unscaled one bit for bit
        /// </summary>
        [Fact]
        public void Invariance_OverSimilarities()
        {
            DMesh3 input = Map(Sphere(1, 10), p => new Vector3d(p.x, 0.5 * p.y, 0.25 * p.z));      // (coarse: 11 frames)
            double eps = 1e-3 * input.CachedBounds.DiagonalLength, lmax = 0.05 * input.CachedBounds.DiagonalLength;
            double[] L0 = Lengths(input, eps);
            DMesh3 r0 = Remesh(input, lmax, RemeshSizing.FromCurvature(input, eps), 2);
            // (2^-60 and 2^60 too: the crease test has no absolute epsilon)
            foreach (double f in new[] { Math.Pow(2, -60), Math.Pow(2, 60) }) {
                DMesh3 inF = Map(input, p => f * p);
                double[] LF = RemeshSizing.CurvatureLengths(inF, f * eps, 1e-3 * inF.CachedBounds.DiagonalLength,
                    RemeshSizing.DefaultGradation, RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds);
                foreach (int v in input.VertexIndices()) Assert.Equal(f * L0[v], LF[v]);
            }
            foreach (Similarity s in Similarity.All()) {
                DMesh3 inS = Invariance.Transformed(input, s);
                double[] L = RemeshSizing.CurvatureLengths(inS, s.ApplyLength(eps), 1e-3 * inS.CachedBounds.DiagonalLength,
                    RemeshSizing.DefaultGradation, RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds);
                foreach (int v in input.VertexIndices()) {
                    if (s.IsExact) Assert.Equal(s.ApplyLength(L0[v]), L[v]);
                    else Assert.True(Math.Abs(L[v] / s.ApplyLength(L0[v]) - 1) < 1e-4, $"{s.Name} {L[v] / s.ApplyLength(L0[v])}");
                }
                DMesh3 rS = Remesh(inS, s.ApplyLength(lmax), RemeshSizing.FromCurvature(inS, s.ApplyLength(eps)), 2);
                Assert.True(rS.IsClosed() && Invariance.AllFinite(rS), s.Name);
                if (s.IsExact) Assert.Equal("", Invariance.Difference(r0, Invariance.MappedBack(rS, s)));
            }
        }

        /// <summary> the field queried in parallel gives the serial values, and a second construction the same </summary>
        [Fact]
        public void Determinism_ParallelQueriesEqualSerial()
        {
            DMesh3 input = SmallRoundedBox();
            double eps = 1e-3 * input.CachedBounds.DiagonalLength;
            var f = RemeshSizing.FromCurvature(input, eps);
            var g = RemeshSizing.FromCurvature(input, eps);
            var pts = input.TriangleIndices().Select(t => input.GetTriCentroid(t) * 1.01).ToArray();
            double[] ser = pts.Select(p => f(p)).ToArray();
            double[] par = new double[pts.Length];
            gParallel.ForEach(Interval1i.Range(pts.Length), i => par[i] = f(pts[i]));
            for (int i = 0; i < pts.Length; ++i) {
                Assert.Equal(BitConverter.DoubleToInt64Bits(ser[i]), BitConverter.DoubleToInt64Bits(par[i]));
                Assert.Equal(BitConverter.DoubleToInt64Bits(ser[i]), BitConverter.DoubleToInt64Bits(g(pts[i])));
            }
        }

        /// <summary>
        /// reuse: one field drives two remeshers alike (it keeps no state), and passes split over two runs on one remesher
        /// equal the same number in one; the input given to the field may change afterwards (it is copied)
        /// </summary>
        [Fact]
        public void Reuse_OneFieldTwoRuns()
        {
            DMesh3 input = Ellipsoid();
            double eps = 1e-3 * input.CachedBounds.DiagonalLength, lmax = 0.05 * input.CachedBounds.DiagonalLength;
            DMesh3 scratch = new DMesh3(input);
            var f = RemeshSizing.FromCurvature(scratch, eps);
            foreach (int v in scratch.VertexIndices()) scratch.SetVertex(v, 2 * scratch.GetVertex(v));
            DMesh3 a = Remesh(input, lmax, f, 4), b = Remesh(input, lmax, f, 4);
            Assert.Equal("", Invariance.Difference(a, b));
            DMesh3 m = new DMesh3(input);
            var r = new Remesher(m) { TargetEdgeLengthF = f };
            r.SetTargetEdgeLength(lmax);
            r.SetProjectionTarget(MeshProjectionTarget.Auto(input));
            MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 30);
            r.ApplySafePreset();
            for (int k = 0; k < 2; ++k) r.BasicRemeshPass();
            for (int k = 0; k < 2; ++k) r.BasicRemeshPass();
            Assert.Equal("", Invariance.Difference(a, m));
            Assert.Equal("", RemeshCertificate.Compute(input, m, 5 * eps).NotCleanReason);
        }

        /// <summary>
        /// no length where the curvature radius is at most maxDeviation (any triangle on it is within it): a unit sphere with
        /// maxDeviation 1.5 gets none; just below the radius the length is at least sqrt(3) maxDeviation (also with no floor)
        /// </summary>
        [Fact]
        public void RadiusBelowTheDeviation_NoLength()
        {
            DMesh3 s = Sphere(1, 12);
            double[] none = RemeshSizing.CurvatureLengths(s, 1.5, 0, RemeshSizing.DefaultGradation, RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds);
            Assert.All(s.VertexIndices(), v => Assert.True(double.IsNaN(none[v])));
            double eps = 0.9;
            double[] L = RemeshSizing.CurvatureLengths(s, eps, 0, RemeshSizing.DefaultGradation, RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds);
            Assert.All(s.VertexIndices(), v => Assert.True(double.IsNaN(L[v]) || L[v] >= Math.Sqrt(3) * eps * (1 - 1e-12), $"{L[v] / eps}"));
            // the formula near its end, where the -3 eps^2 term matters: sqrt(6 0.9 - 3 0.81) = 1.723 on the unit sphere (without
            // the term it would be 2.32); on a finer sphere within the curvature estimate
            DMesh3 fine = Sphere(1, 24);
            double[] Lf = RemeshSizing.CurvatureLengths(fine, eps, 0, RemeshSizing.DefaultGradation, RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds);
            Assert.All(fine.VertexIndices(), v => Assert.True(Math.Abs(Lf[v] / Math.Sqrt(6 * eps - 3 * eps * eps) - 1) < 0.06, $"{Lf[v]}"));
        }

        /// <summary>
        /// a vertex with a coordinate that is not finite is left out (its length NaN), and the others are as without it: the
        /// grading neither passes through it nor loops on it
        /// </summary>
        [Fact]
        public void NonFiniteVertex_LeftOut()
        {
            DMesh3 s = Sphere(1, 12);
            double eps = 1e-3 * s.CachedBounds.DiagonalLength;
            double[] clean = Lengths(s, eps);
            int bad = s.VertexIndices().Skip(s.VertexCount / 2).First();
            foreach (double x in new[] { double.NaN, double.PositiveInfinity }) {
                DMesh3 m = new DMesh3(s);
                m.SetVertex(bad, new Vector3d(x, 0, 0));
                double[] L = RemeshSizing.CurvatureLengths(m, eps, 1e-3 * s.CachedBounds.DiagonalLength, RemeshSizing.DefaultGradation,
                    RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds);
                Assert.True(double.IsNaN(L[bad]));
                int finite = m.VertexIndices().Count(v => v != bad && L[v] > 0 && L[v] < double.PositiveInfinity);
                Assert.True(finite > 0.9 * (m.VertexCount - 1), $"{finite}");
                // the field at a point of the sphere is the clean field's (the default floor from the finite vertices' bounds)
                var f = RemeshSizing.FromCurvature(m, eps);
                var g = RemeshSizing.FromCurvature(s, eps);
                int t = m.TriangleIndices().First(tt => { Index3i tv = m.GetTriangle(tt); return tv.a != bad && tv.b != bad && tv.c != bad; });
                Vector3d p = s.GetTriCentroid(t);
                Assert.True(f(p) > 0 && f(p) < double.PositiveInfinity, $"{x}: {f(p)}");
                Assert.True(Math.Abs(f(p) / g(p) - 1) < 0.1, $"{x}: {f(p)} {g(p)}");
            }
        }

        /// <summary>
        /// a faceted input whose every edge is a crease (a zigzag of 20000 triangles) costs the size of the mesh, not patches
        /// times vertices: no length anywhere, in well under a second
        /// </summary>
        [Fact]
        public void FacetedInput_LinearCost()
        {
            int n = 100;
            var m = new DMesh3();
            for (int i = 0; i <= n; ++i)
                for (int j = 0; j <= n; ++j)
                    m.AppendVertex(new Vector3d(i, j, ((i + j) % 2) * 2.0));
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    int a = i * (n + 1) + j, b = a + n + 1;
                    m.AppendTriangle(a, b, b + 1); m.AppendTriangle(a, b + 1, a + 1);
                }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double[] L = Lengths(m, 1e-3 * m.CachedBounds.DiagonalLength);
            double t = sw.Elapsed.TotalSeconds;
            Assert.All(m.VertexIndices(), v => Assert.True(double.IsNaN(L[v])));
            Assert.True(t < 1.0, $"{t} s");
        }

        /// <summary>
        /// the cost after one big patch: a smooth sphere (one patch of 15002 vertices) first, then 15000 small patches (pairs
        /// of triangles in one tilted plane, each its own component). The work is counted: one curvature run over all
        /// patches, and the vertex map reset through each patch's own vertices (at most the patches' vertices in all, not
        /// patches times the largest patch). No wall time (#1933: a ratio of times failed under load): the counts of both together are
        /// the sum of the parts, and the map resets are counted in the reset loop, so a reset of the whole map per patch (15001 x
        /// 75002 entries) shows in them. Only these two are counted: quadratic work elsewhere (in the patch search, the fill of a
        /// patch or the gradient limiting) is not seen by this test
        /// </summary>
        [Fact]
        public void BigPatchThenManySmall_LinearCost()
        {
            DMesh3 sphere = Sphere(1, 51);
            var small = new DMesh3();
            double z = Math.Tan(10 * Math.PI / 180);
            for (int i = 0; i < 15000; ++i) {
                double x0 = 3 + (i % 200) * 0.02, y0 = (i / 200) * 0.02;
                int a = small.AppendVertex(new Vector3d(x0, y0, 0)), b = small.AppendVertex(new Vector3d(x0 + 0.01, y0, z * 0.005));
                int c = small.AppendVertex(new Vector3d(x0, y0 + 0.01, 0)), d = small.AppendVertex(new Vector3d(x0 + 0.01, y0 + 0.01, z * 0.005));
                small.AppendTriangle(a, b, d); small.AppendTriangle(a, d, c);
            }
            var both = new DMesh3(sphere);
            new MeshEditor(both).AppendMesh(small);
            RemeshSizing.CurvatureStats Stats(DMesh3 m, out double[] L)
            {
                var st = new RemeshSizing.CurvatureStats();
                L = RemeshSizing.CurvatureLengths(m, 1e-3, 1e-3 * m.CachedBounds.DiagonalLength, RemeshSizing.DefaultGradation,
                    RemeshSizing.DefaultCreaseAngleDegrees, RemeshSizing.DefaultSmoothingRounds, st);
                return st;
            }
            var stats = Stats(both, out double[] L);
            var sBig = Stats(sphere, out _);
            var sSmall = Stats(small, out _);
            Assert.True(L[0] > 0, "the sphere has lengths");
            Assert.Equal(15001, stats.Patches);
            Assert.Equal(1, stats.CurvatureRuns);
            Assert.Equal(sphere.VertexCount + small.VertexCount, stats.PatchVertices);
            // the sum of the parts: the patches and their vertices; the resets are the small patches' own plus the sphere's vertices
            // once (the map is reset through the previous patch only; the sphere alone, one patch, resets nothing)
            Assert.Equal(sBig.Patches + sSmall.Patches, stats.Patches);
            Assert.Equal(sBig.PatchVertices + sSmall.PatchVertices, stats.PatchVertices);
            Assert.Equal(0, sBig.MapResets);
            Assert.Equal(sSmall.MapResets + sphere.VertexCount, stats.MapResets);
            Assert.True(stats.MapResets <= stats.PatchVertices, $"{stats.MapResets} resets for {stats.PatchVertices} patch vertices");
        }

        /// <summary> two components, one curved and one flat: the flat one keeps no length (NaN), the curved one has its own </summary>
        [Fact]
        public void FlatComponent_KeepsNoLength()
        {
            DMesh3 sphere = Sphere(1, 12);
            DMesh3 box = new GridBox3Generator() { Box = new Box3d(new Vector3d(5, 0, 0), new Vector3d(1, 1, 1)), EdgeVertices = 4, NoSharedVertices = false }.Generate().MakeDMesh();
            var m = new DMesh3();
            var ed = new MeshEditor(m);
            ed.AppendMesh(sphere); ed.AppendMesh(box);
            double eps = 1e-3 * m.CachedBounds.DiagonalLength;
            double[] L = Lengths(m, eps);
            int sphereCount = sphere.VertexCount;
            Assert.All(m.VertexIndices().Where(v => v < sphereCount), v => Assert.True(L[v] > 0));
            Assert.All(m.VertexIndices().Where(v => v >= sphereCount), v => Assert.True(double.IsNaN(L[v])));
        }

        /// <summary> the arguments: null, a band that is not finite and positive, an empty mesh; an open surface works </summary>
        [Fact]
        public void Arguments_AndOpenInput()
        {
            Assert.Throws<ArgumentNullException>(() => RemeshSizing.FromCurvature(null, 1e-3));
            foreach (double bad in new[] { 0, -1e-3, double.NaN, double.PositiveInfinity })
                Assert.Throws<ArgumentOutOfRangeException>(() => RemeshSizing.FromCurvature(Sphere(1, 6), bad));
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                Assert.Throws<ArgumentOutOfRangeException>(() => RemeshSizing.FromCurvature(Sphere(1, 6), 1e-3, bad));
            Assert.NotNull(RemeshSizing.FromCurvature(Sphere(1, 6), 1e-3, 0));      // (0: no floor; the smallest length is sqrt(3) eps)
            Assert.Null(RemeshSizing.FromCurvature(new DMesh3(), 1e-3));
            // an open hemisphere: its boundary is a patch border, the lengths are the sphere's
            DMesh3 s = Sphere(1, 16);
            foreach (int t in s.TriangleIndices().ToList())
                if (s.GetTriCentroid(t).z < 0) s.RemoveTriangle(t);
            Assert.True(s.MaxVertexID > s.VertexCount, "vertex ids with gaps (not compacted)");
            Assert.False(s.IsClosed());
            double eps = 1e-3 * s.CachedBounds.DiagonalLength;
            double[] L = Lengths(s, eps);
            int ok = s.VertexIndices().Count(v => Math.Abs(L[v] / Dunyach(eps, 1) - 1) < 0.1);
            Assert.True(ok > 0.9 * s.VertexCount, $"{ok} of {s.VertexCount}");
        }
    }
}
