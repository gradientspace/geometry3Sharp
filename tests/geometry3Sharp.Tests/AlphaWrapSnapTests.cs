using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// MeshAlphaWrap.SnapToInput (issue #1478, the opt-in snap back onto the input): the snapped result is clean (closed, manifold,
    /// finite, no self-intersection), keeps the angle floors per triangle against the wrap, moves most vertices onto the input, and
    /// reports a certified two-sided Hausdorff interval that contains the sampled distances both ways; off (the default), the wrap is
    /// the one before, bit for bit; scale invariant (2^k bit for bit), reusable, the same for every MaxThreads.
    /// </summary>
    public class AlphaWrapSnapTests
    {
        const double RelAlpha = 20, RelOffset = 1000;

        static DMesh3 Box() { return AlphaWrapFeaturePassTests.PolyCube(5, 3, 2, (x, y, z) => true); }
        static DMesh3 LShape() { return AlphaWrapFeaturePassTests.LShape(); }

        static MeshAlphaWrap Wrap(DMesh3 input, bool snap, double relAlpha = RelAlpha, double relOffset = RelOffset)
        {
            var w = new MeshAlphaWrap(input) { RelativeAlpha = relAlpha, RelativeOffset = relOffset, SnapToInput = snap };
            Assert.True(w.Compute(), w.Error);
            return w;
        }

        static double TriAngle(Vector3d u, Vector3d v) { return Math.Acos(Math.Max(-1, Math.Min(1, u.Normalized.Dot(v.Normalized)))) * 180 / Math.PI; }

        static void Angles(DMesh3 m, int t, out double lo, out double hi)
        {
            Index3i tv = m.GetTriangle(t);
            Vector3d a = m.GetVertex(tv.a), b = m.GetVertex(tv.b), c = m.GetVertex(tv.c);
            double x = TriAngle(b - a, c - a), y = TriAngle(a - b, c - b), z = TriAngle(a - c, b - c);
            lo = Math.Min(x, Math.Min(y, z)); hi = Math.Max(x, Math.Max(y, z));
        }

        // triangles of snapped (same ids as wrap) whose smallest angle is below min(wrap's, 10) or largest above max(wrap's, 150)
        internal static int FloorViolations(DMesh3 wrap, DMesh3 snapped)
        {
            int bad = 0;
            foreach (int t in wrap.TriangleIndices()) {
                Assert.True(snapped.IsTriangle(t));
                Assert.Equal(wrap.GetTriangle(t), snapped.GetTriangle(t));
                Angles(wrap, t, out double l0, out double h0);
                Angles(snapped, t, out double l1, out double h1);
                if (l1 < Math.Min(l0, 10) - 1e-6 || h1 > Math.Max(h0, 150) + 1e-6) bad++;
            }
            return bad;
        }

        static double Distance(DMeshAABBTree3 tree, Vector3d p)
        {
            int tid = tree.FindNearestTriangle(p);
            return Math.Sqrt(MeshQueries.TriDistanceSqr(tree.Mesh, tid, p));
        }

        // the largest distance from area-weighted sample points of a (corners, midpoints and a 4 x 4 grid per triangle) to b
        static double SampledOneSided(DMesh3 a, DMesh3 b)
        {
            var tree = new DMeshAABBTree3(b, true);
            double worst = 0;
            foreach (int t in a.TriangleIndices()) {
                Index3i tv = a.GetTriangle(t);
                Vector3d p = a.GetVertex(tv.a), q = a.GetVertex(tv.b), r = a.GetVertex(tv.c);
                const int n = 4;
                for (int i = 0; i <= n; ++i)
                    for (int j = 0; i + j <= n; ++j) {
                        double u = (double)i / n, v = (double)j / n;
                        worst = Math.Max(worst, Distance(tree, (1 - u - v) * p + u * q + v * r));
                    }
            }
            return worst;
        }

        static void AssertClean(DMesh3 m, string what)
        {
            Assert.Equal("", MeshRobustRepair.NotCleanReason(m));
            Assert.True(m.IsClosed(), what + ": not closed");
            Assert.False(MeshIterators.BowtieVertices(m).Any(), what + ": bowtie vertices");
            Assert.Equal(0, MeshRepairMetrics.SelfIntersectionsAtMost(m, 10));
            Assert.True(Invariance.AllFinite(m), what + ": not finite");
            Assert.True(MeshRepairMetrics.InconsistentlyOrientedEdges(m) == 0, what + ": inconsistent orientation");
        }

        [Fact]
        public void Default_IsOff_AndTheWrapIsUnchanged()
        {
            DMesh3 input = LShape();
            var w = new MeshAlphaWrap(input);
            Assert.False(w.SnapToInput);
            var off = Wrap(input, false);
            Assert.Null(off.SnapReport);
            Assert.False(off.PhaseMilliseconds.ContainsKey("snap"));
            // the snap pass without a single round leaves the wrap as it is: the snap changes nothing before its own pass
            var noRounds = new MeshAlphaWrap(input) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true, ConfigureSnap = p => p.Rounds = 0 };
            Assert.True(noRounds.Compute());
            Assert.Equal("", Invariance.GeometricDifference(off.Result, noRounds.Result));
            Assert.Equal(noRounds.SnapReport.Vertices, noRounds.SnapReport.NotMoved);
            // with the snap the result differs (it touches the input), the triangles stay
            var on = Wrap(input, true);
            Assert.Equal(off.Result.TriangleCount, on.Result.TriangleCount);
            Assert.NotEqual("", Invariance.GeometricDifference(off.Result, on.Result));
        }

        [Theory]
        [InlineData("box")]
        [InlineData("lshape")]
        public void Snapped_IsClean_OnTheInput_AndKeepsTheAngleFloors(string name)
        {
            DMesh3 input = name == "box" ? Box() : LShape();
            var off = Wrap(input, false);
            var on = Wrap(input, true);
            AssertClean(on.Result, name);
            MeshAlphaWrap.SnapToInputReport rep = on.SnapReport;
            Assert.Equal(on.Result.VertexCount, rep.Vertices);
            Assert.Equal(rep.Vertices, rep.MovedFully + rep.MovedPartly + rep.NotMoved);
            Assert.True(rep.MovedFullyShare >= 0.95, $"{name}: moved fully {rep.MovedFullyShare}");
            Assert.Equal(0, FloorViolations(off.Result, on.Result));
            // the fully moved vertices lie on the input (their nearest point), the wrap's vertices one offset away
            var tree = new DMeshAABBTree3(input, true);
            double diag = input.CachedBounds.DiagonalLength;
            int onInput = on.Result.VertexIndices().Count(v => Distance(tree, on.Result.GetVertex(v)) <= 1e-12 * diag);
            Assert.True(onInput >= rep.MovedFully, $"{name}: {onInput} vertices on the input, {rep.MovedFully} moved fully");
            Assert.True(off.Result.VertexIndices().All(v => Distance(tree, off.Result.GetVertex(v)) > 0.5 * off.UsedOffset));
            // the median distance of the result's vertices to the input falls from the offset to 0
            Assert.Equal(0, on.Result.VertexIndices().Select(v => Distance(tree, on.Result.GetVertex(v))).OrderBy(d => d).ElementAt(rep.Vertices / 2));
            Assert.True(on.PhaseMilliseconds.ContainsKey("snap") && on.PhaseMilliseconds.ContainsKey("snap.hausdorff"));
        }

        [Fact]
        public void HausdorffReport_ContainsTheSampledDistancesBothWays()
        {
            // the L-shape: the ball does not enter the re-entrant edge, so the input lies far from the result there (about 0.8 alpha
            // after the snap), while the result lies near the input everywhere: a one-sided report would miss the larger direction
            DMesh3 input = LShape();
            var on = Wrap(input, true);
            MeshAlphaWrap.SnapToInputReport rep = on.SnapReport;
            Assert.True(rep.HausdorffConverged);
            Assert.True(rep.HausdorffLower <= rep.HausdorffUpper);
            Assert.True(rep.HausdorffUpper - rep.HausdorffLower <= rep.HausdorffTolerance * (1 + 1e-12));
            Assert.Equal(0.1 * on.UsedOffset, rep.HausdorffTolerance);
            double resultToInput = SampledOneSided(on.Result, input), inputToResult = SampledOneSided(input, on.Result);
            double sampled = Math.Max(resultToInput, inputToResult);
            Assert.True(inputToResult > 2 * resultToInput, $"input to result {inputToResult}, result to input {resultToInput}");
            Assert.True(sampled <= rep.HausdorffUpper, $"sampled {sampled} above the certified upper bound {rep.HausdorffUpper}");
            Assert.True(rep.HausdorffLower <= sampled + rep.HausdorffTolerance + 0.25 * on.UsedAlpha,
                $"lower bound {rep.HausdorffLower} far above the sampled {sampled}");
            Assert.True(rep.HausdorffLower > 0.5 * on.UsedAlpha, $"lower {rep.HausdorffLower}, alpha {on.UsedAlpha}");
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Snapped_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 input = LShape();
            var w0 = Wrap(input, true);
            var w = new MeshAlphaWrap(Invariance.Transformed(input, s)) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true };
            if (s.IsRotated) {
                w.Alpha = s.ApplyLength(w0.UsedAlpha);
                w.Offset = s.ApplyLength(w0.UsedOffset);
            }
            Assert.True(w.Compute(), w.Error);
            AssertClean(w.Result, s.Name);
            MeshAlphaWrap.SnapToInputReport r0 = w0.SnapReport, r = w.SnapReport;
            if (s.IsExact) {
                // 2^k: the same result, scaled, bit for bit, and the same report
                Assert.Equal("", Invariance.GeometricDifference(w0.Result, Invariance.MappedBack(w.Result, s)));
                Assert.Equal(r0.MovedFully, r.MovedFully);
                Assert.Equal(r0.MovedPartly, r.MovedPartly);
                Assert.Equal(r0.RefusedAngle + r0.RefusedDegenerate + r0.RefusedFlip + r0.RefusedIntersection,
                    r.RefusedAngle + r.RefusedDegenerate + r.RefusedFlip + r.RefusedIntersection);
                Assert.Equal(r0.HausdorffUpper, r.HausdorffUpper / s.Scale);
                Assert.Equal(r0.HausdorffLower, r.HausdorffLower / s.Scale);
            } else {
                Assert.True(r.MovedFullyShare >= 0.95, $"{s.Name}: moved fully {r.MovedFullyShare}");
                Assert.True(Math.Abs(r0.HausdorffUpper - r.HausdorffUpper / s.Scale) <= 0.1 * w0.UsedAlpha,
                    $"{s.Name}: Hausdorff {r.HausdorffUpper / s.Scale} against {r0.HausdorffUpper}");
            }
        }

        [Fact]
        public void Reuse_SameResultTwice_AndOffAgainGivesTheWrap()
        {
            DMesh3 input = LShape();
            var w = new MeshAlphaWrap(input) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true };
            Assert.True(w.Compute());
            DMesh3 first = w.Result;
            int moved = w.SnapReport.MovedFully;
            double upper = w.SnapReport.HausdorffUpper;
            Assert.True(w.Compute());
            Assert.Equal("", Invariance.GeometricDifference(first, w.Result));
            Assert.Equal(moved, w.SnapReport.MovedFully);
            Assert.Equal(upper, w.SnapReport.HausdorffUpper);
            w.SnapToInput = false;
            Assert.True(w.Compute());
            Assert.Null(w.SnapReport);
            Assert.Equal("", Invariance.GeometricDifference(Wrap(input, false).Result, w.Result));
        }

        [Fact]
        public void Deterministic_ForEveryMaxThreads()
        {
            DMesh3 input = LShape();
            var one = new MeshAlphaWrap(input) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true, MaxThreads = 1 };
            Assert.True(one.Compute());
            for (int k = 0; k < 2; ++k) {
                var all = new MeshAlphaWrap(input) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true, MaxThreads = 0 };
                Assert.True(all.Compute());
                Assert.Equal("", Invariance.GeometricDifference(one.Result, all.Result));
                Assert.Equal(one.SnapReport.HausdorffUpper, all.SnapReport.HausdorffUpper);
            }
        }

        [Fact]
        public void PointsOnly_AreNotMoved()
        {
            var pts = new List<Vector3d>();
            var rnd = new Random(3);
            for (int i = 0; i < 200; ++i) pts.Add(new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble()));
            var off = new MeshAlphaWrap(pts) { RelativeAlpha = 5, RelativeOffset = 100 };
            Assert.True(off.Compute());
            var on = new MeshAlphaWrap(pts) { RelativeAlpha = 5, RelativeOffset = 100, SnapToInput = true };
            Assert.True(on.Compute());
            Assert.Equal("", Invariance.GeometricDifference(off.Result, on.Result));
            Assert.Equal(on.SnapReport.Vertices, on.SnapReport.NotMoved);
            Assert.True(double.IsNaN(on.SnapReport.HausdorffUpper));
        }

        [Fact]
        public void Cancel_DuringTheSnap()
        {
            DMesh3 input = LShape();
            bool snapping = false;
            var w = new MeshAlphaWrap(input) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true };
            w.ConfigureSnap = p => snapping = true;
            w.CancelF = () => snapping;
            Assert.False(w.Compute());
            Assert.Equal(MeshAlphaWrap.WrapStatus.Cancelled, w.Status);
            Assert.Null(w.Result);
            Assert.Null(w.SnapReport);
        }
    }
}
