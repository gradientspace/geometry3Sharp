using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2044: the refinement of TerrainSafetyLines (Horizontal, Guaranteed) splits the edges longest first instead of in queue order (needles,
    /// and many more triangles and certificate work on steep terrain: 59 s at slope 30, benchmarks/TerrainSafetySlope), and the certificate's doublings of the Steiner points are
    /// bounded by an optional work budget (MaxCertifyRelaxations, no budget by default). The terrain: a ramp of slope k on a grid of 1 m, a crest polyline on it.
    /// </summary>
    public class TerrainSafetyLongestFirstTests
    {
        static DMesh3 Ramp(int n, double k)
        {
            var m = new DMesh3();
            var id = new int[n + 1, n + 1];
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) id[i, j] = m.AppendVertex(new Vector3d(i, j, k * i));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        // the ramp of 20 x 20 m, the crest from (5, 5) to (15, 12.5) on it, SafetyDistance 2.5, in the frame s
        static TerrainSafetyLines Safety(Similarity s, double k, TerrainSafetyLines.Modes mode, double excessTolerance = 0.2)
        {
            var crest = new List<Vector3d> { new Vector3d(5, 5, 5 * k), new Vector3d(15, 12.5, 15 * k) };
            return new TerrainSafetyLines(Invariance.Transformed(Ramp(20, k), s), new[] { crest.Select(s.Apply).ToList() }, s.ApplyLength(2.5)) {
                Mode = mode, Tolerance = s.ApplyLength(0.01), ExcessTolerance = s.ApplyLength(excessTolerance)
            };
        }

        static double SegmentDistanceXY(Vector2d p, Vector2d a, Vector2d b)
        {
            Vector2d ab = b - a;
            double t = MathUtil.Clamp((p - a).Dot(ab) / ab.LengthSquared, 0, 1);
            return p.Distance(a + t * ab);
        }

        // slope 10: the queue order refined the terrain to 92906 triangles (Horizontal) and 67690 (Guaranteed, certified at 12 points per edge with
        // ExcessTolerance 0.1, 1.7 s); longest first to 48464 and 35646 (6 points per edge, 0.4 s). The lines stay what they were: Horizontal within
        // Tolerance inside the distance, Guaranteed certified on the safe side. Public API only (it fails on the library before #2044)
        [Fact]
        public void SteepRamp_LongestFirst_RefinesToFarFewerTriangles_TheLinesHoldTheirBounds()
        {
            var h = Safety(Similarity.Identity, 10, TerrainSafetyLines.Modes.Horizontal);
            Assert.True(h.Compute(), h.Error);
            Assert.InRange(h.RefinedTerrain.TriangleCount, 1, 60000);
            Assert.NotEmpty(h.Lines);
            foreach (var line in h.Lines)
                for (int i = 0; i < line.Count; ++i) {
                    // (the vertices on the distance, and the middles of the chords at most Tolerance inside it)
                    double d = SegmentDistanceXY(line[i].xy, new Vector2d(5, 5), new Vector2d(15, 12.5));
                    Assert.InRange(d, 2.5 - 1e-9, 2.5 + 1e-9);
                    if (i + 1 < line.Count) {
                        double dm = SegmentDistanceXY(0.5 * (line[i].xy + line[i + 1].xy), new Vector2d(5, 5), new Vector2d(15, 12.5));
                        Assert.InRange(dm, 2.5 - 0.01 - 1e-9, 2.5 + 1e-9);
                    }
                }
            var g = Safety(Similarity.Identity, 10, TerrainSafetyLines.Modes.Guaranteed, 0.1);
            Assert.True(g.Compute(), g.Error);
            Assert.InRange(g.RefinedTerrain.TriangleCount, 1, 45000);
            Assert.True(g.Certified);
            Assert.True(g.MinLineDistance >= 2.5);
            Assert.True(g.UsedSteinerPoints <= 6, "S " + g.UsedSteinerPoints);
        }

        // the premise of the chord bound (#2037) holds in the longest-first order: every refined edge longer than the refinement length has end margins
        // beyond the reach that add up to more than its length (the guard of Guaranteed mode stays: see TerrainSafetyGuaranteedSafeSideGuardTests)
        static List<string> LongEdgesWithoutMargins(TerrainSafetyLines safety, Similarity s, TerrainSafetyLines.Modes mode, double k)
        {
            bool in3d = mode == TerrainSafetyLines.Modes.Guaranteed;
            double d = safety.SafetyDistance, tol = safety.Tolerance, reach = in3d ? d + tol : d;
            double maxLength = in3d ? TerrainSafetyLines.MaxChordLength(reach, tol * (1 - 1e-6)) : TerrainSafetyLines.MaxChordLength(d, tol);
            Vector3d c0 = s.Apply(new Vector3d(5, 5, 5 * k)), c1 = s.Apply(new Vector3d(15, 12.5, 15 * k));
            Func<Vector3d, double> dist = (p) => {
                if (!in3d) return SegmentDistanceXY(p.xy, c0.xy, c1.xy);
                Vector3d ab = c1 - c0;
                double t = MathUtil.Clamp((p - c0).Dot(ab) / ab.LengthSquared, 0, 1);
                return p.Distance(c0 + t * ab);
            };
            var bad = new List<string>();
            DMesh3 r = safety.RefinedTerrain;
            // (the rounding of the coordinates: 4 ulps of the largest. In the UTM frame at 1e-3 a grid edge whose margins equal its length is left
            // with margins short by 1.3e-10, below one ulp of 6e6: the rule's own distances are rounded too)
            double big = r.Vertices().Max(v => Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z))));
            double slack = 1e-9 * d + 4 * big * 2.220446049250313e-16;
            foreach (int e in r.EdgeIndices()) {
                Index2i ev = r.GetEdgeV(e);
                Vector3d a = r.GetVertex(ev.a), b = r.GetVertex(ev.b);
                double len = in3d ? a.Distance(b) : a.xy.Distance(b.xy);
                if (len <= maxLength) continue;
                if (!((dist(a) - reach) + (dist(b) - reach) > len - slack)) bad.Add($"{a} - {b}: {len}, margins short by {(len - ((dist(a) - reach) + (dist(b) - reach))) / d} D");
            }
            return bad;
        }

        // in every frame of the plane (rotations about z keep a height field): the chord premise, a certified Guaranteed result on the safe side, and at
        // the 2^k scales the same refinement, bit for bit scaled
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void EveryFrame_ThePremiseHolds_AndPowerOfTwoScalesRefineTheSame(string name)
        {
            Similarity s = Similarity.ByName(name);
            foreach (var mode in new[] { TerrainSafetyLines.Modes.Horizontal, TerrainSafetyLines.Modes.Guaranteed }) {
                var safety = Safety(s, 3, mode);
                Assert.True(safety.Compute(), $"{name} {mode}: {safety.Error}");
                var badEdges = LongEdgesWithoutMargins(safety, s, mode, 3);
                Assert.True(badEdges.Count == 0, mode + " " + badEdges.Count + ": " + string.Join("; ", badEdges.Take(3)));
                if (mode == TerrainSafetyLines.Modes.Guaranteed) {
                    Assert.True(safety.Certified, name);
                    Assert.True(safety.MinLineDistance >= safety.SafetyDistance, name);
                }
                if (s == Similarity.Pow2Small || s == Similarity.Pow2Large) {
                    var one = Safety(Similarity.Identity, 3, mode);
                    Assert.True(one.Compute());
                    Assert.Equal(one.RefinedTerrain.TriangleCount, safety.RefinedTerrain.TriangleCount);
                    foreach (int v in one.RefinedTerrain.VertexIndices())
                        Assert.Equal(s.Apply(one.RefinedTerrain.GetVertex(v)), safety.RefinedTerrain.GetVertex(v));
                    Assert.Equal(one.Lines.Sum(l => l.Count), safety.Lines.Sum(l => l.Count));
                }
            }
        }

        // the budget at its edge: the ramp of slope 3 with ExcessTolerance 0.1 certifies at 6 points per edge. A budget of the first pass's relaxations
        // plus the bound of the second makes the doubling (certified as without a budget); one less does not: Success, uncertified at 3 points, the
        // safe side kept; with RequireCertified NotCertified, the budget named in Error. The bound is an upper bound of what a pass relaxes
        [Fact]
        public void Budget_AtItsEdge_StopsTheDoubling_Uncertified()
        {
            var free = Safety(Similarity.Identity, 3, TerrainSafetyLines.Modes.Guaranteed, 0.1);
            Assert.True(free.Compute(), free.Error);
            Assert.True(free.Certified);
            Assert.Equal(6, free.UsedSteinerPoints);
            Assert.False(free.CertifyBudgetExhausted);
            int T = free.RefinedTerrain.TriangleCount;
            var first = Safety(Similarity.Identity, 3, TerrainSafetyLines.Modes.Guaranteed, 0.1);
            first.MaxSteinerPoints = 3;
            first.SkipRefinedTerrainFallbackForTests = true;      // (the relaxations of the pass on the certificate mesh alone)
            Assert.True(first.Compute());
            Assert.False(first.Certified);
            long r3 = first.CertifyRelaxations;
            Assert.InRange(r3, 1, (long)first.relaxation_bound(3));
            double bound6 = first.relaxation_bound(6);
            Assert.InRange(free.CertifyRelaxations - r3, 1, (long)bound6);
            Assert.Equal(double.PositiveInfinity, new TerrainSafetyLines(Ramp(2, 0), new int[0], 1).MaxCertifyRelaxations);      // (no budget by default)

            var edge = Safety(Similarity.Identity, 3, TerrainSafetyLines.Modes.Guaranteed, 0.1);
            edge.MaxCertifyRelaxations = r3 + bound6;
            Assert.True(edge.Compute());
            Assert.True(edge.Certified);
            Assert.Equal(6, edge.UsedSteinerPoints);
            Assert.Equal(free.CertifyRelaxations, edge.CertifyRelaxations);

            var below = Safety(Similarity.Identity, 3, TerrainSafetyLines.Modes.Guaranteed, 0.1);
            below.MaxCertifyRelaxations = r3 + bound6 - 1;
            Assert.True(below.Compute(), below.Error);
            Assert.Equal(TerrainSafetyLines.Statuses.Success, below.Status);
            Assert.Null(below.Error);
            Assert.False(below.Certified);
            Assert.False(below.DistanceGuaranteed);
            Assert.True(below.CertifyBudgetExhausted);
            Assert.Equal(3, below.UsedSteinerPoints);
            Assert.Equal(r3, below.CertifyRelaxations);
            Assert.True(below.MinLineDistance >= below.SafetyDistance);

            below.RequireCertified = true;
            Assert.False(below.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.NotCertified, below.Status);
            Assert.Contains("work budget", below.Error);
        }

        // a budget of 1e8 relaxations (about 6 s; no budget is the default): the ramp of slope 30 started at 12 points per edge with ExcessTolerance
        // 0.02 is not certified there, and the next pass (24 points) could need 9 T 25^2 > 1e8 (T: the triangles of the certificate mesh within
        // reach, #2068): it is not made. With RequireCertified the status is NotCertified, the budget named in Error (the Success path of a stop:
        // Budget_AtItsEdge_StopsTheDoubling_Uncertified); NaN and negative budgets are InvalidInput
        // Slow: about 4.5 s alone; a stop at a budget of 1e8 needs a first pass of about a quarter of it (the next pass is about 4 times as much)
        [Fact]
        [Trait("Category", "Slow")]
        public void Budget_1e8_StopsTheDoubling_StatusAndError()
        {
            Func<TerrainSafetyLines> make = () => {
                var x = Safety(Similarity.Identity, 30, TerrainSafetyLines.Modes.Guaranteed, 0.02);
                x.SteinerPoints = 12; x.MaxSteinerPoints = 24; x.MaxCertifyRelaxations = 1e8; x.RequireCertified = true;
                return x;
            };
            var r = make();
            Assert.False(r.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.NotCertified, r.Status);
            Assert.Contains("work budget ran out at SteinerPoints 12", r.Error);
            Assert.False(r.Certified);
            Assert.True(r.CertifyBudgetExhausted);
            Assert.Equal(12, r.UsedSteinerPoints);
            Assert.True(r.CertifyRelaxations + r.relaxation_bound(24) > 1e8);
            Assert.True(r.MinLineDistance >= r.SafetyDistance);
            foreach (double bad in new[] { double.NaN, -1.0 }) {
                var v = make();
                v.MaxCertifyRelaxations = bad;
                Assert.False(v.Compute());
                Assert.Equal(TerrainSafetyLines.Statuses.InvalidInput, v.Status);
                Assert.Contains("MaxCertifyRelaxations", v.Error);
            }
        }

        // the bound is tight where every node of the graph is settled: a flat 4 x 4 m terrain whose whole graph lies within the certificate's cutoff
        // (ExcessTolerance 2: SafetyDistance + 2 ExcessTolerance + the refinement length), one pass at 3 points per edge: the relaxations are
        // exactly 9 T (1 + S)^2 and those of the seeds (kills a bound that is too low, eg a smaller factor or no seed term)
        [Fact]
        public void RelaxationBound_IsReached_WhereEveryNodeIsSettled()
        {
            var safety = new TerrainSafetyLines(Ramp(4, 0), new int[0], 1.5) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = 2, SteinerPoints = 3, MaxSteinerPoints = 3
            };
            safety.SourcePoints.Add(new Vector3d(2, 2, 0));
            Assert.True(safety.Compute(), safety.Error);
            Assert.True(safety.Certified);
            Assert.Equal(3, safety.UsedSteinerPoints);
            Assert.Equal(safety.relaxation_bound(3), (double)safety.CertifyRelaxations);
        }

        // reuse: Compute twice on one instance gives the same bits; a run stopped by the budget leaves nothing behind for the next run
        // determinism: a fresh instance gives the same bits (the order of equal lengths is by edge id, the grid has many)
        [Fact]
        public void Reuse_AndRepeatedRuns_GiveTheSameBits()
        {
            var a = Safety(Similarity.Identity, 3, TerrainSafetyLines.Modes.Guaranteed, 0.1);
            Assert.True(a.Compute());
            DMesh3 first = a.RefinedTerrain;
            var lines = a.Lines.Select(l => l.ToList()).ToList();
            double excess = a.MaxExcess;
            Action<TerrainSafetyLines> same = (x) => {
                Assert.Equal("", Invariance.Difference(first, x.RefinedTerrain));
                Assert.Equal(lines.Count, x.Lines.Count);
                for (int i = 0; i < lines.Count; ++i) Assert.Equal(lines[i], x.Lines[i]);
                Assert.Equal(excess, x.MaxExcess);
                Assert.True(x.Certified);
                Assert.False(x.CertifyBudgetExhausted);
            };
            Assert.True(a.Compute());
            same(a);
            a.MaxCertifyRelaxations = 1;
            Assert.True(a.Compute());
            Assert.True(a.CertifyBudgetExhausted);
            a.MaxCertifyRelaxations = double.PositiveInfinity;
            Assert.True(a.Compute());
            same(a);
            var b = Safety(Similarity.Identity, 3, TerrainSafetyLines.Modes.Guaranteed, 0.1);
            Assert.True(b.Compute());
            same(b);
            // the order is pinned: the grid has many edges of equal length, taken by edge id (the refined terrain's vertices, hashed in id order)
            Assert.Equal(-7861692459085730623L, Hash(first));
        }

        static long Hash(DMesh3 m)
        {
            ulong h = 14695981039346656037;
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                foreach (double x in new[] { p.x, p.y, p.z }) { h ^= (ulong)BitConverter.DoubleToInt64Bits(x); h *= 1099511628211; }
            }
            h ^= (ulong)m.TriangleCount; h *= 1099511628211;
            return (long)h;
        }
    }
}
