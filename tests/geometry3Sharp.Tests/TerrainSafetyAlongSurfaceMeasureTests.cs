using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// TerrainSafetyLines.AlongSurface with MeasureAlongSurface (#1833): Success in this mode carries no distance guarantee
    /// (the heat method overestimates, so the line can lie inside SafetyDistance); the measurement reports how far, by
    /// PolyhedralGeodesicDistance on the refined terrain, without changing the lines or the status.
    /// </summary>
    public class TerrainSafetyAlongSurfaceMeasureTests
    {
        // the #1833 terrain: a rough 81 x 81 grid of 1 m cells, z = 3 sin(.9x + a) cos(.8y + b) + 1.5 sin(2.1x + 1.3y + c),
        // (a, b, c) from Random(5) * 6, the source at the centre vertex
        static DMesh3 Rough(out int v0, int n = 81)
        {
            var rnd = new Random(5);
            double a = rnd.NextDouble() * 6, b = rnd.NextDouble() * 6, c = rnd.NextDouble() * 6;
            var m = new DMesh3();
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i)
                    m.AppendVertex(new Vector3d(i, j, 3 * Math.Sin(.9 * i + a) * Math.Cos(.8 * j + b) + 1.5 * Math.Sin(2.1 * i + 1.3 * j + c)));
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    int p = j * n + i;
                    m.AppendTriangle(p, p + 1, p + n + 1);
                    m.AppendTriangle(p, p + n + 1, p + n);
                }
            v0 = (n / 2) * n + n / 2;
            return m;
        }

        static TerrainSafetyLines Lines(DMesh3 terrain, Vector3d source, double distance, bool measure)
        {
            var sl = new TerrainSafetyLines(terrain, new[] { new List<Vector3d> { source } }, distance) {
                Mode = TerrainSafetyLines.Modes.AlongSurface, MeasureAlongSurface = measure };
            Assert.True(sl.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.Success, sl.Status);
            Assert.False(sl.Certified);
            Assert.NotEmpty(sl.Lines);
            Assert.Equal(measure, sl.AlongSurfaceMeasured);
            return sl;
        }

        static (Vector3d[] pts, int[] counts) Bits(TerrainSafetyLines sl) =>
            (sl.Lines.SelectMany(l => l).ToArray(), sl.Lines.Select(l => l.Count).ToArray());

        // Guide claim: terrain-and-pointclouds#safety-lines
        [Fact]
        public void Issue1833_TheMeasurementReportsTheShortfall()
        {
            DMesh3 terrain = Rough(out int v0);
            var sl = Lines(terrain, terrain.GetVertex(v0), 12.0, true);
            // the line lies up to 0.61 m inside the distance at 74 of its 210 points (issue #1833; the coarse bound of the issue finds 37; figures after #1917)
            Assert.True(sl.LinePointsBelowSafetyDistance > 0, $"{sl.LinePointsBelowSafetyDistance}");
            Assert.InRange(sl.MinLineGeodesic, 10.5, 12.0 - 0.1);
            // independently: PolyhedralGeodesicDistance on the unrefined terrain from the source vertex, and at each line point
            // the bounds from the corners c of its triangle, max (d(c) - |p - c|) <= d(p) <= min (d(c) + |p - c|)
            var pg = new PolyhedralGeodesicDistance(terrain);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, pg.Compute(new[] { v0 }));
            var tree = new DMeshAABBTree3(terrain, true);
            double min = double.MaxValue, minLo = double.MaxValue;
            int below = 0;
            foreach (Vector3d p in sl.Lines.SelectMany(l => l)) {
                Index3i t = terrain.GetTriangle(tree.FindNearestTriangle(p));
                double up = new[] { t.a, t.b, t.c }.Min(c => pg.Distance[c] + p.Distance(terrain.GetVertex(c)));
                double lo = new[] { t.a, t.b, t.c }.Max(c => pg.Distance[c] - p.Distance(terrain.GetVertex(c)));
                min = Math.Min(min, up);
                minLo = Math.Min(minLo, lo);
                if (up < 12.0) below++;
            }
            // (the measurement, 11.386 m, lies between the coarse bounds 10.68 and 11.422, and finds at least the points below
            // SafetyDistance that the coarse upper bound finds: 74 against 37)
            Assert.InRange(sl.MinLineGeodesic, minLo - 1e-9, min + 1e-9);
            Assert.InRange(sl.LinePointsBelowSafetyDistance, below, sl.Lines.Sum(l => l.Count));
        }

        [Fact]
        public void ASourceInsideACell_IsInserted_TheMeasurementIsTheStraightDistanceOnAFlatTerrain()
        {
            // the source point is not a vertex: the measurement inserts it, so on a flat terrain it is the straight distance
            // (here the heat line lies 0.26 m inside 12 m even on the flat terrain, which a snapped source would hide)
            var m = new DMesh3();
            const int n = 81;
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i)
                    m.AppendVertex(new Vector3d(i, j, 0));
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    int q = j * n + i;
                    m.AppendTriangle(q, q + 1, q + n + 1);
                    m.AppendTriangle(q, q + n + 1, q + n);
                }
            var source = new Vector3d(40.45, 40.4, 0);
            var sl = Lines(m, source, 12.0, true);
            double straight = sl.Lines.SelectMany(l => l).Min(p => p.Distance(source));
            Assert.True(Math.Abs(sl.MinLineGeodesic - straight) <= 1e-6, $"{sl.MinLineGeodesic} vs the straight distance {straight}");
            Assert.True(sl.LinePointsBelowSafetyDistance > 0);
        }

        static DMesh3 Flat()
        {
            var m = new DMesh3();
            const int n = 81;
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i)
                    m.AppendVertex(new Vector3d(i, j, 0));
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    int q = j * n + i;
                    m.AppendTriangle(q, q + 1, q + n + 1);
                    m.AppendTriangle(q, q + n + 1, q + n);
                }
            return m;
        }

        [Fact]
        public void ASourceLineOnTerrainEdges_SplitsThem_TheMeasurementIsTheStraightDistance()
        {
            // a source polyline along a grid line: its densified points lie on terrain edges, which the measurement splits
            Vector3d a = new Vector3d(30, 40, 0), b = new Vector3d(50, 40, 0);
            var sl = new TerrainSafetyLines(Flat(), new[] { new List<Vector3d> { a, b } }, 8.0) {
                Mode = TerrainSafetyLines.Modes.AlongSurface, MeasureAlongSurface = true };
            Assert.True(sl.Compute());
            Assert.NotEmpty(sl.Lines);
            double straight = sl.Lines.SelectMany(l => l).Min(p => new Segment3d(a, b).DistanceSquared(p) is double d2 ? Math.Sqrt(d2) : 0);
            // (the densified source points are 0.5 x EdgeLength apart: between them the distance to the points is a little more
            // than to the segment, at most sqrt(8^2 + 0.25^2) - 8)
            Assert.InRange(sl.MinLineGeodesic, straight - 1e-6, straight + 0.005);
        }

        [Theory]
        [InlineData(40.3, 40.0)]   // the edge (40, 40) - (41, 40), traversed in its stored order
        [InlineData(40.3, 40.3)]   // the diagonal (40, 40) - (41, 41), traversed against it by the triangle that holds it
        public void ASourcePointOnATerrainEdge_SplitsItAtThePoint(double x, double y)
        {
            // a single source point on a terrain edge, off its middle: the split puts the new vertex at the point
            var source = new Vector3d(x, y, 0);
            var sl = Lines(Flat(), source, 8.0, true);
            double straight = sl.Lines.SelectMany(l => l).Min(p => p.Distance(source));
            Assert.True(Math.Abs(sl.MinLineGeodesic - straight) <= 1e-6, $"{sl.MinLineGeodesic} vs the straight distance {straight}");
        }

        [Fact]
        public void MeasurementOff_IsTheDefault_AndTheLinesDoNotDependOnIt()
        {
            DMesh3 terrain = Rough(out int v0);
            Assert.False(new TerrainSafetyLines(terrain, new[] { v0 }, 12.0).MeasureAlongSurface);
            var off = Lines(terrain, terrain.GetVertex(v0), 12.0, false);
            Assert.True(double.IsNaN(off.MinLineGeodesic));
            Assert.Equal(0, off.LinePointsBelowSafetyDistance);
            var on = Lines(terrain, terrain.GetVertex(v0), 12.0, true);
            Assert.False(double.IsNaN(on.MinLineGeodesic));
            // the measurement changes neither the lines nor the status (the off path is the code of master)
            var (po, co) = Bits(off);
            var (pn, cn) = Bits(on);
            Assert.Equal(co, cn);
            Assert.Equal(po, pn);
        }

        [Fact]
        public void Reuse_ComputeTwice_SameResult_AndOffClearsTheMeasurement()
        {
            DMesh3 terrain = Rough(out int v0);
            var sl = new TerrainSafetyLines(terrain, new[] { new List<Vector3d> { terrain.GetVertex(v0) } }, 12.0) {
                Mode = TerrainSafetyLines.Modes.AlongSurface, MeasureAlongSurface = true };
            Assert.True(sl.Compute());
            double first = sl.MinLineGeodesic;
            int below = sl.LinePointsBelowSafetyDistance;
            var bits = Bits(sl);
            Assert.True(sl.Compute());
            Assert.Equal(first, sl.MinLineGeodesic);
            Assert.Equal(below, sl.LinePointsBelowSafetyDistance);
            Assert.Equal(bits.pts, Bits(sl).pts);
            sl.MeasureAlongSurface = false;
            Assert.True(sl.Compute());
            Assert.True(double.IsNaN(sl.MinLineGeodesic));
            Assert.Equal(0, sl.LinePointsBelowSafetyDistance);
            // an invalid input clears it too
            sl.MeasureAlongSurface = true;
            sl.SafetyDistance = -1;
            Assert.False(sl.Compute());
            Assert.True(double.IsNaN(sl.MinLineGeodesic));
        }

        // terrain is z-up (the band is cut by horizontal distance): a rotated frame is rotated about z only
        static Similarity ZUp(Similarity s) =>
            s.IsRotated ? new Similarity(s.Name + " (about z)", s.Scale, Matrix3d.AxisAngleD(Vector3d.AxisZ, 31), s.Translation) : s;

        public static IEnumerable<object[]> SimilarityNames() => Similarity.Names();

        // the run in the original frame, shared by the cases (a 61 x 61 grid at 10 m, 0.5 s a run, 81 points below; the lines are
        // the same bits at 2^k here, which the 41 x 41 grid at 6 m and the 51 x 51 grid at 8 m are not at 2^-10, before any
        // measurement)
        static readonly Lazy<TerrainSafetyLines> InvarianceBase = new Lazy<TerrainSafetyLines>(() => {
            DMesh3 terrain = Rough(out int v0, 61);
            return Lines(terrain, terrain.GetVertex(v0), 10.0, true);
        });

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Measurement_Invariance_OverSimilarities(string name)
        {
            Similarity s = ZUp(Similarity.ByName(name));
            TerrainSafetyLines baseRun = InvarianceBase.Value;
            DMesh3 terrain = Rough(out int v0, 61);
            DMesh3 moved = Invariance.Transformed(terrain, s);
            var run = Lines(moved, moved.GetVertex(v0), s.ApplyLength(10.0), true);
            if (s.IsExact) {
                // the 2^k scales: the lines and the measurement are the same bits times the scale
                var bl = baseRun.Lines.SelectMany(l => l).Select(s.Apply).ToArray();
                Assert.Equal(bl, run.Lines.SelectMany(l => l).ToArray());
                Assert.Equal(s.ApplyLength(baseRun.MinLineGeodesic), run.MinLineGeodesic);
                Assert.Equal(baseRun.LinePointsBelowSafetyDistance, run.LinePointsBelowSafetyDistance);
            } else {
                // (other frames remesh the band differently, so the lines move by a fraction of the edge length h = 1.25 m)
                Assert.True(Math.Abs(run.MinLineGeodesic / s.Scale - baseRun.MinLineGeodesic) <= 0.2 * 1.25,
                    $"{run.MinLineGeodesic / s.Scale} vs {baseRun.MinLineGeodesic}");
                Assert.InRange(run.LinePointsBelowSafetyDistance, baseRun.LinePointsBelowSafetyDistance / 2, 2 * baseRun.LinePointsBelowSafetyDistance + 2);
            }
        }

        [Theory]
        [InlineData(3e-9)]
        [InlineData(1e-7)]
        [InlineData(1e-5)]
        public void ASourceJustOffATerrainEdge_IsMeasured(double off)
        {
            // review of #1913: a source this close to an edge was poked into a sliver, and the window propagation stopped
            // (WindowLimit); the measurement then reported 0 points below. Now it is taken on the edge (within 1e-4 x h)
            var source = new Vector3d(40.3, 40.0 + off, 0);
            var sl = Lines(Flat(), source, 12.0, true);
            double straight = sl.Lines.SelectMany(l => l).Min(p => p.Distance(source));
            Assert.True(Math.Abs(sl.MinLineGeodesic - straight) <= 1e-4 * 1.5 + 1e-6, $"{sl.MinLineGeodesic} vs {straight}");
        }

        [Fact]
        public void AFailedMeasurement_IsReported_NotZeroBelow()
        {
            // a triangle of zero area next to the source (three collinear corners): PolyhedralGeodesicDistance refuses the band
            // (DegenerateTriangles); the lines are drawn, but the measurement failed: AlongSurfaceMeasured false, NaN, 0
            DMesh3 m = Flat();
            const int n = 81;
            m.SetVertex(40 * n + 42, new Vector3d(41.5, 40.5, 0));   // (42, 40) onto the diagonal from (41, 40) to (42, 41)
            var sl = new TerrainSafetyLines(m, new[] { new List<Vector3d> { new Vector3d(40.45, 40.4, 0) } }, 8.0) {
                Mode = TerrainSafetyLines.Modes.AlongSurface, MeasureAlongSurface = true };
            Assert.True(sl.Compute());
            Assert.NotEmpty(sl.Lines);
            Assert.False(sl.AlongSurfaceMeasured);
            Assert.True(double.IsNaN(sl.MinLineGeodesic));
            Assert.Equal(0, sl.LinePointsBelowSafetyDistance);
        }

        [Fact]
        public void ASourceOffTheTerrain_IsIgnoredByTheMeasurement()
        {
            // review of #1913: a source 5 m above the terrain was projected onto it, and gave false points below
            var on = new Vector3d(40.45, 40.4, 0);
            var sl = new TerrainSafetyLines(Flat(), new[] { new List<Vector3d> { on }, new List<Vector3d> { new Vector3d(40.45, 30.4, 5) } }, 8.0) {
                Mode = TerrainSafetyLines.Modes.AlongSurface, MeasureAlongSurface = true };
            Assert.True(sl.Compute());
            Assert.True(sl.AlongSurfaceMeasured);
            double straight = sl.Lines.SelectMany(l => l).Min(p => p.Distance(on));
            Assert.True(Math.Abs(sl.MinLineGeodesic - straight) <= 1e-6, $"{sl.MinLineGeodesic} vs {straight}");
        }
    }
}
