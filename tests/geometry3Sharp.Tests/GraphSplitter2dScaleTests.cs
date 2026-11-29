using System;
using System.Collections.Generic;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1847: GraphSplitter2d.OnVertexTol was an absolute MathUtil.Epsilonf (1.2e-7), so at a small scale a line that passes 5e-5 of the domain
    /// next to a grid column counted as through the column's vertices and was not inserted (a 5 x 5 grid of the unit square at 2^-10 or 1e-3:
    /// 36 vertices / 60 edges instead of 42 / 71). Now the default (NaN) is relative to the graph: Epsilonf times 2^e, e the binary exponent of the
    /// larger side of the bounding box, at least 16 rounding units of the largest coordinate; a finite value is absolute as in 1.0.324.
    /// </summary>
    public class GraphSplitter2dScaleTests
    {
        // an n x n grid of cells over [0, size]^2 (vertices row by row, edges between neighbours), mapped by f
        static DGraph2 Grid(int n, double size, Func<Vector2d, Vector2d> f) => Grid(n, size, size, f);

        static DGraph2 Grid(int n, double width, double height, Func<Vector2d, Vector2d> f)
        {
            var g = new DGraph2();
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i)
                    g.AppendVertex(f(new Vector2d(width * i / n, height * j / n)));
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) {
                    int v = j * (n + 1) + i;
                    if (i < n) g.AppendEdge(v, v + 1);
                    if (j < n) g.AppendEdge(v, v + n + 1);
                }
            return g;
        }

        static Vector2d Direction2d(Similarity s, Vector2d d)
        {
            Vector3d r = s.ApplyDirection(new Vector3d(d.x, d.y, 0));
            return new Vector2d(r.x, r.y);
        }

        // the vertices (bits, divided by an exact scale) and the edges (ends and groups) in id order
        static void AssertSameGraph(DGraph2 a, DGraph2 b, double scale, string what)
        {
            Assert.True(a.VertexCount == b.VertexCount && a.EdgeCount == b.EdgeCount, what + ": " + b.VertexCount + " / " + b.EdgeCount);
            Assert.Equal(a.MaxVertexID, b.MaxVertexID);
            Assert.Equal(a.MaxEdgeID, b.MaxEdgeID);
            for (int v = 0; v < a.MaxVertexID; ++v) {
                Assert.Equal(a.IsVertex(v), b.IsVertex(v));
                if (!a.IsVertex(v)) continue;
                Vector2d p = a.GetVertex(v), q = b.GetVertex(v) / scale;
                Assert.True(BitConverter.DoubleToInt64Bits(p.x) == BitConverter.DoubleToInt64Bits(q.x) && BitConverter.DoubleToInt64Bits(p.y) == BitConverter.DoubleToInt64Bits(q.y), what + ": vertex " + v);
            }
            for (int e = 0; e < a.MaxEdgeID; ++e) {
                Assert.Equal(a.IsEdge(e), b.IsEdge(e));
                if (a.IsEdge(e)) Assert.Equal(a.GetEdge(e), b.GetEdge(e));
            }
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names2D();

        // the repro of the issue in every frame of All2D: the line is inserted (42 / 71), and under 2^k it is the same graph bit for bit
        [Theory, MemberData(nameof(Frames))]
        public void LineNextToAGridColumn_IsInsertedInEveryFrame(string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            DGraph2 g = Grid(5, 1, sim.Apply2d);
            new GraphSplitter2d(g).InsertLine(new Line2d(sim.Apply2d(new Vector2d(0.2 + 5e-5, 0)), Direction2d(sim, new Vector2d(0, 1))));
            Assert.True(g.VertexCount == 42 && g.EdgeCount == 71, frame + ": " + g.VertexCount + " / " + g.EdgeCount);
            if (sim.IsExact) {
                DGraph2 unit = Grid(5, 1, p => p);
                new GraphSplitter2d(unit).InsertLine(new Line2d(new Vector2d(0.2 + 5e-5, 0), new Vector2d(0, 1)));
                AssertSameGraph(unit, g, sim.Scale, frame);
            }
        }

        // a line exactly through a grid column (its vertices lie on the line up to the rounding of the frame): the same graph as at unit scale in
        // every frame. Far from the origin at a small scale (rotated, 1e-3, UTM) the rounding of the coordinates (1e-9) is above Epsilonf * 2^-10,
        // and only the floor of 16 rounding units of the largest coordinate keeps these vertices on the line
        [Theory, MemberData(nameof(Frames))]
        public void LineThroughAGridColumn_HasTheSameSplitsInEveryFrame(string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            DGraph2 unit = Grid(5, 1, p => p);
            new GraphSplitter2d(unit).InsertLine(new Line2d(new Vector2d(0.4, 0), new Vector2d(0, 1)));
            DGraph2 g = Grid(5, 1, sim.Apply2d);
            new GraphSplitter2d(g).InsertLine(new Line2d(sim.Apply2d(new Vector2d(0.4, 0)), Direction2d(sim, new Vector2d(0, 1))));
            Assert.True(g.VertexCount == unit.VertexCount && g.EdgeCount == unit.EdgeCount, frame + ": " + g.VertexCount + " / " + g.EdgeCount + " against " + unit.VertexCount + " / " + unit.EdgeCount);
        }

        // lines exactly along a grid column and a grid row (the parallel-edge case) and through the cells: the same splits at 2^-30, 2^-10, 2^10
        // and 2^30 as at unit scale, bit for bit
        [Theory]
        [InlineData(-30)]
        [InlineData(-10)]
        [InlineData(10)]
        [InlineData(30)]
        public void LineAlongAGridColumn_IsTheSameGraphAtEveryPowerOfTwo(int k)
        {
            double s = Math.Pow(2, k);
            DGraph2 unit = Grid(5, 1, p => p);
            new GraphSplitter2d(unit).InsertLine(new Line2d(new Vector2d(0.4, 0), new Vector2d(0, 1)));
            new GraphSplitter2d(unit).InsertLine(new Line2d(new Vector2d(0, 0.35), new Vector2d(1, 0)));
            DGraph2 g = Grid(5, 1, p => p * s);
            new GraphSplitter2d(g).InsertLine(new Line2d(new Vector2d(0.4, 0) * s, new Vector2d(0, 1)));
            new GraphSplitter2d(g).InsertLine(new Line2d(new Vector2d(0, 0.35) * s, new Vector2d(1, 0)));
            AssertSameGraph(unit, g, s, "2^" + k);
        }

        // the pin: a graph whose larger side is in [1, 2) gets exactly the 1.0.324 tolerance, so its output is the same as with the old absolute
        // default set explicitly (lines through vertices, within 1e-8 of a vertex, along edges, oblique; and a graph far from the origin)
        [Theory]
        [InlineData(1.0, 0.0)]
        [InlineData(1.5, 0.0)]
        [InlineData(1.999, 0.0)]
        [InlineData(1.25, 632117.25)]
        public void UnitSizeGraph_IsUnchangedAgainstTheOldAbsoluteDefault(double size, double offset)
        {
            var lines = new[] {
                new Line2d(new Vector2d(offset + 0.2 * size, offset), new Vector2d(0, 1)),                          // through a column of vertices
                new Line2d(new Vector2d(offset + 0.4 * size + 5e-8, offset), new Vector2d(0, 1)),                   // within the tolerance of a column
                new Line2d(new Vector2d(offset + 0.6 * size + 5e-5, offset), new Vector2d(0, 1)),                   // well outside it
                new Line2d(new Vector2d(offset + 0.8 * size + 1.5e-7, offset), new Vector2d(0, 1)),                 // between Epsilonf and 2 Epsilonf
                new Line2d(new Vector2d(offset, offset + 0.3 * size), new Vector2d(0.6, 0.8)),                       // oblique
                new Line2d(new Vector2d(offset, offset + 0.8 * size), new Vector2d(1, 0)),                           // along a row of edges
            };
            DGraph2 now = Grid(5, size, p => p + new Vector2d(offset, offset)), old = Grid(5, size, p => p + new Vector2d(offset, offset));
            foreach (Line2d line in lines) {
                new GraphSplitter2d(now).InsertLine(line);
                new GraphSplitter2d(old) { OnVertexTol = MathUtil.Epsilonf }.InsertLine(line);
            }
            Assert.True(now.EdgeCount > Grid(5, size, p => p).EdgeCount);
            AssertSameGraph(old, now, 1, "size " + size + ", offset " + offset);
        }

        // the larger side decides: a grid 0.5 wide and 1.5 high (larger side in [1, 2)) gets Epsilonf, so a column 8e-8 from a vertical line is on it
        // (as with the old default; by the width alone the tolerance would be half of it)
        [Fact]
        public void NarrowGraph_UsesItsLargerSide()
        {
            var line = new Line2d(new Vector2d(0.2 + 8e-8, 0), new Vector2d(0, 1));
            DGraph2 now = Grid(5, 0.5, 1.5, p => p), old = Grid(5, 0.5, 1.5, p => p);
            new GraphSplitter2d(now).InsertLine(line);
            new GraphSplitter2d(old) { OnVertexTol = MathUtil.Epsilonf }.InsertLine(line);
            AssertSameGraph(old, now, 1, "0.5 x 1.5");
            var half = Grid(5, 0.5, 1.5, p => p);
            new GraphSplitter2d(half) { OnVertexTol = 0.5 * MathUtil.Epsilonf }.InsertLine(line);
            Assert.NotEqual(half.VertexCount, now.VertexCount);         // (the case tells the two apart)
        }

        // a finite OnVertexTol is an absolute distance, as in 1.0.324: the old default set explicitly drops the line at 2^-10 (the defect of the
        // issue, kept for a caller who asks for it); the default inserts it
        [Fact]
        public void ExplicitTolerance_IsAbsolute()
        {
            double s = 1.0 / 1024;
            var line = new Line2d(new Vector2d(0.2 + 5e-5, 0) * s, new Vector2d(0, 1));
            DGraph2 g = Grid(5, 1, p => p * s);
            new GraphSplitter2d(g) { OnVertexTol = MathUtil.Epsilonf }.InsertLine(line);
            Assert.Equal(36, g.VertexCount);
            Assert.Equal(60, g.EdgeCount);
            DGraph2 h = Grid(5, 1, p => p * s);
            var splitter = new GraphSplitter2d(h);
            Assert.True(double.IsNaN(splitter.OnVertexTol));
            splitter.InsertLine(line);
            Assert.Equal(42, h.VertexCount);
            Assert.Equal(71, h.EdgeCount);
        }

        // reuse: one splitter inserts two lines one after the other; the tolerance follows the graph as it grows, the second insert of the same
        // line changes nothing
        [Fact]
        public void Splitter_IsReusable()
        {
            DGraph2 g = Grid(5, 1, p => p / 1024);
            var splitter = new GraphSplitter2d(g);
            var line = new Line2d(new Vector2d(0.2 + 5e-5, 0) / 1024, new Vector2d(0, 1));
            splitter.InsertLine(line);
            int v = g.VertexCount, e = g.EdgeCount;
            splitter.InsertLine(line);
            Assert.Equal(v, g.VertexCount);
            Assert.Equal(e, g.EdgeCount);
        }
    }
}
