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
    /// finite, no self-intersection), moves most vertices onto the input, reports its angle quality as measured and a certified two-sided
    /// Hausdorff interval that contains the sampled distances both ways (also when the subdivision budget stops it early); off (the
    /// default), the wrap is the one before, bit for bit; scale invariant (2^k bit for bit), reusable, the same for every MaxThreads.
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

        // the report's angle numbers, computed here independently
        static void AngleStats(DMesh3 m, out double lo, out double hi, out double below5, out double above170)
        {
            lo = 180; hi = 0; int b = 0, a = 0;
            foreach (int t in m.TriangleIndices()) {
                Angles(m, t, out double l, out double h);
                lo = Math.Min(lo, l); hi = Math.Max(hi, h);
                if (l < 5) b++;
                if (h > 170) a++;
            }
            below5 = (double)b / m.TriangleCount; above170 = (double)a / m.TriangleCount;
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
        public void Snapped_IsClean_OnTheInput_AndReportsItsAngles(string name)
        {
            DMesh3 input = name == "box" ? Box() : LShape();
            var off = Wrap(input, false);
            var on = Wrap(input, true);
            AssertClean(on.Result, name);
            MeshAlphaWrap.SnapToInputReport rep = on.SnapReport;
            Assert.Equal(on.Result.VertexCount, rep.Vertices);
            Assert.Equal(rep.Vertices, rep.MovedFully + rep.MovedPartly + rep.NotMoved);
            Assert.True(rep.MovedFullyShare >= 0.9, $"{name}: moved fully {rep.MovedFullyShare}");
            AngleStats(on.Result, out double lo, out double hi, out double below5, out double above170);
            Assert.Equal(lo, rep.MinAngleDegrees, 6);
            Assert.Equal(hi, rep.MaxAngleDegrees, 6);
            Assert.Equal(below5, rep.ShareBelow5Degrees, 12);
            Assert.Equal(above170, rep.ShareAbove170Degrees, 12);
            Assert.True(rep.MinAngleDegrees > 0 && rep.MaxAngleDegrees < 180);
            // the fully moved vertices lie on the input (their nearest point; the distance query here is good to about 5e-9 of a triangle's
            // size), the wrap's vertices one offset away
            var tree = new DMeshAABBTree3(input, true);
            double diag = input.CachedBounds.DiagonalLength;
            int onInput = on.Result.VertexIndices().Count(v => Distance(tree, on.Result.GetVertex(v)) <= 1e-8 * diag);
            Assert.True(onInput >= rep.MovedFully, $"{name}: {onInput} vertices on the input, {rep.MovedFully} moved fully");
            Assert.True(off.Result.VertexIndices().All(v => Distance(tree, off.Result.GetVertex(v)) > 0.5 * off.UsedOffset));
            // the median distance of the result's vertices to the input falls from the offset to about 0
            Assert.True(on.Result.VertexIndices().Select(v => Distance(tree, on.Result.GetVertex(v))).OrderBy(d => d).ElementAt(rep.Vertices / 2) <= 1e-8 * diag);
            Assert.True(on.PhaseMilliseconds.ContainsKey("snap") && on.PhaseMilliseconds.ContainsKey("snap.hausdorff"));
        }

        [Fact]
        public void HausdorffReport_ContainsTheSampledDistancesBothWays()
        {
            // the L-shape: the ball does not enter the re-entrant edge, so the input there lies farther from the result (input to result)
            // than any point of the result from the input (the bridge over the edge, result to input): a report of one direction (result to
            // input) would miss the larger one
            DMesh3 input = LShape();
            var on = Wrap(input, true);
            MeshAlphaWrap.SnapToInputReport rep = on.SnapReport;
            Assert.True(rep.HausdorffConverged);
            Assert.True(rep.HausdorffLower <= rep.HausdorffUpper);
            Assert.True(rep.HausdorffUpper - rep.HausdorffLower <= rep.HausdorffTolerance * (1 + 1e-12));
            Assert.Equal(0.1 * on.UsedOffset, rep.HausdorffTolerance);
            double resultToInput = SampledOneSided(on.Result, input), inputToResult = SampledOneSided(input, on.Result);
            double sampled = Math.Max(resultToInput, inputToResult);
            Assert.True(inputToResult > resultToInput + 2 * rep.HausdorffTolerance, $"input to result {inputToResult}, result to input {resultToInput}");
            // the exact distance is at least the sampled one: the certified upper bound is above it, and the converged lower bound within the tolerance
            Assert.True(sampled <= rep.HausdorffUpper, $"sampled {sampled} above the certified upper bound {rep.HausdorffUpper}");
            Assert.True(rep.HausdorffLower >= sampled - rep.HausdorffTolerance, $"lower bound {rep.HausdorffLower}, sampled {sampled}");
            Assert.True(rep.HausdorffLower > 0.5 * on.UsedAlpha, $"lower {rep.HausdorffLower}, alpha {on.UsedAlpha}");
        }

        [Fact]
        public void PartialMovesAndLaterRounds_MoveMore()
        {
            // the L-shape at alpha d/20, offset d/1000: some vertices reach their target only in a later round (after a neighbour moved), others only
            // part of the way
            DMesh3 input = LShape();
            AlphaWrapSnapPass seen = null;
            var on = new MeshAlphaWrap(input) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true, ConfigureSnap = p => seen = p };
            Assert.True(on.Compute());
            int rounds = seen.RoundsRun;
            Assert.True(rounds >= 2, "rounds " + rounds);
            Assert.True(on.SnapReport.MovedPartly > 0);
            var one = new MeshAlphaWrap(input) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true, ConfigureSnap = p => p.Rounds = 1 };
            Assert.True(one.Compute());
            Assert.True(on.SnapReport.MovedFully > one.SnapReport.MovedFully, $"{on.SnapReport.MovedFully} with 4 rounds, {one.SnapReport.MovedFully} with 1");
            AssertClean(one.Result, "one round");
        }

        [Fact]
        public void HausdorffReport_IsTheCertifiedInterval()
        {
            // the report is MeshHausdorffDistance with CertifiedUpper (rounding included) on the snapped result and the input
            DMesh3 input = LShape();
            var on = Wrap(input, true);
            Func<bool, MeshHausdorffDistance> hd = certified => {
                var h = new MeshHausdorffDistance(on.Result, input) { Symmetric = true, CertifiedUpper = certified, Tolerance = 0.1 * on.UsedOffset };
                Assert.True(h.Compute());
                return h;
            };
            MeshHausdorffDistance c = hd(true), u = hd(false);
            Assert.Equal(c.UpperBound, on.SnapReport.HausdorffUpper);
            Assert.Equal(c.LowerBound, on.SnapReport.HausdorffLower);
            Assert.NotEqual(u.UpperBound, c.UpperBound);
        }

        [Fact]
        public void HausdorffReport_StoppedByTheBudget_IsStillACertifiedUpperBound()
        {
            // a thin plate (1/100 of its diagonal): where the wrap's two sides snap onto it, the bound needs many subdivisions (about 17 per triangle)
            DMesh3 input = AlphaWrapFeaturePassTests.PolyCube(10, 10, 1, (x, y, z) => true);
            MeshTransforms.Scale(input, 1, 1, 0.01 * Math.Sqrt(200));
            var full = Wrap(input, true, 4, 10000);
            Assert.True(full.SnapReport.HausdorffConverged);
            // a ceiling of 6000 subdivisions (2^19 lowered for the test; it needs about 55000): the interval is not narrowed to the tolerance,
            // but it still contains the exact distance, so it contains the converged interval's lower end and the sampled distances
            var cut = new MeshAlphaWrap(input) { RelativeAlpha = 4, RelativeOffset = 10000, SnapToInput = true, SnapHausdorffMaxSubdivisions = 6000 };
            Assert.True(cut.Compute());
            Assert.Equal("", Invariance.GeometricDifference(full.Result, cut.Result));
            MeshAlphaWrap.SnapToInputReport r = cut.SnapReport;
            Assert.False(r.HausdorffConverged);
            Assert.True(r.HausdorffUpper - r.HausdorffLower > r.HausdorffTolerance);
            Assert.True(r.HausdorffUpper >= full.SnapReport.HausdorffLower, $"{r.HausdorffUpper} below {full.SnapReport.HausdorffLower}");
            Assert.True(r.HausdorffLower <= full.SnapReport.HausdorffUpper);
            Assert.True(r.HausdorffUpper >= Math.Max(SampledOneSided(cut.Result, input), SampledOneSided(input, cut.Result)));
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
                Assert.Equal(r0.RefusedDegenerate + r0.RefusedFlip + r0.RefusedIntersection, r.RefusedDegenerate + r.RefusedFlip + r.RefusedIntersection);
                Assert.Equal(r0.MinAngleDegrees, r.MinAngleDegrees);
                Assert.Equal(r0.ShareBelow5Degrees, r.ShareBelow5Degrees);
                Assert.Equal(r0.HausdorffUpper, r.HausdorffUpper / s.Scale);
                Assert.Equal(r0.HausdorffLower, r.HausdorffLower / s.Scale);
            } else {
                Assert.True(r.MovedFullyShare >= 0.9, $"{s.Name}: moved fully {r.MovedFullyShare}");
                Assert.True(Math.Abs(r0.HausdorffUpper - r.HausdorffUpper / s.Scale) <= 0.1 * w0.UsedAlpha,
                    $"{s.Name}: Hausdorff {r.HausdorffUpper / s.Scale} against {r0.HausdorffUpper}");
            }
        }

        // a closed octahedron with corners at +-1 on the axes (vertex 4 is +z)
        static DMesh3 Octahedron()
        {
            var m = new DMesh3();
            int px = m.AppendVertex(new Vector3d(1, 0, 0)), py = m.AppendVertex(new Vector3d(0, 1, 0)), nx = m.AppendVertex(new Vector3d(-1, 0, 0)),
                ny = m.AppendVertex(new Vector3d(0, -1, 0)), pz = m.AppendVertex(new Vector3d(0, 0, 1)), nz = m.AppendVertex(new Vector3d(0, 0, -1));
            int[] ring = { px, py, nx, ny };
            for (int i = 0; i < 4; ++i) {
                m.AppendTriangle(ring[i], ring[(i + 1) % 4], pz);
                m.AppendTriangle(ring[(i + 1) % 4], ring[i], nz);
            }
            Assert.Equal("", MeshRobustRepair.NotCleanReason(m));
            return m;
        }

        static bool Move(Vector3d x, Action<AlphaWrapSnapPass> configure, out DMesh3 mesh)
        {
            mesh = Octahedron();
            var pass = new AlphaWrapSnapPass(mesh, Box());
            configure?.Invoke(pass);
            return pass.TestMove(4, x);
        }

        [Fact]
        public void RingCheck_EachCheckRefusesWhatOnlyItCatches()
        {
            // the apex through the equator into the lower pyramid: every ring triangle turns over, none crosses the rest (the fan stays inside the
            // lower pyramid, meeting it only at the shared edges): a closed surface still, but every ring triangle turned by 90 degrees or more
            Vector3d down = new Vector3d(0, 0, -0.5);
            Assert.False(Move(down, null, out _));
            Assert.True(Move(down, p => p.CheckFlip = false, out DMesh3 flipped));
            DMesh3 before = Octahedron();
            Assert.All(flipped.VtxTrianglesItr(4), t => Assert.True(flipped.GetTriNormal(t).Dot(before.GetTriNormal(t)) <= 0));
            // the apex onto the midpoint of the edge (+x, +y): that ring triangle is collinear (refused; without the degenerate check the flip check,
            // which needs a normal, refuses it too); 7e-12 above it: an area of 4.9e-12, not collinear and with a normal (the flip check's limit is
            // 1e-12 of the longest edge squared, 1e-12 here), but below the degenerate area of NotCleanReason (1e-12 of the squared diagonal, 1.2e-11),
            // which only the degenerate check refuses
            Assert.False(Move(new Vector3d(0.5, 0.5, 0), null, out _));
            Vector3d nearEdge = new Vector3d(0.5, 0.5, 7e-12);
            Assert.False(Move(nearEdge, null, out _));
            Assert.True(Move(nearEdge, p => p.CheckDegenerate = false, out DMesh3 thin));
            Assert.Equal("degenerate triangles", MeshRobustRepair.NotCleanReason(thin));
            // a second part, a small cube at (0.1, 0.1, 1.2) above the apex, and the apex lifted to z = 1.5: the ring triangles turn by less than 90
            // degrees and stay large, but the raised fan cuts through the cube (at z = 1.2 its section is |x| + |y| = 0.2, the cube spans 0.1 to 0.3)
            Vector3d up = new Vector3d(0, 0, 1.5);
            Func<DMesh3, DMesh3> withCube = m => {
                MeshEditor.Append(m, new TrivialBox3Generator() { Box = new Box3d(new Vector3d(0.1, 0.1, 1.2), new Vector3d(0.05, 0.05, 0.05)) }.Generate().MakeDMesh());
                return m;
            };
            DMesh3 two = withCube(Octahedron());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(two));
            Assert.False(new AlphaWrapSnapPass(two, Box()).TestMove(4, up));
            DMesh3 crossing = withCube(Octahedron());
            Assert.True(new AlphaWrapSnapPass(crossing, Box()) { CheckIntersections = false }.TestMove(4, up));
            Assert.Equal("self-intersections", MeshRobustRepair.NotCleanReason(crossing));
            Assert.True(Move(up, null, out DMesh3 alone), "without the cube the same move is made");
            // a move that keeps the octahedron clean is made
            Assert.True(Move(new Vector3d(0.1, 0.1, 0.8), null, out DMesh3 fine));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(fine));
        }

        [Fact]
        public void RingCheck_TwoRingTrianglesCrossingEachOther_RefusesTheMove()
        {
            // a fan alone (no other triangles: only the pairs within the ring can be hit): 7 ring vertices at angles 2 pi i / 7, the centre moved to
            // (0.25, 1, 0); no ring triangle turns by 90 degrees or becomes degenerate, but two of them cross each other
            double[] radius = { 0.5, 0.5, 1.25, 1.25, 1.25, 1.25, 1.25 }, z = { 0, -0.5, -0.25, 0, 0.25, -0.5, -0.5 };
            Func<DMesh3> fan = () => {
                var m = new DMesh3();
                int c = m.AppendVertex(Vector3d.Zero);
                var r = new int[7];
                for (int i = 0; i < 7; ++i)
                    r[i] = m.AppendVertex(new Vector3d(radius[i] * Math.Cos(2 * Math.PI * i / 7), radius[i] * Math.Sin(2 * Math.PI * i / 7), z[i]));
                for (int i = 0; i < 7; ++i) m.AppendTriangle(c, r[i], r[(i + 1) % 7]);
                return m;
            };
            Vector3d x = new Vector3d(0.25, 1, 0);
            DMesh3 before = fan();
            Assert.Equal(0, MeshRepairMetrics.SelfIntersectionsAtMost(before, 10));
            var pass = new AlphaWrapSnapPass(before, Box());
            Assert.False(pass.TestMove(0, x));
            Assert.Equal(1, pass.RefusedIntersection);
            Assert.Equal(0, pass.RefusedFlip + pass.RefusedDegenerate);
            DMesh3 crossing = fan();
            Assert.True(new AlphaWrapSnapPass(crossing, Box()) { CheckIntersections = false }.TestMove(0, x));
            Assert.True(MeshRepairMetrics.SelfIntersectionsAtMost(crossing, 10) > 0);
        }

        [Fact]
        public void RingCheck_SeesTheTrianglesWhereAnEarlierMoveLeftThem()
        {
            // two octahedra: O at the origin, P at x = 10 (radius 0.5). First P's -x corner moves to (1.6, 0, 0): its triangles leave their boxes
            // and reach in front of O. Then O's +x corner moves to (2, 0, 0): its spike runs into P's; the check must find P's triangles by their
            // new boxes (one pass, one grid, kept up to date by the first move)
            DMesh3 m = Octahedron();
            DMesh3 p = Octahedron();
            MeshTransforms.Scale(p, 0.5);
            MeshTransforms.Translate(p, new Vector3d(10, 0, 0));
            MeshEditor.Append(m, p);
            int pTip = 6 + 2;                 // P's vertex at (-0.5, 0, 0) + (10, 0, 0)
            Assert.Equal(new Vector3d(9.5, 0, 0), m.GetVertex(pTip));
            Assert.Equal(new Vector3d(1, 0, 0), m.GetVertex(0));
            var pass = new AlphaWrapSnapPass(m, Box());
            Assert.True(pass.TestMove(pTip, new Vector3d(1.6, 0, 0)));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(m));
            Assert.False(pass.TestMove(0, new Vector3d(2, 0, 0)));
            Assert.Equal(1, pass.RefusedIntersection);
            // the same second move on a fresh grid is refused too, and without the check it intersects
            Assert.False(new AlphaWrapSnapPass(new DMesh3(m), Box()).TestMove(0, new Vector3d(2, 0, 0)));
            DMesh3 crossing = new DMesh3(m);
            Assert.True(new AlphaWrapSnapPass(crossing, Box()) { CheckIntersections = false }.TestMove(0, new Vector3d(2, 0, 0)));
            Assert.Equal("self-intersections", MeshRobustRepair.NotCleanReason(crossing));
        }

        [Fact]
        public void HausdorffBudget_IsCappedByTheCeiling()
        {
            const int ceiling = 1 << 19;
            Assert.Equal(64 * 100, MeshAlphaWrap.SnapHausdorffBudget(100, ceiling));
            Assert.Equal(64 * 8191, MeshAlphaWrap.SnapHausdorffBudget(8191, ceiling));
            Assert.Equal(ceiling, MeshAlphaWrap.SnapHausdorffBudget(8192, ceiling));
            Assert.Equal(ceiling, MeshAlphaWrap.SnapHausdorffBudget(1000000, ceiling));
            Assert.Equal(ceiling, MeshAlphaWrap.SnapHausdorffBudget(4000000000L, ceiling));      // (64 T beyond int: no overflow)
            Assert.Equal(1, MeshAlphaWrap.SnapHausdorffBudget(0, ceiling));
            Assert.Equal(ceiling, new MeshAlphaWrap(Box()).SnapHausdorffMaxSubdivisions);
        }

        [Fact]
        public void RingCheck_ADegenerateRestTriangleInTheWay_RefusesTheMove()
        {
            // a collinear triangle (a separate part) inside the moved ring, in the box of its triangles: the exact test beyond shared vertices is not
            // defined for it, so the move is refused rather than left untested; without it the same move is made
            Vector3d target = new Vector3d(0.1, 0.1, 0.8);
            Assert.True(Move(target, null, out _));
            DMesh3 m = Octahedron();
            m.AppendTriangle(m.AppendVertex(new Vector3d(0.0625, 0.0625, 0.5)), m.AppendVertex(new Vector3d(0.125, 0.125, 0.5)), m.AppendVertex(new Vector3d(0.1875, 0.1875, 0.5)));      // (exactly collinear in binary)
            Assert.False(new AlphaWrapSnapPass(m, Box()).TestMove(4, target));
        }

        [Fact]
        public void InputWithADegenerateTriangle_IsSnappedClean()
        {
            // a zero-area triangle on the box's top face (collinear corners) among its triangles: no target on it can make a ring degenerate
            DMesh3 input = Box();
            input.AppendTriangle(input.AppendVertex(new Vector3d(1, 1, 2)), input.AppendVertex(new Vector3d(2, 1.5, 2)), input.AppendVertex(new Vector3d(3, 2, 2)));
            var on = Wrap(input, true);
            AssertClean(on.Result, "degenerate input triangle");
            Assert.True(on.SnapReport.MovedFullyShare >= 0.9);
        }

        [Fact]
        public void PointLimitReached_IsNotSnapped()
        {
            DMesh3 input = AlphaWrapTests.Ellipsoid(1, 1, 1);
            var off = new MeshAlphaWrap(input) { MaxSteinerPoints = 30 };
            Assert.False(off.Compute());
            var on = new MeshAlphaWrap(input) { MaxSteinerPoints = 30, SnapToInput = true };
            Assert.False(on.Compute());
            Assert.Equal(MeshAlphaWrap.WrapStatus.PointLimitReached, on.Status);
            Assert.Null(on.SnapReport);
            Assert.Equal("", Invariance.GeometricDifference(off.Result, on.Result));
        }

        [Fact]
        public void Cancel_DuringTheHausdorffReport_EvenIfCancelFReturnsTrueOnlyOnce()
        {
            // CancelF true on one call only, the first after the snap pass (in the Hausdorff report): the cancel is seen and kept
            bool fired = false;
            var w = new MeshAlphaWrap(LShape()) { RelativeAlpha = RelAlpha, RelativeOffset = RelOffset, SnapToInput = true };
            w.CancelF = () => {
                if (!fired && w.PhaseMilliseconds.ContainsKey("snap")) { fired = true; return true; }
                return false;
            };
            Assert.False(w.Compute());
            Assert.True(fired);
            Assert.Equal(MeshAlphaWrap.WrapStatus.Cancelled, w.Status);
            Assert.Null(w.Result);
            Assert.Null(w.SnapReport);
        }

        [Fact]
        public void IntersectionCheck_IsNeededOnARealWrap()
        {
            // a thin plate (1e-3 of its diagonal) at alpha d/4, offset d/300: without the exact intersection check the snap leaves self-intersections
            DMesh3 input = AlphaWrapFeaturePassTests.PolyCube(10, 10, 1, (x, y, z) => true);
            MeshTransforms.Scale(input, 1, 1, 1e-3 * Math.Sqrt(200));
            var w = new MeshAlphaWrap(input) { RelativeAlpha = 4, RelativeOffset = 300, SnapToInput = true, SnapHausdorffMaxSubdivisions = 1 };
            Assert.True(w.Compute());
            AssertClean(w.Result, "with the check");
            var off = new MeshAlphaWrap(input) { RelativeAlpha = 4, RelativeOffset = 300, SnapToInput = true, SnapHausdorffMaxSubdivisions = 1,
                ConfigureSnap = p => p.CheckIntersections = false };
            Assert.True(off.Compute());
            Assert.True(MeshRepairMetrics.SelfIntersectionsAtMost(off.Result, 10) > 0);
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
                Assert.Equal(one.SnapReport.HausdorffLower, all.SnapReport.HausdorffLower);
                Assert.Equal(one.SnapReport.MovedFully, all.SnapReport.MovedFully);
                Assert.Equal(one.SnapReport.MovedPartly, all.SnapReport.MovedPartly);
                Assert.Equal(one.SnapReport.RefusedIntersection, all.SnapReport.RefusedIntersection);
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

        [Fact]
        public void TriangleHashGrid_QueryReadOnly_MatchesQuery_AndConcurrentSafe()
        {
            var grid = new TriangleHashGrid(new Vector3d(-5, -5, -5), 1.0);
            var truth = new Dictionary<int, AxisAlignedBox3d>();
            var rnd = new Random(42);
            for (int t = 0; t < 400; ++t) {
                Vector3d c = new Vector3d(rnd.NextDouble() * 10 - 5, rnd.NextDouble() * 10 - 5, rnd.NextDouble() * 10 - 5);
                double ext = (t % 25 == 0) ? 3.5 : (t % 50 == 1) ? 50.0 : 0.4; // normal and multi-level
                var b = new AxisAlignedBox3d(c - new Vector3d(ext, ext, ext), c + new Vector3d(ext, ext, ext));
                grid.Insert(t, b);
                truth[t] = b;
            }
            // Truly unplaced triangles (Level < 0): huge box exceeding all 20 levels, out-of-key-range far box, and non-finite box
            var b400 = new AxisAlignedBox3d(new Vector3d(-1e18, -1e18, -1e18), new Vector3d(1e18, 1e18, 1e18));
            var b401 = new AxisAlignedBox3d(new Vector3d(1e25, 0, 0), new Vector3d(1e25 + 1, 1, 1));
            var b402 = new AxisAlignedBox3d(new Vector3d(double.PositiveInfinity, 0, 0), new Vector3d(double.PositiveInfinity, 1, 1));
            grid.Insert(400, b400); truth[400] = b400;
            grid.Insert(401, b401); truth[401] = b401;
            grid.Insert(402, b402); truth[402] = b402;
            for (int t = 0; t < 400; t += 11) {
                grid.Remove(t);
                truth.Remove(t);
            }

            // Exercise TriangleHashGrid.Update: same-cell level-0 update, same-count cross-cell move (1 cell -> different 1 cell),
            // and multi-level shrink (level > 0 -> level 0)
            var u2a = new AxisAlignedBox3d(new Vector3d(0.1, 0.1, 0.1), new Vector3d(0.2, 0.2, 0.2));
            var u2b = new AxisAlignedBox3d(new Vector3d(0.11, 0.11, 0.11), new Vector3d(0.21, 0.21, 0.21));
            var u3a = new AxisAlignedBox3d(new Vector3d(-2.9, -2.9, -2.9), new Vector3d(-2.8, -2.8, -2.8));
            var u3b = new AxisAlignedBox3d(new Vector3d(3.1, 3.1, 3.1), new Vector3d(3.2, 3.2, 3.2));
            var u25 = new AxisAlignedBox3d(new Vector3d(-0.1, -0.1, -0.1), new Vector3d(0.1, 0.1, 0.1));
            grid.Update(2, u2a); truth[2] = u2a;
            grid.Update(2, u2b); truth[2] = u2b;   // same level-0 cell
            grid.Update(3, u3a); truth[3] = u3a;   // single level-0 cell
            grid.Update(3, u3b); truth[3] = u3b;   // different single level-0 cell (same count == 1, keys differ)
            grid.Update(25, u25); truth[25] = u25; // level > 0 -> level 0

            Assert.Equal(truth.Count, grid.Count);
            foreach (var kv in truth) {
                Assert.True(grid.TryGetBox(kv.Key, out AxisAlignedBox3d stored));
                Assert.Equal(kv.Value, stored);
            }

            var queries = new List<AxisAlignedBox3d>();
            for (int q = 0; q < 120; ++q) {
                Vector3d c = new Vector3d(rnd.NextDouble() * 12 - 6, rnd.NextDouble() * 12 - 6, rnd.NextDouble() * 12 - 6);
                double r = (q % 15 == 0) ? 4.0 : 0.7;
                queries.Add(new AxisAlignedBox3d(c - new Vector3d(r, r, r), c + new Vector3d(r, r, r)));
            }
            // Explicit queries on updated triangles' old and new boxes (catches stale cells on cross-cell/level Update)
            queries.Add(u3a);
            queries.Add(u3b);
            queries.Add(u2b);
            queries.Add(u25);
            // Boundary-touching, far-unplaced, and non-finite boxes
            queries.Add(new AxisAlignedBox3d(new Vector3d(0, 0, 0), new Vector3d(0, 0, 0)));
            queries.Add(new AxisAlignedBox3d(new Vector3d(-5, -5, -5), new Vector3d(5, 5, 5)));
            queries.Add(new AxisAlignedBox3d(new Vector3d(1e25, 0, 0), new Vector3d(1e25 + 1, 1, 1)));
            queries.Add(new AxisAlignedBox3d(new Vector3d(double.NaN, 0, 0), new Vector3d(1, 1, 1)));
            queries.Add(new AxisAlignedBox3d(new Vector3d(double.NegativeInfinity, 0, 0), new Vector3d(double.PositiveInfinity, 1, 1)));

            static bool isFiniteBox(AxisAlignedBox3d b)
            {
                double s = b.Min.x + b.Min.y + b.Min.z + b.Max.x + b.Max.y + b.Max.z;
                return !(double.IsNaN(s) || double.IsInfinity(s));
            }
            static bool closedOverlap(AxisAlignedBox3d a, AxisAlignedBox3d b)
            {
                return a.Min.x <= b.Max.x && b.Min.x <= a.Max.x
                    && a.Min.y <= b.Max.y && b.Min.y <= a.Max.y
                    && a.Min.z <= b.Max.z && b.Min.z <= a.Max.z;
            }

            // Independent brute-force reference over truth (does not read grid's cells), checked against both Query and QueryReadOnly
            var expected = new int[queries.Count][];
            var buf = new TriangleHashGrid.QueryBuffer();
            bool sawUnplacedHuge = false, sawUnplacedFar = false, sawUnplacedInf = false;
            for (int q = 0; q < queries.Count; ++q) {
                AxisAlignedBox3d qb = queries[q];
                var brute = new List<int>();
                foreach (var kv in truth) {
                    if (!isFiniteBox(kv.Value) || closedOverlap(kv.Value, qb))
                        brute.Add(kv.Key);
                }
                brute.Sort();
                expected[q] = brute.ToArray();

                var fromQuery = new List<int>();
                grid.Query(qb, tid => fromQuery.Add(tid));
                fromQuery.Sort();
                Assert.Equal(expected[q], fromQuery.ToArray());

                grid.QueryReadOnly(qb, buf);
                var got = new List<int>(buf.Results);
                // No duplicates
                Assert.Equal(got.Count, new HashSet<int>(got).Count);
                got.Sort();
                Assert.Equal(expected[q], got.ToArray());
                if (got.Contains(400)) sawUnplacedHuge = true;
                if (got.Contains(401)) sawUnplacedFar = true;
                if (got.Contains(402)) sawUnplacedInf = true;
            }
            Assert.True(sawUnplacedHuge && sawUnplacedFar && sawUnplacedInf, "unplaced triangles must be returned by QueryReadOnly");

            // Concurrent read stress test across 4 threads reusing per-thread QueryBuffers
            var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
            using (var team = new WorkerTeam(4)) {
                team.For(4, worker => {
                    var localBuf = new TriangleHashGrid.QueryBuffer();
                    for (int rep = 0; rep < 4; ++rep) {
                        for (int q = 0; q < queries.Count; ++q) {
                            grid.QueryReadOnly(queries[q], localBuf);
                            var got = localBuf.Results.ToArray();
                            Array.Sort(got);
                            if (got.Length != expected[q].Length) {
                                errors.Add($"w={worker} q={q}: len {got.Length} != {expected[q].Length}");
                                return;
                            }
                            for (int i = 0; i < got.Length; ++i) {
                                if (got[i] != expected[q][i]) {
                                    errors.Add($"w={worker} q={q}: idx {i} {got[i]} != {expected[q][i]}");
                                    return;
                                }
                            }
                        }
                    }
                });
            }
            Assert.Empty(errors);
        }

        [Fact]
        public void BoxConflictSet_ClosedOverlap_WideBoxSolo_AndExactScaleInvariance()
        {
            var cs = new AlphaWrapVertexRounds.BoxConflictSet(Vector3d.Zero, 1.0);
            cs.BeginRound();
            var b0 = new AxisAlignedBox3d(new Vector3d(0.1, 0.1, 0.1), new Vector3d(1.0, 1.0, 1.0));
            var bTouch = new AxisAlignedBox3d(new Vector3d(1.0, 0.1, 0.1), new Vector3d(1.9, 1.0, 1.0)); // shares x=1.0
            var bDisjoint = new AxisAlignedBox3d(new Vector3d(2.1, 0.1, 0.1), new Vector3d(2.9, 0.9, 0.9));
            var bWide = new AxisAlignedBox3d(new Vector3d(10, 10, 10), new Vector3d(20, 20, 20)); // > 27 cells

            Assert.True(cs.TryReserve(ref b0));
            Assert.False(cs.TryReserve(ref bTouch));
            Assert.False(cs.TryReserve(ref bWide));
            Assert.False(cs.HasWide);
            Assert.True(cs.TryReserve(ref bDisjoint));

            // Wide box admitted alone on fresh round, blocks any further box
            cs.BeginRound();
            Assert.True(cs.TryReserve(ref bWide));
            Assert.True(cs.HasWide);
            Assert.False(cs.TryReserve(ref b0));

            // Exact 2^k scale invariance
            double s = ExactPoint3.ScaleB(1.0, 20);
            var csScaled = new AlphaWrapVertexRounds.BoxConflictSet(Vector3d.Zero, s);
            csScaled.BeginRound();
            var b0s = new AxisAlignedBox3d(b0.Min * s, b0.Max * s);
            var bTouchS = new AxisAlignedBox3d(bTouch.Min * s, bTouch.Max * s);
            var bDisjointS = new AxisAlignedBox3d(bDisjoint.Min * s, bDisjoint.Max * s);
            Assert.True(csScaled.TryReserve(ref b0s));
            Assert.False(csScaled.TryReserve(ref bTouchS));
            Assert.True(csScaled.TryReserve(ref bDisjointS));
        }

        [Fact]
        public void SnapPass_Rounds_BitIdenticalAcrossMaxThreads_AndSerialFallbackClean()
        {
            // Thin plate exercises intersection refusals and partial moves across multiple rounds
            DMesh3 input = AlphaWrapFeaturePassTests.PolyCube(10, 10, 1, (x, y, z) => true);
            MeshTransforms.Scale(input, 1, 1, 1e-3 * Math.Sqrt(200));
            var wrap = new MeshAlphaWrap(input) { RelativeAlpha = 4, RelativeOffset = 300 };
            Assert.True(wrap.Compute(), wrap.Error);

            AlphaWrapSnapPass run(int maxThreads, int window)
            {
                var p = new AlphaWrapSnapPass(new DMesh3(wrap.Result, true), input) {
                    MaxThreads = maxThreads, RoundWindow = window
                };
                Assert.True(p.Compute());
                AssertClean(p.Mesh, $"threads={maxThreads} window={window}");
                return p;
            }

            var t1 = run(1, AlphaWrapVertexRounds.DefaultRoundWindow);
            Assert.True(t1.SubRoundsRun > 0, "expected sub-rounds to run");
            Assert.True(t1.RefusedIntersection > 0, "expected intersection refusals on thin plate");
            // Different thread counts AND repeated runs at the same thread count must all be bit-identical
            foreach (int mt in new[] { 1, 2, 2, 4, 4, 8, 0 }) {
                var tk = run(mt, AlphaWrapVertexRounds.DefaultRoundWindow);
                Assert.Equal("", Invariance.GeometricDifference(t1.Mesh, tk.Mesh));
                Assert.Equal(t1.MovedFully, tk.MovedFully);
                Assert.Equal(t1.MovedPartly, tk.MovedPartly);
                Assert.Equal(t1.NotMoved, tk.NotMoved);
                Assert.Equal(t1.RoundsRun, tk.RoundsRun);
                Assert.Equal(t1.SubRoundsRun, tk.SubRoundsRun);
                Assert.Equal(t1.RefusedDegenerate, tk.RefusedDegenerate);
                Assert.Equal(t1.RefusedFlip, tk.RefusedFlip);
                Assert.Equal(t1.RefusedIntersection, tk.RefusedIntersection);
            }

            // Serial fallback (RoundWindow = 0) stays clean, moves most vertices, and matches RoundWindow = 1 bit-for-bit
            var serial = run(1, 0);
            Assert.True((double)serial.MovedFully / serial.Vertices >= 0.8);
            var w1 = run(1, 1);
            Assert.Equal("", Invariance.GeometricDifference(serial.Mesh, w1.Mesh));
            Assert.Equal(serial.MovedFully, w1.MovedFully);
            Assert.Equal(serial.MovedPartly, w1.MovedPartly);
            Assert.Equal(serial.NotMoved, w1.NotMoved);
            Assert.Equal(serial.RefusedDegenerate, w1.RefusedDegenerate);
            Assert.Equal(serial.RefusedFlip, w1.RefusedFlip);
            Assert.Equal(serial.RefusedIntersection, w1.RefusedIntersection);
        }

        [Fact]
        public void SnapPass_RoundsZero_CountsVerticesAlreadyOnInputAsMovedFully()
        {
            DMesh3 input = Octahedron();
            foreach (int window in new[] { 0, AlphaWrapVertexRounds.DefaultRoundWindow }) {
                var pass = new AlphaWrapSnapPass(new DMesh3(input, true), input) { Rounds = 0, RoundWindow = window };
                Assert.True(pass.Compute());
                Assert.Equal(input.VertexCount, pass.MovedFully);
                Assert.Equal(0, pass.MovedPartly);
                Assert.Equal(0, pass.NotMoved);
            }
        }

        [Fact]
        public void SnapPass_CancelMidRounds_LeavesCleanMesh()
        {
            DMesh3 input = LShape();
            var wrap = Wrap(input, false);
            int calls = 0;
            var pass = new AlphaWrapSnapPass(new DMesh3(wrap.Result, true), input) {
                MaxThreads = 2,
                RoundWindow = 32,
                CancelF = () => ++calls >= 6
            };
            Assert.False(pass.Compute());
            Assert.True(pass.SubRoundsRun > 0);
            AssertClean(pass.Mesh, "cancelled mid-rounds");
        }

        [Fact]
        public void FastOneRing_MatchesIterators_IncludingSpilledValence()
        {
            // Fan of 20 triangles around vertex 0 forces SmallListSet to spill past BLOCKSIZE (8) into linked_store
            var mesh = new DMesh3();
            int center = mesh.AppendVertex(Vector3d.Zero);
            const int n = 20;
            int[] rim = new int[n];
            for (int i = 0; i < n; ++i) {
                double a = 2 * Math.PI * i / n;
                rim[i] = mesh.AppendVertex(new Vector3d(Math.Cos(a), Math.Sin(a), (i % 3) * 0.1));
            }
            for (int i = 0; i < n; ++i)
                mesh.AppendTriangle(center, rim[i], rim[(i + 1) % n]);

            foreach (int vid in mesh.VertexIndices()) {
                var expTris = new List<int>(mesh.VtxTrianglesItr(vid));
                var gotTris = new List<int>();
                mesh.GetVtxTrianglesFast(vid, gotTris);
                Assert.Equal(expTris, gotTris);

                var expNbrs = new List<int>(mesh.VtxVerticesItr(vid));
                var gotNbrs = new List<int>();
                mesh.GetVtxNeighborsFast(vid, gotNbrs);
                Assert.Equal(expNbrs, gotNbrs);

                var expBox = new AxisAlignedBox3d(mesh.GetVertex(vid));
                foreach (int t in expTris) {
                    Index3i tv = mesh.GetTriangle(t);
                    expBox.Contain(mesh.GetVertex(tv.a));
                    expBox.Contain(mesh.GetVertex(tv.b));
                    expBox.Contain(mesh.GetVertex(tv.c));
                }
                Assert.Equal(expBox, mesh.GetVtxOneRingBounds(vid));
            }
        }

        [Fact]
        public void WorkerTeam_ForWithWorkerId_CoversAllIndicesWithValidIds()
        {
            const int N = 500;
            foreach (int threads in new[] { 1, 2, 4 }) {
                var hits = new int[N];
                var badWorker = 0;
                using (var team = new WorkerTeam(threads)) {
                    team.For(N, (idx, wid) => {
                        if (wid < 0 || wid >= threads)
                            System.Threading.Interlocked.Increment(ref badWorker);
                        System.Threading.Interlocked.Increment(ref hits[idx]);
                    });
                }
                Assert.Equal(0, badWorker);
                for (int i = 0; i < N; ++i)
                    Assert.Equal(1, hits[i]);
            }
        }

        [Fact]
        public void ClusteredSingleCell_StaysLinear_AndInvalidOneRingSafe()
        {
            // Invalid vertex IDs must not throw in GetVtxOneRingBounds
            var tiny = Octahedron();
            Assert.Equal(AxisAlignedBox3d.Empty, tiny.GetVtxOneRingBounds(-1));
            Assert.Equal(AxisAlignedBox3d.Empty, tiny.GetVtxOneRingBounds(9999));

            // Multi-scale input: a fine radius-0.1 sphere (~1538 vertices) plus a size-100 tetrahedron so mean_edge_length
            // (~0.4 -> cellSize ~0.6 > sphere diameter 0.2) puts all sphere vertices into the same BoxConflictSet cell while
            // sphere triangle area (~5e-5) stays well above minArea (~1e-8). Without MaxConsecutiveConflicts, this is O(K^2).
            var gen = new Sphere3Generator_NormalizedCube() { Radius = 0.1, EdgeVertices = 16 };
            gen.Generate();
            DMesh3 mesh = gen.MakeDMesh();
            DMesh3 input = new DMesh3(mesh, true);
            MeshTransforms.Scale(mesh, 1.005, 1.005, 1.005); // offset shell around input
            var big = new DMesh3();
            int b0 = big.AppendVertex(new Vector3d(10, 0, 0));
            int b1 = big.AppendVertex(new Vector3d(110, 0, 0));
            int b2 = big.AppendVertex(new Vector3d(10, 100, 0));
            int b3 = big.AppendVertex(new Vector3d(10, 0, 100));
            big.AppendTriangle(b0, b2, b1);
            big.AppendTriangle(b0, b1, b3);
            big.AppendTriangle(b1, b2, b3);
            big.AppendTriangle(b2, b0, b3);
            MeshEditor.Append(mesh, big);
            MeshEditor.Append(input, big);

            var pass = new AlphaWrapSnapPass(mesh, input) { MaxThreads = 2 };
            Assert.True(pass.Compute());
            // Deterministic O(N) bound: with MaxConsecutiveConflicts = 256, clustered single-cell probes stay <= ~130 * V per round
            // (unbounded O(K^2) scan would take ~770 * V per round, > 1.1M probes per round for 1542 vertices).
            long probeLimit = 200L * Math.Max(1, pass.RoundsRun) * pass.Vertices;
            Assert.True(pass.ConflictProbes > 0 && pass.ConflictProbes <= probeLimit,
                $"clustered snap probes {pass.ConflictProbes} exceeded O(N) bound {probeLimit} (rounds={pass.RoundsRun}, verts={pass.Vertices}, subRounds={pass.SubRoundsRun})");
            Assert.Equal(mesh.VertexCount, pass.MovedFully + pass.MovedPartly + pass.NotMoved);
            Assert.True(pass.MovedFully > 1000, $"expected fine sphere vertices to snap, got {pass.MovedFully}");
            AssertClean(pass.Mesh, "clustered single-cell snap");
        }
    }
}
