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
    /// every edge of the refined terrain that stays longer than the refinement length (in the mode's metric) to have margins of its ends beyond the reach that
    /// add up to more than its length. For one convex source the midpoint test implies it; for several sources (the distance is a minimum of convex ones) it
    /// did not: an edge with its midpoint far from all sources but its ends next to two of them stayed long. The refinement now splits such an edge too.
    /// The terrain: a square of 100 m in two triangles, the diagonal between two point sources just beyond its ends (1.01 D in the mode's metric), so that
    /// nothing of the terrain is within reach (no lines): the tests are of the refinement's invariant, the premise of the proof.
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

        // the two sources on the diagonal beyond its ends, at xy distance o from the corners (0, 0) and (100, 100), at height h
        static List<Vector3d> Sources(double o, double h)
        {
            double t = o / Math.Sqrt(2);
            return new List<Vector3d> { new Vector3d(-t, -t, h), new Vector3d(100 + t, 100 + t, h) };
        }

        static double Distance(Vector3d p, List<Vector3d> sources, bool in3d)
        {
            return sources.Min(s => in3d ? p.Distance(s) : p.xy.Distance(s.xy));
        }

        // (mode, the sources' height): at height 0 the metrics agree; at height 100 the 3D margins of the corners (about 95 each) add up to more than the
        // diagonal, so a Horizontal mode that measured the margins in 3D would leave it long (the metric of the rule is checked)
        public static IEnumerable<object[]> Cases()
        {
            foreach (Similarity s in Similarity.All2D()) {
                yield return new object[] { s.Name, TerrainSafetyLines.Modes.Horizontal, 0.0 };
                yield return new object[] { s.Name, TerrainSafetyLines.Modes.Horizontal, 100.0 };
                yield return new object[] { s.Name, TerrainSafetyLines.Modes.Guaranteed, 0.0 };
            }
        }

        static TerrainSafetyLines Run(Similarity sim, TerrainSafetyLines.Modes mode, double h, bool skipRule = false)
        {
            double d = sim.ApplyLength(5), tol = sim.ApplyLength(0.01);
            // (1.01 D in the mode's metric: xy for Horizontal; in 3D the level D + Tolerance, the sources at height 0 there)
            double o = mode == TerrainSafetyLines.Modes.Guaranteed ? 1.01 * (5 + 0.01) : 1.01 * 5;
            var safety = new TerrainSafetyLines(Invariance.Transformed(Square(), sim), new int[0], d) {
                Mode = mode, Tolerance = tol, ExcessTolerance = double.PositiveInfinity, SkipMarginRule = skipRule };
            safety.SourcePoints.AddRange(Sources(o, h).Select(sim.Apply));
            Assert.True(safety.Compute(), safety.Error);
            return safety;
        }

        // the edges of the refined terrain longer than the refinement length whose end margins do not exceed their length (the premise of the proof: none)
        static List<string> Violations(TerrainSafetyLines safety, TerrainSafetyLines.Modes mode, List<Vector3d> sources, double d, double tol)
        {
            bool in3d = mode == TerrainSafetyLines.Modes.Guaranteed;
            double reach = in3d ? d + tol : d;
            double maxLength = in3d ? TerrainSafetyLines.MaxChordLength(reach, tol * (1 - 1e-6)) : TerrainSafetyLines.MaxChordLength(d, tol);
            var bad = new List<string>();
            DMesh3 r = safety.RefinedTerrain;
            foreach (int e in r.EdgeIndices()) {
                Index2i ev = r.GetEdgeV(e);
                Vector3d a = r.GetVertex(ev.a), b = r.GetVertex(ev.b);
                double len = in3d ? a.Distance(b) : a.xy.Distance(b.xy);
                if (len <= maxLength) continue;
                double margins = (Distance(a, sources, in3d) - reach) + (Distance(b, sources, in3d) - reach);
                if (!(margins > len)) bad.Add($"edge {a} - {b} of length {len}, margins {margins}");
            }
            return bad;
        }

        // in every frame of the plane (Similarity.All2D: the rotations about z keep a height field), with the lengths scaled
        [Theory]
        [MemberData(nameof(Cases))]
        public void EveryLongEdge_HasMarginsBeyondItsLength(string name, TerrainSafetyLines.Modes mode, double h)
        {
            Similarity sim = Similarity.ByName(name);
            var safety = Run(sim, mode, h);
            Assert.Empty(safety.Lines);      // (nothing of the terrain within reach)
            double o = mode == TerrainSafetyLines.Modes.Guaranteed ? 1.01 * (5 + 0.01) : 1.01 * 5;
            var sources = Sources(o, h).Select(sim.Apply).ToList();
            Assert.Empty(Violations(safety, mode, sources, sim.ApplyLength(5), sim.ApplyLength(0.01)));
            Assert.True(safety.MarginRuleSplits > 0, $"{name} {mode}: the rule made no split");
            // and the far part of the square stays unrefined: the rule splits only where it is needed
            Assert.True(safety.RefinedTerrain.EdgeIndices().Any(e => {
                Index2i ev = safety.RefinedTerrain.GetEdgeV(e);
                return safety.RefinedTerrain.GetVertex(ev.a).Distance(safety.RefinedTerrain.GetVertex(ev.b)) > sim.ApplyLength(50);
            }), name);
        }

        // without the rule (the seam: the refinement before it) the diagonal stays long with margins of about 0.1: the invariant fails
        [Theory]
        [InlineData(TerrainSafetyLines.Modes.Horizontal)]
        [InlineData(TerrainSafetyLines.Modes.Guaranteed)]
        public void WithoutTheRule_TheDiagonalStaysLong(TerrainSafetyLines.Modes mode)
        {
            var safety = Run(Similarity.Identity, mode, 0, skipRule: true);
            double o = mode == TerrainSafetyLines.Modes.Guaranteed ? 1.01 * (5 + 0.01) : 1.01 * 5;
            Assert.NotEmpty(Violations(safety, mode, Sources(o, 0), 5, 0.01));
            Assert.Equal(0, safety.MarginRuleSplits);
        }

        // the 2^k frames refine the same: the same splits, vertices and triangles, the vertices scaled bit for bit
        [Theory]
        [InlineData(TerrainSafetyLines.Modes.Horizontal)]
        [InlineData(TerrainSafetyLines.Modes.Guaranteed)]
        public void PowerOfTwoScales_RefineTheSame(TerrainSafetyLines.Modes mode)
        {
            var one = Run(Similarity.Identity, mode, 0);
            foreach (Similarity s in new[] { Similarity.Pow2Small, Similarity.Pow2Large }) {
                var other = Run(s, mode, 0);
                Assert.Equal(one.MarginRuleSplits, other.MarginRuleSplits);
                Assert.Equal(one.RefinedTerrain.VertexCount, other.RefinedTerrain.VertexCount);
                Assert.Equal(one.RefinedTerrain.TriangleCount, other.RefinedTerrain.TriangleCount);
                foreach (int v in one.RefinedTerrain.VertexIndices())
                    Assert.Equal(s.Apply(one.RefinedTerrain.GetVertex(v)), other.RefinedTerrain.GetVertex(v));
            }
        }
    }
}
