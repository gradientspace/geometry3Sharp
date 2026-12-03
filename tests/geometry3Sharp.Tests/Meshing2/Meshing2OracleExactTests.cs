// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Numerics;
using Meshing2Acceptance;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The oracle's exact in-circle test expanded along the vertex's row (<see cref="Exact.InCircleCofactors"/>, the reference path's
    /// global Delaunay pass) gives the sign of <see cref="Exact.InCircle"/> exactly, for triangles of every orientation (the
    /// identity is algebraic; the corrupted meshes the oracle judges have turned and degenerate triangles)
    /// </summary>
    public class Meshing2OracleExactTests
    {
        static void Compare(Pt a, Pt b, Pt c, IEnumerable<Pt> ds, ref int pos, ref int neg, ref int zero)
        {
            var cof = Exact.InCircleCofactors(a, b, c);
            foreach (var d in ds) {
                int expected = Exact.InCircle(a, b, c, d);
                Assert.Equal(expected, Exact.InCircleWith(cof, Exact.Row(d)));
                if (expected > 0) ++pos; else if (expected < 0) ++neg; else ++zero;
            }
        }

        /// <summary> integer points of a small grid (many cocircular quadruples: the zero sign) and points with rational coordinates
        /// (w > 1, also of different w in one test), every sign reached </summary>
        [Fact]
        public void Cofactors_SameSignAsTheDeterminant()
        {
            var rng = new Random(5);
            var grid = new List<Pt>();
            for (int x = -2; x <= 2; ++x) for (int y = -2; y <= 2; ++y) grid.Add(new Pt(x, y, 1));
            int pos = 0, neg = 0, zero = 0;
            for (int i = 0; i < 400; ++i) {
                Pt a = grid[rng.Next(grid.Count)], b = grid[rng.Next(grid.Count)], c = grid[rng.Next(grid.Count)];
                Compare(a, b, c, grid, ref pos, ref neg, ref zero);
            }
            Pt R() => new Pt(new BigInteger(rng.Next(-1000, 1000)) * BigInteger.Pow(3, rng.Next(0, 40)), rng.Next(-1000, 1000), new BigInteger(rng.Next(1, 97)));
            for (int i = 0; i < 400; ++i) {
                Pt a = R(), b = R(), c = R();
                var ds = new List<Pt>();
                for (int j = 0; j < 8; ++j) ds.Add(R());
                // (d = a scaled into another w: on the circle, a zero with unequal w)
                ds.Add(new Pt(a.X * 7, a.Y * 7, a.W * 7));
                Compare(a, b, c, ds, ref pos, ref neg, ref zero);
            }
            Assert.True(pos > 100 && neg > 100 && zero > 100, pos + " / " + neg + " / " + zero);
        }
    }
}
