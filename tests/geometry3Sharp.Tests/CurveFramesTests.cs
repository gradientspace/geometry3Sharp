using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Invariance of the 2D curve and graph helpers over Similarity.All2D() (scale and position matrix,
    /// docs/qa/scale-position-matrix.md, area 3): 2^k frames bit for bit (mapped back), the others within a tolerance
    /// derived from the coordinate resolution. Inputs are mapped with Apply2d, results back with Inverse2d.
    /// </summary>
    public class CurveFramesTests
    {
        static List<Vector2d> NoisyCircle(int n)
        {
            var pts = new List<Vector2d>();
            for (int i = 0; i < n; ++i) {
                double a = 2 * Math.PI * i / n, r = 1 + 0.03 * Math.Sin(7 * a + 0.3) + 0.01 * Math.Cos(17 * a);
                pts.Add(new Vector2d(r * Math.Cos(a), r * Math.Sin(a)));
            }
            return pts;
        }

        static double Tol(Similarity s, int terms = 1) => terms * 16 * s.Resolution(2);

        static void AssertSame(IList<Vector2d> reference, IEnumerable<Vector2d> result, Similarity s, string what, int terms = 1, bool bitForBit = true)
        {
            Vector2d[] back = result.Select(p => s.Inverse2d(p)).ToArray();
            Assert.Equal(reference.Count, back.Length);
            for (int i = 0; i < back.Length; ++i) {
                if (s.IsExact && bitForBit)
                    Assert.True(back[i] == reference[i], $"{s.Name} {what}[{i}]: {back[i]} vs {reference[i]}");
                else
                    Assert.True(back[i].Distance(reference[i]) <= Tol(s, terms), $"{s.Name} {what}[{i}]: {back[i]} vs {reference[i]}");
            }
        }

        // ---- PolySimplification2 ------------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void PolySimplification2_AllSimilarities_SameVertices(string name)
        {
            Similarity s = Similarity.ByName(name);
            List<Vector2d> pts = NoisyCircle(80);
            var reference = new PolySimplification2(new Polygon2d(pts)) { SimplifyDeviationThreshold = 0.02, StraightLineDeviationThreshold = 0.005, PreserveStraightSegLen = 0.5 };
            reference.Simplify();
            Assert.InRange(reference.Result.Count, 8, 79);

            var simp = new PolySimplification2(new Polygon2d(pts.Select(p => s.Apply2d(p)).ToArray())) { SimplifyDeviationThreshold = 0.02 * s.Scale, StraightLineDeviationThreshold = 0.005 * s.Scale, PreserveStraightSegLen = 0.5 * s.Scale };
            simp.Simplify();
            AssertSame(reference.Result, simp.Result, s, "vertex");
        }

        [Fact]
        public void PolySimplification2_SimplifyTwiceOnOneInstance_GivesTheFreshResult()
        {
            var simp = new PolySimplification2(new Polygon2d(NoisyCircle(80))) { SimplifyDeviationThreshold = 0.02, StraightLineDeviationThreshold = 0.005, PreserveStraightSegLen = 0.5 };
            simp.Simplify();
            Vector2d[] first = simp.Result.ToArray();
            simp.Simplify();
            Assert.Equal(first, simp.Result.ToArray());
        }

        // ---- CurveUtils2 --------------------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void CurveUtils2_SplitToTargetLength_AllSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            List<Vector2d> pts = NoisyCircle(12);
            Polygon2d reference = CurveUtils2.SplitToTargetLength(new Polygon2d(pts), 0.2);
            Polygon2d split = CurveUtils2.SplitToTargetLength(new Polygon2d(pts.Select(p => s.Apply2d(p)).ToArray()), 0.2 * s.Scale);
            Assert.True(reference.VertexCount > 12);
            AssertSame(reference.Vertices, split.Vertices, s, "vertex");
        }

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void CurveUtils2_LaplacianSmooth_AllSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            List<Vector2d> pts = NoisyCircle(40);
            var reference = new List<Vector2d>(pts);
            CurveUtils2.LaplacianSmooth(reference, 0.5, 5, true, true);
            var moved = pts.Select(p => s.Apply2d(p)).ToList();
            CurveUtils2.LaplacianSmooth(moved, 0.5, 5, true, true);
            AssertSame(reference, moved, s, "vertex", 8);
        }

        // ---- CurveSampler2 ------------------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void CurveSampler2_SampleArcLen_AllSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            // a quarter arc (only the radius, centre and the angles are in the frame; the arc stays an arc in the plane for the rotation about z)
            var reference = new Arc2d(new Vector2d(0.25, -0.5), 1.5, 10, 100);
            VectorArray2d refPts = CurveSampler2.SampleArcLen(reference, 0.1);
            Assert.True(refPts.Count > 10);
            var moved = new Arc2d(s.Apply2d(reference.Center), 1.5 * s.Scale, 10 + s.Angle2d * 180 / Math.PI, 100 + s.Angle2d * 180 / Math.PI);
            VectorArray2d pts = CurveSampler2.SampleArcLen(moved, 0.1 * s.Scale);
            AssertSame(refPts.AsVector2d().ToList(), pts.AsVector2d().ToList(), s, "sample", 8);
        }

        // ---- BiArcFit2 ----------------------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void BiArcFit2_AllSimilarities_InterpolatesTheEndsAndTangents(string name)
        {
            Similarity s = Similarity.ByName(name);
            Vector2d p1 = new Vector2d(0, 0), t1 = new Vector2d(1, 0.3).Normalized, p2 = new Vector2d(1.2, 0.8), t2 = new Vector2d(0.2, 1).Normalized;
            var reference = new BiArcFit2(p1, t1, p2, t2);
            Assert.False(reference.Arc1IsSegment && reference.Arc2IsSegment);

            Vector2d rot(Vector2d v) => (s.Apply2d(v) - s.Apply2d(Vector2d.Zero)).Normalized;
            var fit = new BiArcFit2(s.Apply2d(p1), rot(t1), s.Apply2d(p2), rot(t2));
            Assert.Equal(reference.Arc1IsSegment, fit.Arc1IsSegment);
            Assert.Equal(reference.Arc2IsSegment, fit.Arc2IsSegment);
            double tol = s.Scale * 1e-6 + Tol(s, 4);
            // the curve starts at point 1 and ends at point 2, with the given tangents
            Assert.True(fit.Curve1.SampleT(0).Distance(s.Apply2d(p1)) <= tol, s.Name + ": start");
            Assert.True(fit.Curve2.SampleT(1).Distance(s.Apply2d(p2)) <= tol, s.Name + ": end");
            Assert.True(fit.NearestPoint(s.Apply2d(p1)).Distance(s.Apply2d(p1)) <= tol, s.Name);
            Assert.True(Math.Abs(fit.Distance(s.Apply2d(p2))) <= tol, s.Name);
            // same curve as in the identity frame
            Vector2d[] ref5 = Enumerable.Range(0, 5).Select(i => reference.Curve1.SampleT(i / 4.0)).ToArray();
            Vector2d[] got5 = Enumerable.Range(0, 5).Select(i => fit.Curve1.SampleT(i / 4.0)).ToArray();
            AssertSame(ref5, got5, s, "arc1", 64, false);       // the tangents are renormalized after the map: not bit for bit
        }

        // ---- GraphSplitter2d ----------------------------------------------------------------------------------------------

        static DGraph2 GridGraph(Similarity s, int n)
        {
            var g = new DGraph2();
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i)
                    g.AppendVertex(s.Apply2d(new Vector2d(i / (double)n, j / (double)n)));
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) {
                    int v = j * (n + 1) + i;
                    if (i < n) g.AppendEdge(v, v + 1, 0);
                    if (j < n) g.AppendEdge(v, v + n + 1, 0);
                }
            return g;
        }

        // the same counts, and every vertex of the identity run has a vertex of the other run within the tolerance
        static void AssertSameGraph(DGraph2 reference, DGraph2 graph, Similarity s)
        {
            Assert.Equal(reference.VertexCount, graph.VertexCount);
            Assert.Equal(reference.EdgeCount, graph.EdgeCount);
            Vector2d[] back = graph.Vertices().Select(p => s.Inverse2d(p)).ToArray();
            foreach (Vector2d p in reference.Vertices())
                Assert.True(back.Min(q => q.Distance(p)) <= Tol(s, 4), $"{s.Name}: no vertex near {p}");
        }

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void GraphSplitter2d_AllSimilarities_SameSplit(string name)
        {
            Similarity s = Similarity.ByName(name);
            // a general line (a line that passes 5e-5 next to a vertex is #1847: OnVertexTol is absolute)
            foreach (var l in new[] { (o: new Vector2d(0.1, 0.13), d: new Vector2d(1, 0.4).Normalized) }) {
                DGraph2 reference = GridGraph(Similarity.Identity, 5);
                new GraphSplitter2d(reference).InsertLine(new Line2d(l.o, l.d));
                Assert.True(reference.VertexCount > 36);

                DGraph2 graph = GridGraph(s, 5);
                new GraphSplitter2d(graph).InsertLine(new Line2d(s.Apply2d(l.o), (s.Apply2d(l.o + l.d) - s.Apply2d(l.o)).Normalized));
                AssertSameGraph(reference, graph, s);
                Assert.True(graph.CheckValidity(), s.Name);
            }
        }

        // ---- DGraph2Util --------------------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void DGraph2Util_ExtractAndChain_AllSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            Func<Similarity, DGraph2> build = sim => {
                var g = new DGraph2();
                Vector2d[] p = { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1.5), new Vector2d(2, 0.5), new Vector2d(3, 0.2) };
                foreach (var v in p) g.AppendVertex(sim.Apply2d(v));
                g.AppendEdge(0, 1, 0); g.AppendEdge(1, 2, 0); g.AppendEdge(2, 3, 0);     // an open path
                g.AppendEdge(4, 5, 0);                                                    // a second, separate path
                return g;
            };
            DGraph2Util.Curves reference = DGraph2Util.ExtractCurves(build(Similarity.Identity));
            DGraph2Util.Curves c = DGraph2Util.ExtractCurves(build(s));
            Assert.Equal(reference.Paths.Count, c.Paths.Count);
            Assert.Equal(reference.Loops.Count, c.Loops.Count);
            DGraph2Util.ChainOpenPaths(c);
            DGraph2Util.ChainOpenPaths(reference);
            Assert.Equal(reference.Paths.Count, c.Paths.Count);
            for (int i = 0; i < c.Paths.Count; ++i)
                AssertSame(reference.Paths[i].Vertices, c.Paths[i].Vertices, s, "path " + i);
        }
    }
}
