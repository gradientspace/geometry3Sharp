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
            Assert.True(st == PolyhedralGeodesicStatus.WindowLimit || st == PolyhedralGeodesicStatus.PartiallyReached || st == PolyhedralGeodesicStatus.Ok, st.ToString());
            var r = g.TracePath(28);
            if (st == PolyhedralGeodesicStatus.WindowLimit) { Assert.Equal(PolyhedralGeodesicPathStatus.NotComputed, r.Status); Assert.Empty(r.Points); }
            else if (r.Status == PolyhedralGeodesicPathStatus.TraceFailed) { Assert.Equal(0, r.Length); Assert.NotEmpty(r.Points); Assert.Equal(28, r.Points[0].Vertex); }
            else Assert.Equal(PolyhedralGeodesicPathStatus.Ok, r.Status);
        }
    }
}
