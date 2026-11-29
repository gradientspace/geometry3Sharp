using System;
using System.Collections.Generic;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1847, the default path of GraphSplitter2d (RelativeOnVertexTol off, the absolute OnVertexTol of 1.0.324): the same graphs bit for bit as
    /// master, pinned with hashes computed on master. Uses the API of 1.0.324 only, so it also runs against the library of master (where it passes:
    /// the pin). The helpers are shared with GraphSplitter2dScaleTests.
    /// </summary>
    public class GraphSplitter2dDefaultPathTests
    {
        internal static DGraph2 Grid(int n, double width, double height, Func<Vector2d, Vector2d> f)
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

        internal static ulong Hash(DGraph2 g)
        {
            ulong h = 14695981039346656037UL;
            Action<ulong> add = x => { h ^= x; h *= 1099511628211UL; };
            add((ulong)g.MaxVertexID); add((ulong)g.MaxEdgeID);
            for (int v = 0; v < g.MaxVertexID; ++v) {
                if (!g.IsVertex(v)) { add(1); continue; }
                Vector2d p = g.GetVertex(v);
                add((ulong)BitConverter.DoubleToInt64Bits(p.x)); add((ulong)BitConverter.DoubleToInt64Bits(p.y));
            }
            for (int e = 0; e < g.MaxEdgeID; ++e) {
                if (!g.IsEdge(e)) { add(2); continue; }
                Index3i ev = g.GetEdge(e);
                add((ulong)ev.a); add((ulong)ev.b); add((ulong)ev.c);
            }
            return h;
        }

        // scale, offset, size of the golden cases of the default (off) path
        public static IEnumerable<object[]> GoldenCases()
        {
            foreach (double s in new[] { 1.0, 1.0 / 1024, 1e-3, 1024.0, 1e3, Math.Pow(2, -30) })
                yield return new object[] { s, 0.0, 1.0 };
            yield return new object[] { 1.0, 632117.25, 1.0 };
            yield return new object[] { 1.0, 1e8, 1.5 };
            yield return new object[] { 1.0, 0.0, 0.5 };
        }

        // the lines of the golden cases: the #1847 repro, through a column, within 1e-7 of one, between 1 and 2 Epsilonf off one, oblique, along a row
        internal static Line2d[] Lines(double s, double offset, double size)
        {
            Func<double, double, Vector2d> P = (x, y) => new Vector2d(offset + s * size * x, offset + s * size * y);
            return new[] {
                new Line2d(P(0.2, 0) + new Vector2d(5e-5 * s, 0), new Vector2d(0, 1)),
                new Line2d(P(0.4, 0), new Vector2d(0, 1)),
                new Line2d(P(0.6, 0) + new Vector2d(1e-7 * s, 0), new Vector2d(0, 1)),
                new Line2d(P(0.8, 0) + new Vector2d(1.5e-7, 0), new Vector2d(0, 1)),
                new Line2d(P(0, 0.3), new Vector2d(0.6, 0.8)),
                new Line2d(P(0, 0.8), new Vector2d(1, 0)),
            };
        }

        internal static ulong OffPathHash(double s, double offset, double size)
        {
            DGraph2 g = Grid(5, s * size, s * size, p => p + new Vector2d(offset, offset));
            foreach (Line2d line in Lines(s, offset, size)) new GraphSplitter2d(g).InsertLine(line);
            return Hash(g);
        }

        // the default path is that of master: the hashes of the golden cases computed with the code of master (0b445b1f), including the drop of
        // the #1847 line at 2^-10, 1e-3 and 2^-30 (the defect, kept on the default path). The cases are matched by the bits of their numbers
        // (a string key of the number differs between .NET Framework and .NET: "R" formats 2^-30 with 17 digits on net48)
        static readonly ulong[] goldenHashes = {
            0x5E53DB5FF6408527UL, 0x245692032DC42DEFUL, 0x37C574129BBBE869UL, 0x0FADA69E986EFB47UL, 0x28C5418C6F8B38DCUL, 0x449E382D067AFCF8UL,
            0xDA6F31BCE9AC4CDFUL, 0xFFEE21E10668AFFCUL, 0x58696E59DFB3E127UL,
        };

        [Fact]
        public void DefaultPath_IsBitIdenticalToMaster()
        {
            int i = 0;
            foreach (object[] c in GoldenCases()) {
                double s = (double)c[0], offset = (double)c[1], size = (double)c[2];
                Assert.True(goldenHashes[i] == OffPathHash(s, offset, size), "case " + i + " (scale bits " + BitConverter.DoubleToInt64Bits(s).ToString("X16") + ")");
                ++i;
            }
            Assert.Equal(goldenHashes.Length, i);
        }
    }
}
