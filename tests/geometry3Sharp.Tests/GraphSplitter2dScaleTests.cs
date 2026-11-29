using System;
using System.Collections.Generic;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1847: GraphSplitter2d.OnVertexTol is an absolute MathUtil.Epsilonf (1.2e-7), so at a small scale a line that passes 5e-5 of the domain
    /// next to a grid column counts as through the column's vertices and is not inserted (a 5 x 5 grid of the unit square at 2^-10 or 1e-3:
    /// 36 vertices / 60 edges instead of 42 / 71). The default stays that of 1.0.324 (pinned bit for bit against master); RelativeOnVertexTol
    /// (off by default) makes the tolerances follow the size of the graph, so that a power-of-two scaling gives the same graph bit for bit.
    /// </summary>
    public class GraphSplitter2dScaleTests
    {
        static Vector2d Direction2d(Similarity sim, Vector2d d)
        {
            Vector3d r = sim.ApplyDirection(new Vector3d(d.x, d.y, 0));
            return new Vector2d(r.x, r.y);
        }

        static DGraph2 Relative(DGraph2 g, Line2d line)
        {
            new GraphSplitter2d(g) { RelativeOnVertexTol = true }.InsertLine(line);
            return g;
        }

        // the vertices (bits, divided by an exact scale) and the edges (ends and groups) in id order
        static void AssertSameGraph(DGraph2 a, DGraph2 b, double scale, string what)
        {
            Assert.True(a.VertexCount == b.VertexCount && a.EdgeCount == b.EdgeCount, what + ": " + b.VertexCount + " / " + b.EdgeCount + " against " + a.VertexCount + " / " + a.EdgeCount);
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

        // the repro of the issue with the switch, in every frame of All2D: the line is inserted (42 / 71), and under 2^k it is the same graph bit for bit
        [Theory, MemberData(nameof(Frames))]
        public void Relative_LineNextToAGridColumn_IsInsertedInEveryFrame(string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            DGraph2 g = Relative(GraphSplitter2dDefaultPathTests.Grid(5, 1, 1, sim.Apply2d), new Line2d(sim.Apply2d(new Vector2d(0.2 + 5e-5, 0)), Direction2d(sim, new Vector2d(0, 1))));
            Assert.True(g.VertexCount == 42 && g.EdgeCount == 71, frame + ": " + g.VertexCount + " / " + g.EdgeCount);
            if (sim.IsExact)
                AssertSameGraph(Relative(GraphSplitter2dDefaultPathTests.Grid(5, 1, 1, p => p), new Line2d(new Vector2d(0.2 + 5e-5, 0), new Vector2d(0, 1))), g, sim.Scale, frame);
        }

        // a line exactly through a grid column (its vertices lie on the line up to the rounding of the frame): the same counts as at unit scale in
        // every frame. Far from the origin at a small scale (rotated, 1e-3, UTM) the rounding of the coordinates (1e-9) is above OnVertexTol * 2^-10,
        // and only the floor of 16 rounding units of the largest coordinate keeps these vertices on the line
        [Theory, MemberData(nameof(Frames))]
        public void Relative_LineThroughAGridColumn_HasTheSameSplitsInEveryFrame(string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            DGraph2 unit = Relative(GraphSplitter2dDefaultPathTests.Grid(5, 1, 1, p => p), new Line2d(new Vector2d(0.4, 0), new Vector2d(0, 1)));
            DGraph2 g = Relative(GraphSplitter2dDefaultPathTests.Grid(5, 1, 1, sim.Apply2d), new Line2d(sim.Apply2d(new Vector2d(0.4, 0)), Direction2d(sim, new Vector2d(0, 1))));
            Assert.True(g.VertexCount == unit.VertexCount && g.EdgeCount == unit.EdgeCount, frame + ": " + g.VertexCount + " / " + g.EdgeCount + " against " + unit.VertexCount + " / " + unit.EdgeCount);
        }

        // the lines of the golden cases at 2^-60 to 2^30 with the switch: the same graph as at unit scale, bit for bit. 2^-50 and below threw on
        // the old crossing route ("signs are different but ray did not hit": IntrLine2Segment2 normalizes the segment against an absolute
        // epsilon), and at 2^-30 the parallel-edge test was absolute
        [Theory]
        [InlineData(-600)]
        [InlineData(-540)]
        [InlineData(-60)]
        [InlineData(-50)]
        [InlineData(-30)]
        [InlineData(-10)]
        [InlineData(10)]
        [InlineData(30)]
        [InlineData(540)]
        [InlineData(600)]
        public void Relative_IsTheSameGraphAtEveryPowerOfTwo(int k)
        {
            double s = ExactPoint3.ScaleB(1, k);
            DGraph2 unit = GraphSplitter2dDefaultPathTests.Grid(5, 1, 1, p => p), g = GraphSplitter2dDefaultPathTests.Grid(5, s, s, p => p);
            foreach (Line2d line in GraphSplitter2dDefaultPathTests.Lines(1, 0, 1)) Relative(unit, line);
            foreach (Line2d line in GraphSplitter2dDefaultPathTests.Lines(1, 0, 1)) Relative(g, new Line2d(line.Origin * s, line.Direction));     // (the unit lines, scaled)
            AssertSameGraph(unit, g, s, "2^" + k);
        }

        // a dangling edge on the line (the parallel-edge case) next to an edge that crosses it: the same graph at every power of two (the
        // absolute degenerate-edge test added an edge over the dangling one at 2^-30)
        [Theory]
        [InlineData(-600)]
        [InlineData(-540)]
        [InlineData(-50)]
        [InlineData(-30)]
        [InlineData(-10)]
        [InlineData(10)]
        [InlineData(540)]
        [InlineData(600)]
        public void Relative_DanglingEdgeOnTheLine_IsTheSameGraphAtEveryPowerOfTwo(int k)
        {
            Func<double, DGraph2> build = sc => {
                var g = new DGraph2();
                int a = g.AppendVertex(new Vector2d(0, 0) * sc), b = g.AppendVertex(new Vector2d(0, 0.5) * sc);
                int c = g.AppendVertex(new Vector2d(-1, 1) * sc), d = g.AppendVertex(new Vector2d(1, 1) * sc);
                g.AppendEdge(a, b); g.AppendEdge(c, d);
                return Relative(g, new Line2d(Vector2d.Zero, new Vector2d(0, 1)));
            };
            double s = ExactPoint3.ScaleB(1, k);       // (the squared lengths at 2^+-540 overflow and underflow: the test compares in the unit scale)
            DGraph2 unit = build(1), scaled = build(s);
            Assert.Equal(-1, unit.FindEdge(0, 4));                 // (no edge over the dangling one)
            AssertSameGraph(unit, scaled, s, "2^" + k);
        }

        // a graph off the origin (at 1000, a coordinate magnitude below the cap of the floor in every frame): the same graph at 2^-20, 2^-10 and 2^10
        [Theory]
        [InlineData(-20)]
        [InlineData(-10)]
        [InlineData(10)]
        public void Relative_OffOriginGraph_IsTheSameGraphAtEveryPowerOfTwo(int k)
        {
            double s = ExactPoint3.ScaleB(1, k);
            Vector2d o = new Vector2d(1000, 1000);
            DGraph2 unit = GraphSplitter2dDefaultPathTests.Grid(5, 1, 1, p => p + o), g = GraphSplitter2dDefaultPathTests.Grid(5, s, s, p => p + o * s);
            foreach (Line2d line in GraphSplitter2dDefaultPathTests.Lines(1, 0, 1)) {
                Relative(unit, new Line2d(line.Origin + o, line.Direction));
                Relative(g, new Line2d((line.Origin + o) * s, line.Direction));
            }
            AssertSameGraph(unit, g, s, "offset 1000, 2^" + k);
        }

        // an edge with an infinite end throws with the switch as without it (the crossing from the signed distances would be NaN)
        [Fact]
        public void Relative_InfiniteCoordinate_ThrowsAsTheDefaultPath()
        {
            Func<bool, DGraph2> build = rel => {
                var g = new DGraph2();
                g.AppendEdge(g.AppendVertex(new Vector2d(-1, 1)), g.AppendVertex(new Vector2d(double.PositiveInfinity, 1)));
                return g;
            };
            var line = new Line2d(Vector2d.Zero, new Vector2d(0, 1));
            Assert.ThrowsAny<Exception>(() => new GraphSplitter2d(build(false)).InsertLine(line));
            Assert.ThrowsAny<Exception>(() => new GraphSplitter2d(build(true)) { RelativeOnVertexTol = true }.InsertLine(line));
        }

        // the crossings of the switch path lie on the inserted line (within a few rounding units of the graph's coordinates) and inside the
        // edge they split, at every scale; and at unit scale they are the crossings of the default path (IntrLine2Segment2) to 1e-12
        [Theory]
        [InlineData(0)]
        [InlineData(-10)]
        [InlineData(-50)]
        [InlineData(30)]
        public void Relative_CrossingsLieOnTheLineAndInsideTheirEdge(int k)
        {
            double s = ExactPoint3.ScaleB(1, k);
            var lines = new[] { new Line2d(new Vector2d(0, 0.13) * s, new Vector2d(0.6, 0.8)), new Line2d(new Vector2d(0.37, 0) * s, new Vector2d(-0.28, 0.96)) };
            foreach (Line2d line in lines) {
                DGraph2 g = GraphSplitter2dDefaultPathTests.Grid(5, s, s, p => p);
                int before = g.MaxVertexID;
                var edges = new List<Index2i>();
                foreach (int e in g.EdgeIndices()) edges.Add(g.GetEdgeV(e));
                var original = new List<Vector2d>();
                for (int v = 0; v < before; ++v) original.Add(g.GetVertex(v));
                Relative(g, line);
                int added = 0;
                for (int v = before; v < g.MaxVertexID; ++v) {
                    if (!g.IsVertex(v)) continue;
                    added++;
                    Vector2d p = g.GetVertex(v);
                    double d = Math.Abs(GraphSplitter2d.SignedDistance(line, p));
                    Assert.True(d <= 64 * MathUtil.Epsilon * s, "2^" + k + ": vertex " + v + " is " + d + " from the line");
                    // inside one of the original edges (collinear with its ends and between them)
                    bool inside = false;
                    foreach (Index2i ev in edges) {
                        Vector2d a = original[ev.a], b = original[ev.b];
                        double cross = Math.Abs((b - a).Cross(p - a)), dot = (p - a).Dot(b - a);
                        if (cross <= 64 * MathUtil.Epsilon * s * s && dot > 0 && dot < (b - a).LengthSquared) { inside = true; break; }
                    }
                    Assert.True(inside, "2^" + k + ": vertex " + v + " is not inside an edge of the grid");
                }
                Assert.True(added >= 5, "2^" + k + ": " + added + " crossings");
                if (k == 0) {
                    DGraph2 off = GraphSplitter2dDefaultPathTests.Grid(5, 1, 1, p => p);
                    new GraphSplitter2d(off).InsertLine(line);
                    Assert.Equal(off.MaxVertexID, g.MaxVertexID);
                    for (int v = before; v < g.MaxVertexID; ++v)
                        Assert.True(off.GetVertex(v).Distance(g.GetVertex(v)) <= 1e-12, "vertex " + v + " against the default path");
                }
            }
        }

        // the exponent of the extent, also for a subnormal side (normalized by 2^64 first): 2^-1040 gives -1040, a side of 1.5 gives 0, 2^-10 gives -10
        [Fact]
        public void ExtentExponent_HandlesASubnormalSide()
        {
            Func<double, int> exponentOf = side => {
                var g = new DGraph2();
                g.AppendVertex(Vector2d.Zero); g.AppendVertex(new Vector2d(side, 0));
                double magnitude;
                return GraphSplitter2d.ExtentExponent(g, out magnitude);
            };
            Assert.Equal(-1040, exponentOf(ExactPoint3.ScaleB(1, -1040)));
            Assert.Equal(-1040, exponentOf(ExactPoint3.ScaleB(1.5, -1040)));
            Assert.Equal(0, exponentOf(1.5));
            Assert.Equal(-10, exponentOf(1.0 / 1024));
            Assert.Equal(0, exponentOf(0));
        }

        // the floor never exceeds OnVertexTol: a graph whose larger side is in [1, 2) has the tolerance of the default path also at 1e8 (where 16
        // rounding units of the coordinates, 2.4e-7, are above Epsilonf), so a column 1.5e-7 from the line is off it on both paths
        [Fact]
        public void Relative_FloorIsAtMostOnVertexTol()
        {
            var line = new Line2d(new Vector2d(1e8 + 0.6 + 1.5e-7, 1e8), new Vector2d(0, 1));
            DGraph2 on = Relative(GraphSplitter2dDefaultPathTests.Grid(5, 1.5, 1.5, p => p + new Vector2d(1e8, 1e8)), line);
            DGraph2 off = GraphSplitter2dDefaultPathTests.Grid(5, 1.5, 1.5, p => p + new Vector2d(1e8, 1e8));
            new GraphSplitter2d(off).InsertLine(line);
            Assert.Equal(off.VertexCount, on.VertexCount);
            Assert.Equal(off.EdgeCount, on.EdgeCount);
            Assert.True(on.VertexCount > 36);                       // (the line is inserted: the column is off it)
        }

        // the larger side decides: a grid 0.5 wide and 1.5 high gets OnVertexTol (as for a side in [1, 2)), so a column 8e-8 from a vertical line is
        // on it, as on the default path (by the width alone the tolerance would be half and the line would split the edges next to the column)
        [Fact]
        public void Relative_NarrowGraph_UsesItsLargerSide()
        {
            var line = new Line2d(new Vector2d(0.2 + 8e-8, 0), new Vector2d(0, 1));
            DGraph2 on = Relative(GraphSplitter2dDefaultPathTests.Grid(5, 0.5, 1.5, p => p), line);
            DGraph2 off = GraphSplitter2dDefaultPathTests.Grid(5, 0.5, 1.5, p => p);
            new GraphSplitter2d(off).InsertLine(line);
            Assert.Equal(off.VertexCount, on.VertexCount);
            Assert.Equal(off.EdgeCount, on.EdgeCount);
            DGraph2 half = GraphSplitter2dDefaultPathTests.Grid(5, 0.5, 1.5, p => p);
            new GraphSplitter2d(half) { OnVertexTol = 0.5 * MathUtil.Epsilonf }.InsertLine(line);
            Assert.NotEqual(half.VertexCount, on.VertexCount);       // (the case tells the two apart)
        }

        // the switch is off by default, and the issue's repro on the default path is the drop of master
        [Fact]
        public void Switch_IsOffByDefault_AndTheDefaultPathKeepsTheDrop()
        {
            var splitter = new GraphSplitter2d(GraphSplitter2dDefaultPathTests.Grid(5, 1.0 / 1024, 1.0 / 1024, p => p));
            Assert.False(splitter.RelativeOnVertexTol);
            Assert.Equal(MathUtil.Epsilonf, splitter.OnVertexTol);
            splitter.InsertLine(new Line2d(new Vector2d(0.2 + 5e-5, 0) / 1024, new Vector2d(0, 1)));
            Assert.Equal(36, splitter.Graph.VertexCount);
        }

        // reuse: one splitter with the switch inserts lines one after the other (the tolerance is computed per line from the graph as it is then);
        // the result is the same as with a new splitter per line
        [Fact]
        public void Relative_Splitter_IsReusable()
        {
            double s = 1.0 / 1024;
            DGraph2 a = GraphSplitter2dDefaultPathTests.Grid(5, s, s, p => p), b = GraphSplitter2dDefaultPathTests.Grid(5, s, s, p => p);
            var one = new GraphSplitter2d(a) { RelativeOnVertexTol = true };
            foreach (Line2d line in GraphSplitter2dDefaultPathTests.Lines(s, 0, 1)) {
                one.InsertLine(line);
                Relative(b, line);
            }
            AssertSameGraph(b, a, 1, "reused");
            Assert.True(a.VertexCount > 42);
        }
    }
}
