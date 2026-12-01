using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2037 (follow-up): the chord bound of the safety lines (at most Tolerance inside in Horizontal mode, on the safe side in Guaranteed mode) needs
    /// every edge of the refined terrain that stays longer than the refinement length to have margins of its ends beyond the reach that add
    /// up to more than its length. For one convex source the midpoint test implies it; for several sources (the distance is a minimum of
    /// convex ones) it did not: an edge with its midpoint far from all sources but its ends next to two of them stayed long. The refinement
    /// now splits such an edge too. The terrain: a square of 100 m in two triangles, the diagonal between two point sources that lie just
    /// beyond its ends.
    /// </summary>
    public class TerrainSafetyMarginRuleTests
    {
        static DMesh3 Square()
        {
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(100, 0, 0));
            int c = m.AppendVertex(new Vector3d(100, 100, 0)), d = m.AppendVertex(new Vector3d(0, 100, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            return m;
        }

        // the two sources, at distance 1.01 D from the corners (0, 0) and (100, 100) (the ends just outside the reach), on the diagonal beyond them; there
        // is no line (nothing of the terrain is within reach), the test is of the refinement's invariant
        static List<Vector3d> Sources(double d)
        {
            double o = 1.01 * d / Math.Sqrt(2);
            return new List<Vector3d> { new Vector3d(-o, -o, 0), new Vector3d(100 + o, 100 + o, 0) };
        }

        static double Distance(Vector3d p, List<Vector3d> sources, bool in3d)
        {
            return sources.Min(s => in3d ? p.Distance(s) : p.xy.Distance(s.xy));
        }

        [Theory]
        [InlineData(TerrainSafetyLines.Modes.Horizontal)]
        [InlineData(TerrainSafetyLines.Modes.Guaranteed)]
        public void EveryLongEdge_HasMarginsBeyondItsLength(TerrainSafetyLines.Modes mode)
        {
            double d = 5, tol = 0.01;
            var sources = Sources(d);
            var safety = new TerrainSafetyLines(Square(), new int[0], d) { Mode = mode, Tolerance = tol, ExcessTolerance = double.PositiveInfinity };
            safety.SourcePoints.AddRange(sources);
            Assert.True(safety.Compute(), safety.Error);
            bool in3d = mode == TerrainSafetyLines.Modes.Guaranteed;
            double reach = in3d ? d + tol : d;
            double maxLength = 2 * Math.Sqrt(tol * (2 * reach - tol));     // (the refinement length: at most this, a little less in Guaranteed mode)
            DMesh3 r = safety.RefinedTerrain;
            int longEdges = 0;
            foreach (int e in r.EdgeIndices()) {
                Index2i ev = r.GetEdgeV(e);
                Vector3d a = r.GetVertex(ev.a), b = r.GetVertex(ev.b);
                double len = in3d ? a.Distance(b) : a.xy.Distance(b.xy);
                if (len <= maxLength) continue;
                longEdges++;
                double margins = (Distance(a, sources, in3d) - reach) + (Distance(b, sources, in3d) - reach);
                Assert.True(margins > len, $"{mode}: edge {a} - {b} of length {len} stays long with margins {margins}");
            }
            Assert.True(longEdges > 0);       // (the far part of the square is not refined)
            // and the lines: at most Tolerance inside (Horizontal), on the safe side (Guaranteed)
            foreach (var line in safety.Lines)
                for (int i = 0; i + 1 < line.Count; ++i)
                    for (int k = 0; k <= 32; ++k) {
                        Vector3d p = Vector3d.Lerp(line[i], line[i + 1], k / 32.0);
                        double dist = Distance(p, sources, in3d);
                        Assert.True(in3d ? dist >= d - 1e-9 : dist >= d - tol - 1e-9, $"{mode}: {p} at {dist}");
                    }
        }
    }
}
