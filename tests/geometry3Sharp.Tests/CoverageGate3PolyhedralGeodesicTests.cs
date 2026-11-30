using System;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>The trace of PolyhedralGeodesicDistance through a partially reached run: a walk that arrives at a vertex without a record.</summary>
    public class CoverageGate3PolyhedralGeodesicTests
    {
        // a 7 x 9 strip of 2 x 2e-8 (aspect 1e8, the documented limit of the run) with alternating diagonals; the test depends on
        // the run staying PartiallyReached here: a later precision fix that reaches every vertex makes it fail loudly, not pass silently
        static DMesh3 Strip()
        {
            const int nx = 7, ny = 9; const double h = 1e-8;
            var m = new DMesh3();
            for (int j = 0; j < ny; ++j) for (int i = 0; i < nx; ++i) m.AppendVertex(new Vector3d(-1 + 2.0 * i / (nx - 1), -h + 2 * h * j / (ny - 1), 0));
            for (int j = 0; j < ny - 1; ++j)
                for (int i = 0; i < nx - 1; ++i) {
                    int a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
                    if (((i + j) & 1) == 0) { m.AppendTriangle(a, b, d); m.AppendTriangle(a, d, c); } else { m.AppendTriangle(a, b, c); m.AppendTriangle(b, d, c); }
                }
            return m;
        }

        [Fact]
        public void AStripRun_EndsWithAFailureOrTraces_NeverAPathThatIsNotOne()
        {
            // before #1792 this strip ended with PartiallyReached, and the walk from vertex 28 met a vertex without a record (TraceFailed); the
            // fix ends it with WindowLimit (the documented aspect-ratio limit, coordinator decision 2026-11-29, #1825), so the TraceFailed branch
            // after a partial run is not reachable through this input any more: a trace after WindowLimit is NotComputed
            var m = Strip();
            var g = new PolyhedralGeodesicDistance(m);
            var st = g.Compute(new[] { 31 });
            Assert.Equal(PolyhedralGeodesicStatus.WindowLimit, st);
            var r = g.TracePath(28);
            Assert.Equal(PolyhedralGeodesicPathStatus.NotComputed, r.Status);
            Assert.Empty(r.Points);
        }

        // The walk of a trace that meets a vertex without a record (the branch a partially reached run took: Walk's default case, then
        // Finish with TraceFailed). Since #1792 no known input ends with PartiallyReached (the strips end with WindowLimit; strips of aspect
        // 1e5 to 1e9 with up to 2000 windows per vertex were searched), so the record is cleared by hand: an Ok run on an L-shaped domain whose
        // path from the source to the target bends at the reflex corner, then the corner's record is set to "none".
        [Fact]
        public void AWalkThatMeetsAVertexWithoutARecord_IsTraceFailed()
        {
            const int n = 8;
            var m = new DMesh3(); var id = new int[n + 1, n + 1];
            for (int j = 0; j <= n; ++j) for (int i = 0; i <= n; ++i) id[i, j] = m.AppendVertex(new Vector3d((double)i / n, (double)j / n, 0));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    if (i >= n / 2 && j >= n / 2) continue;          // the quadrant x, y > 0.5 is cut away
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]); m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            int src = id[n, n / 2], target = id[n / 2, n], corner = id[n / 2, n / 2];
            var g = new PolyhedralGeodesicDistance(m);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(new[] { src }));
            var ok = g.TracePath(target);
            Assert.Equal(PolyhedralGeodesicPathStatus.Ok, ok.Status);
            Assert.Contains(ok.Points, p => p.Vertex == corner);           // the path bends at the corner
            Assert.Equal(1.0, ok.Length, 12);                              // 0.5 + 0.5 around the corner

            var f = typeof(PolyhedralGeodesicDistance).GetField("vrec", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var recs = (Array)f.GetValue(g);
            object rec = recs.GetValue(corner);
            rec.GetType().GetField("Kind").SetValue(rec, (byte)0);
            recs.SetValue(rec, corner);

            var r = g.TracePath(target);
            Assert.Equal(PolyhedralGeodesicPathStatus.TraceFailed, r.Status);
            Assert.Equal(0, r.Length);
            Assert.Equal(target, r.Points[0].Vertex);                       // the partial walk, from the target to the corner
            Assert.Equal(corner, r.Points[r.Points.Count - 1].Vertex);
        }
    }
}
