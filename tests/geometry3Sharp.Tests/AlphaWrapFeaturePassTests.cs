using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// AlphaWrapFeaturePass (Alpha Wrap 3.0 lever 6, the sharp-feature pass on the raw wrap): the concave crease of an L-shaped
    /// block, which the wrap rounds off, comes back on the offset surface's miter line; the wrap's guarantees stay (closed,
    /// manifold, no self-intersections, no contact with the input, vertices at least 0.9 offset from it); the pass is
    /// deterministic, scale invariant (2^k bit for bit), reusable, cancellable, and does not sweep over input it skips.
    /// </summary>
    public class AlphaWrapFeaturePassTests
    {
        const double RelAlpha = 60, RelOffset = 600;

        // solid unit cells of an nx x ny x nz grid, every boundary cell face as two outward triangles
        internal static DMesh3 PolyCube(int nx, int ny, int nz, Func<int, int, int, bool> solid)
        {
            Func<int, int, int, bool> s = (x, y, z) => x >= 0 && y >= 0 && z >= 0 && x < nx && y < ny && z < nz && solid(x, y, z);
            var mesh = new DMesh3();
            var ids = new Dictionary<(int, int, int), int>();
            Func<int, int, int, int> vid = (x, y, z) => {
                if (!ids.TryGetValue((x, y, z), out int id)) { id = mesh.AppendVertex(new Vector3d(x, y, z)); ids[(x, y, z)] = id; }
                return id;
            };
            int[][] dirs = { new[] { 1, 0, 0 }, new[] { -1, 0, 0 }, new[] { 0, 1, 0 }, new[] { 0, -1, 0 }, new[] { 0, 0, 1 }, new[] { 0, 0, -1 } };
            for (int x = 0; x < nx; ++x) for (int y = 0; y < ny; ++y) for (int z = 0; z < nz; ++z) {
                if (!s(x, y, z)) continue;
                foreach (int[] d in dirs) {
                    if (s(x + d[0], y + d[1], z + d[2])) continue;
                    int ax = d[0] != 0 ? 0 : (d[1] != 0 ? 1 : 2), u = (ax + 1) % 3, v = (ax + 2) % 3;
                    int[] c = { x, y, z };
                    if (d[ax] > 0) c[ax] += 1;
                    var q = new int[4][];
                    for (int k = 0; k < 4; ++k) {
                        q[k] = new[] { c[0], c[1], c[2] };
                        if (k == 1 || k == 2) q[k][u] += 1;
                        if (k == 2 || k == 3) q[k][v] += 1;
                    }
                    int i0 = vid(q[0][0], q[0][1], q[0][2]), i1 = vid(q[1][0], q[1][1], q[1][2]), i2 = vid(q[2][0], q[2][1], q[2][2]), i3 = vid(q[3][0], q[3][1], q[3][2]);
                    if (d[ax] > 0) { mesh.AppendTriangle(i0, i1, i2); mesh.AppendTriangle(i0, i2, i3); }
                    else { mesh.AppendTriangle(i0, i2, i1); mesh.AppendTriangle(i0, i3, i2); }
                }
            }
            return mesh;
        }

        // an L-shaped block 10 x 10 x 4 without the quadrant x, y >= 5: a re-entrant (concave) edge along x = y = 5
        internal static DMesh3 LShape() { return PolyCube(10, 10, 4, (x, y, z) => !(x >= 5 && y >= 5)); }

        static MeshAlphaWrap Wrap(DMesh3 input, double relAlpha = RelAlpha)
        {
            var w = new MeshAlphaWrap(input) { RelativeAlpha = relAlpha, RelativeOffset = 10 * relAlpha };
            Assert.True(w.Compute(), w.Error);
            return w;
        }

        // share of points on the concave crease's miter line (x = y = 5 + offset, z in [0.5, 3.5], mapped by s) within one offset of a
        // sharp edge (dihedral above 60 degrees) of m
        internal static double ConcaveCoverage(DMesh3 m, double offset, Similarity s)
        {
            var sharp = new List<Segment3d>();
            foreach (int eid in m.EdgeIndices()) {
                Index2i et = m.GetEdgeT(eid);
                if (et.b < 0) continue;
                if (m.GetTriNormal(et.a).Dot(m.GetTriNormal(et.b)) > Math.Cos(60 * MathUtil.Deg2Rad)) continue;
                Index2i ev = m.GetEdgeV(eid);
                sharp.Add(new Segment3d(m.GetVertex(ev.a), m.GetVertex(ev.b)));
            }
            double o = offset / s.Scale;
            int n = 40, hit = 0;
            for (int k = 0; k < n; ++k) {
                Vector3d p = s.Apply(new Vector3d(5 + o, 5 + o, 0.5 + 3.0 * k / (n - 1)));
                if (sharp.Any(g => g.DistanceSquared(p) <= offset * offset)) hit++;
            }
            return (double)hit / n;
        }

        // the wrap's guarantees on m: clean (closed, manifold, no self-intersections), no contact with the input (exact), every
        // vertex at least 0.9 offset (less the rounding) from the input, the input enclosed (winding number 1)
        internal static void AssertGuarantees(DMesh3 m, DMesh3 input, double offset, string what)
        {
            Assert.True(MeshRobustRepair.NotCleanReason(m) == "", what + ": " + MeshRobustRepair.NotCleanReason(m));
            var tree = new DMeshAABBTree3(input, true);
            var tris = m.TriangleIndices().Select(t => { Index3i v = m.GetTriangle(t); return new Triangle3d(m.GetVertex(v.a), m.GetVertex(v.b), m.GetVertex(v.c)); }).ToList();
            Assert.False(Reducer.TrianglesTouch(tree, tris), what + ": touches the input");
            double dmin = m.VertexIndices().Min(v => { tree.FindNearestTriangle(m.GetVertex(v), out double d2); return Math.Sqrt(d2); });
            Assert.True(dmin >= (0.9 - 1e-9) * offset, $"{what}: vertex {dmin / offset} offsets from the input");
            // enclosure as such: every input vertex and triangle centroid has winding number 1 with respect to m
            var wt = new DMeshAABBTree3(m, true);
            foreach (int v in input.VertexIndices())
                Assert.True(Math.Abs(wt.WindingNumber(input.GetVertex(v)) - 1) < 0.01, $"{what}: input vertex {v} not enclosed");
            foreach (int t in input.TriangleIndices())
                Assert.True(Math.Abs(wt.WindingNumber(input.GetTriCentroid(t)) - 1) < 0.01, $"{what}: input triangle {t} not enclosed");
        }

        [Fact]
        public void LShape_RecoversTheConcaveCrease_KeepsTheGuarantees()
        {
            DMesh3 input = LShape();
            MeshAlphaWrap w = Wrap(input);
            double before = ConcaveCoverage(w.Result, w.UsedOffset, Similarity.Identity);
            var pass = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
            Assert.True(pass.Compute());
            double after = ConcaveCoverage(pass.Mesh, w.UsedOffset, Similarity.Identity);
            Assert.True(before < 0.3 && after > 0.8, $"concave crease coverage {before} -> {after}");
            Assert.True(pass.PlaneMoves > 0 && pass.CreaseSnaps > 0 && pass.InputCreases > 0);
            AssertGuarantees(pass.Mesh, input, w.UsedOffset, "after the pass");
            // the angle floors hold per operation, so also globally: min angle >= min(the wrap's, 10), max <= max(the wrap's, 150)
            double minBefore, maxBefore, minAfter, maxAfter, s1;
            MeshRobustRepair.angle_stats(w.Result, out minBefore, out maxBefore, out s1);
            MeshRobustRepair.angle_stats(pass.Mesh, out minAfter, out maxAfter, out s1);
            Assert.True(minAfter >= Math.Min(minBefore, 10) - 1e-6 && maxAfter <= Math.Max(maxBefore, 150) + 1e-6,
                $"angles {minBefore} / {maxBefore} -> {minAfter} / {maxAfter}");
            // and through the simplification, as the pipeline runs it
            DMesh3 simplified = MeshRobustRepair.SimplifyWithin(pass.Mesh, 0.5 * w.UsedOffset, 0.5 * w.UsedOffset, true, () => false, out int _,
                MeshRobustRepair.WrapSimplifyMinQuality, true, MeshRobustRepair.WrapSimplifySlabs, 0, null, input);
            Assert.NotNull(simplified);
            Assert.True(ConcaveCoverage(simplified, w.UsedOffset, Similarity.Identity) > 0.8);
            Assert.True(MeshRobustRepair.NotCleanReason(simplified) == "");
        }

        // the repair's opt-in switch (off by default) runs the pass between the wrap and the simplification
        [Fact]
        public void RobustRepair_SharpFeatures_OffByDefault_RunsWhenOn()
        {
            Assert.False(new MeshRobustRepair(new DMesh3()).AlphaWrapSharpFeatures);
            Func<bool, MeshRobustRepair> run = (on) => {
                // (SolidifyResolution 16, not 32: the solidify only has to fail for the wrap to run, and the results are the same meshes bit
                // for bit, off and on; the solidify at 32 took 1.8-3.9 s of each run, #1928)
                var r = new MeshRobustRepair(MeshRobustRepairTests.ThinPlates(6)) {
                    RepairF = (m) => new DMesh3(m), ExactResolve = false, SolidifyResolution = 16, WrapRelativeAlpha = 40, WrapRelativeOffset = 400,
                    AlphaWrapSharpFeatures = on
                };
                // (a not-clean solidify, so the wrap is used: MeshRobustRepairTests.WithUnrepairedContour)
                Assert.True(MeshRobustRepairTests.WithUnrepairedContour(() => r.Apply()));
                Assert.True(r.UsedAlphaWrap && r.AlphaWrapSimplified);
                return r;
            };
            var off = run(false);
            Assert.False(off.AlphaWrapSharpFeaturesApplied);
            Assert.False(off.PhaseMilliseconds.ContainsKey("wrap.features"));
            var on = run(true);
            Assert.True(on.AlphaWrapSharpFeaturesApplied);
            Assert.True(on.PhaseMilliseconds.ContainsKey("wrap.features"));
            Assert.Equal("", on.ResultReason);
            AssertGuarantees(on.Mesh, MeshRobustRepairTests.ThinPlates(6), 0, "repair with sharp features");      // (the simplified wrap: no distance floor)
            Assert.NotEqual(AlphaWrapManifoldStepTests.Hash(off.Mesh), AlphaWrapManifoldStepTests.Hash(on.Mesh));
        }

        // invariance over Similarity.All(): clean and the crease recovered on every transformed input; the 2^k scales give the
        // result scaled bit for bit
        [Fact]
        public void FeaturePass_Invariance()
        {
            DMesh3 input = LShape();
            // (a coarser wrap: nine wraps within the test's time)
            MeshAlphaWrap w0 = Wrap(input, 30);
            var p0 = new AlphaWrapFeaturePass(new DMesh3(w0.Result, true), input, w0.UsedAlpha, w0.UsedOffset);
            Assert.True(p0.Compute());
            foreach (Similarity s in Similarity.All()) {
                DMesh3 m = new DMesh3(input);
                MeshTransforms.PerVertexTransform(m, s.Apply);
                MeshAlphaWrap w = Wrap(m, 30);
                var p = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), m, w.UsedAlpha, w.UsedOffset);
                Assert.True(p.Compute(), s.Name);
                AssertGuarantees(p.Mesh, m, w.UsedOffset, s.Name);
                Assert.True(ConcaveCoverage(p.Mesh, w.UsedOffset, s) > 0.8, s.Name);
                if (s.IsExact) {
                    Assert.Equal(p0.Mesh.TriangleCount, p.Mesh.TriangleCount);
                    Assert.True(p0.Mesh.VertexIndices().All(v => p.Mesh.GetVertex(v) == s.Apply(p0.Mesh.GetVertex(v))), s.Name);
                    Assert.True(p0.Mesh.TriangleIndices().All(t => p.Mesh.GetTriangle(t) == p0.Mesh.GetTriangle(t)), s.Name);
                    Assert.Equal(p0.Splits, p.Splits);
                }
            }
        }

        // deterministic (two runs, the same mesh bit for bit) and reusable (Compute again on the same instance resets the counters
        // and gives what a new instance on the same mesh gives)
        [Fact]
        public void FeaturePass_Deterministic_AndReusable()
        {
            DMesh3 input = LShape();
            MeshAlphaWrap w = Wrap(input);
            var a = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
            var b = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
            Assert.True(a.Compute()); Assert.True(b.Compute());
            Assert.Equal(AlphaWrapManifoldStepTests.Hash(a.Mesh), AlphaWrapManifoldStepTests.Hash(b.Mesh));
            int firstMoves = a.PlaneMoves;
            var again = new AlphaWrapFeaturePass(new DMesh3(a.Mesh, false), input, w.UsedAlpha, w.UsedOffset);
            Assert.True(again.Compute());
            Assert.True(a.Compute());
            Assert.True(a.PlaneMoves < firstMoves, $"plane moves {firstMoves}, then {a.PlaneMoves}");
            Assert.Equal(again.PlaneMoves, a.PlaneMoves);
            Assert.Equal(again.Splits, a.Splits);
            Assert.Equal(AlphaWrapManifoldStepTests.Hash(new DMesh3(again.Mesh, true)), AlphaWrapManifoldStepTests.Hash(new DMesh3(a.Mesh, true)));
            AssertGuarantees(a.Mesh, input, w.UsedOffset, "second run");
        }

        [Fact]
        public void FeaturePass_Cancel_LeavesACleanMesh()
        {
            DMesh3 input = LShape();
            MeshAlphaWrap w = Wrap(input);
            var p = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) { CancelF = () => true };
            Assert.False(p.Compute());
            AssertGuarantees(p.Mesh, input, w.UsedOffset, "cancelled");
        }

        // no sharp edge in the input (a sphere): nothing to do
        [Fact]
        public void FeaturePass_SmoothInput_NoChange()
        {
            DMesh3 input = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            MeshAlphaWrap w = Wrap(input);
            string h = AlphaWrapManifoldStepTests.Hash(w.Result);
            var p = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
            Assert.True(p.Compute());
            Assert.Equal(0, p.InputCreases);
            Assert.Equal(h, AlphaWrapManifoldStepTests.Hash(p.Mesh));
        }

        // a move whose end state is clean but whose sweep contains an input triangle (a small one strictly inside the tetrahedron
        // between a ring triangle and the new position) is refused: the end state alone would leave that part outside the wrap
        [Fact]
        public void TryMove_RefusesToSweepOverInput()
        {
            DMesh3 box = PolyCube(10, 6, 4, (x, y, z) => true);
            MeshAlphaWrap w = Wrap(box);
            DMesh3 raw = w.Result;
            double delta = w.UsedOffset;
            // a vertex on the top face, away from the edges
            int v = raw.VertexIndices().Where(i => { Vector3d p = raw.GetVertex(i); return p.z > 4 && p.x > 3 && p.x < 7 && p.y > 2 && p.y < 4; }).First();
            Vector3d pv = raw.GetVertex(v), x = pv + delta * Vector3d.AxisZ;
            int t0 = raw.VtxTrianglesItr(v).First();
            Index3i tv = raw.GetTriangle(t0);
            Vector3d c0 = (raw.GetVertex(tv.a) + raw.GetVertex(tv.b) + raw.GetVertex(tv.c)) / 3;
            Vector3d inside = 0.45 * c0 + 0.25 * pv + 0.3 * x;
            double e = 1e-3 * delta;
            DMesh3 input = new DMesh3(box);
            int a = input.AppendVertex(inside + new Vector3d(e, 0, 0)), b = input.AppendVertex(inside + new Vector3d(-e, e, 0)), c = input.AppendVertex(inside + new Vector3d(-e, -e, 0));
            input.AppendTriangle(a, b, c);
            foreach (bool sweep in new[] { true, false }) {
                var p = new AlphaWrapFeaturePass(new DMesh3(raw, true), input, w.UsedAlpha, w.UsedOffset) { CheckSweep = sweep, MinDistance = 0 };
                Assert.True(p.Prepare());
                Assert.Equal(!sweep, p.TryMove(v, x));
            }
            // (and without the extra triangle the move is fine)
            var q = new AlphaWrapFeaturePass(new DMesh3(raw, true), box, w.UsedAlpha, w.UsedOffset);
            Assert.True(q.Prepare());
            Assert.True(q.TryMove(v, x));
        }

        // the end state: a move whose new triangle cuts an input triangle (a small one through the moved ring triangle's centroid,
        // given to the pass only, several offsets from every vertex) is refused, and so is one that brings the vertex closer than
        // MinDistance; the sweep and shape checks are off, to test these two alone
        [Fact]
        public void TryMove_RefusesToCutTheInput_OrComeTooClose()
        {
            DMesh3 box = PolyCube(10, 6, 4, (x, y, z) => true);
            MeshAlphaWrap w = Wrap(box);
            DMesh3 raw = w.Result;
            double delta = w.UsedOffset;
            int v = raw.VertexIndices().Where(i => { Vector3d p = raw.GetVertex(i); return p.z > 4 && p.x > 3 && p.x < 7 && p.y > 2 && p.y < 4; }).First();
            Vector3d pv = raw.GetVertex(v), x = pv + delta * Vector3d.AxisZ;
            Index3i tv = raw.GetTriangle(raw.VtxTrianglesItr(v).First());
            Func<int, Vector3d> at = (k) => k == v ? x : raw.GetVertex(k);
            Vector3d c = (at(tv.a) + at(tv.b) + at(tv.c)) / 3;
            double e = 0.05 * delta;
            DMesh3 input = new DMesh3(box);
            int a = input.AppendVertex(c + new Vector3d(-e, 0, -e)), b = input.AppendVertex(c + new Vector3d(e, 0, -e)), d = input.AppendVertex(c + new Vector3d(0, 0, e));
            input.AppendTriangle(a, b, d);
            Func<DMesh3, AlphaWrapFeaturePass> make = (inp) => {
                var p = new AlphaWrapFeaturePass(new DMesh3(raw, true), inp, w.UsedAlpha, w.UsedOffset) {
                    CheckSweep = false, MinAngleFloorDegrees = 0, MaxAngleCeilingDegrees = 180, MaxNormalTurnDegrees = 180 };
                Assert.True(p.Prepare());
                return p;
            };
            Assert.False(make(input).TryMove(v, x));
            Assert.True(make(box).TryMove(v, x));
            Assert.False(make(box).TryMove(v, new Vector3d(pv.x, pv.y, 4 + 0.5 * delta)));
        }

        // a degenerate input triangle (a needle, collinear corners) just under the flat top of the wrap: a move that cuts it must be
        // refused (review of #736, finding 1; Reducer.TrianglesTouch used to skip degenerate obstacle triangles, #746)
        [Fact]
        public void TryMove_RefusesToCutADegenerateInputTriangle()
        {
            DMesh3 box = PolyCube(10, 6, 4, (x, y, z) => true);
            MeshAlphaWrap w = Wrap(box);
            DMesh3 raw = w.Result;
            double delta = w.UsedOffset, al = w.UsedAlpha;
            int v = raw.VertexIndices().Where(i => { Vector3d p = raw.GetVertex(i); return p.z > 4 && p.x > 3 && p.x < 7 && p.y > 2 && p.y < 4; }).First();
            Vector3d pv = raw.GetVertex(v), x = pv - 0.05 * delta * Vector3d.AxisZ;
            // the needle: long, horizontal, between the old and the new height of the vertex, through its x
            Vector3d n0 = new Vector3d(pv.x - 3 * al, pv.y, pv.z - 0.02 * delta), n1 = new Vector3d(pv.x + 3 * al, pv.y, pv.z - 0.02 * delta);
            Func<bool, DMesh3> input = (degenerate) => {
                DMesh3 m = new DMesh3(box);
                Vector3d c = degenerate ? 0.5 * n0 + 0.5 * n1 : 0.5 * n0 + 0.5 * n1 + new Vector3d(0, 1e-3 * delta, 0);
                m.AppendTriangle(m.AppendVertex(n0), m.AppendVertex(n1), m.AppendVertex(c));
                return m;
            };
            Func<DMesh3, bool, bool> tryMove = (inp, sweep) => {
                var p = new AlphaWrapFeaturePass(new DMesh3(raw, true), inp, al, delta) {
                    CheckSweep = sweep, MinAngleFloorDegrees = 0, MaxAngleCeilingDegrees = 180, MaxNormalTurnDegrees = 180, MinDistance = 0 };
                Assert.True(p.Prepare());
                return p.TryMove(v, x);
            };
            Assert.True(tryMove(box, true), "without the needle the move is accepted");
            // the moved fan crosses the needle: refused by the end state alone, degenerate or not
            Assert.False(tryMove(input(true), false), "degenerate needle");
            Assert.False(tryMove(input(false), false), "the same as a sliver");
            // (with the sweep test as well: the needle's midpoint lies on p-x, an edge of every swept tetrahedron, so no corner is
            // strictly inside one; only the face test and the end state refuse it, which the two asserts above already show)
            Assert.False(tryMove(input(true), true));
        }

        // the sweep's face test: an input triangle that lies in a side face (p, u, x) of the swept tetrahedra has no point
        // strictly inside one, and the end state does not see it (it touches no new triangle), but the move leaves it outside.
        // (Where the triangle is not in a face, the winding number of its points changes only across the old or the new fan,
        // which the end state and the input's distance to the old surface cover; inside the region, a corner or the centroid
        // is strictly inside a tetrahedron.) A bipyramid over a zigzag link, the face in the plane y = 0 exactly.
        [Fact]
        public void TryMove_SweepFaceTest_FindsAnInputTriangleInASideFace()
        {
            DMesh3 m = new DMesh3();
            int top = m.AppendVertex(new Vector3d(0, 0, 1));
            int[] l = { m.AppendVertex(new Vector3d(1, 0, 0.5)), m.AppendVertex(new Vector3d(0, 1, -0.5)),
                m.AppendVertex(new Vector3d(-1, 0, 0.5)), m.AppendVertex(new Vector3d(0, -1, -0.5)) };
            int bot = m.AppendVertex(new Vector3d(0, 0, -1.5));
            for (int k = 0; k < 4; ++k) { m.AppendTriangle(top, l[k], l[(k + 1) % 4]); m.AppendTriangle(bot, l[(k + 1) % 4], l[k]); }
            Assert.True(m.IsClosed());
            Vector3d x = new Vector3d(0.25, 0, 0.6);
            // in the face (top, l[0], x), off its edges (the old edge top-l[0] is z = 1 - x / 2, at x = 0.375 z = 0.8125: c2 below it,
            // so the old surface is not touched and only the side face finds the triangle): inside the bipyramid, outside after the move
            Vector3d c0 = new Vector3d(0.375, 0, 0.75), c1 = new Vector3d(0.4375, 0, 0.75), c2 = new Vector3d(0.375, 0, 0.78125);
            DMesh3 input = PolyCube(1, 1, 1, (i, j, k) => true);
            MeshTransforms.Scale(input, 0.125); MeshTransforms.Translate(input, new Vector3d(-0.0625, -0.0625, -0.75));
            int a = input.AppendVertex(c0), b = input.AppendVertex(c1), d = input.AppendVertex(c2);
            input.AppendTriangle(a, b, d);
            Vector3d cc = (c0 + c1 + c2) / 3;
            Assert.True(m.WindingNumber(cc) > 0.5, "inside before");
            DMesh3 moved = new DMesh3(m); moved.SetVertex(top, x);
            Assert.True(moved.WindingNumber(cc) < 0.5, "outside after");
            Func<bool, bool> tryMove = (sweep) => {
                var p = new AlphaWrapFeaturePass(new DMesh3(m), input, 0.5, 0.01) {
                    CheckSweep = sweep, MinAngleFloorDegrees = 0, MaxAngleCeilingDegrees = 180, MaxNormalTurnDegrees = 180, MinDistance = 0 };
                Assert.True(p.Prepare());
                return p.TryMove(top, x);
            };
            Assert.True(tryMove(false), "the end state alone accepts it");
            Assert.False(tryMove(true), "the sweep test refuses it");
        }

        // the normal-turn limit: a spike (the vertex lifted by one alpha) turns its triangles by about 45 degrees: refused at 30
        [Fact]
        public void TryMove_NormalTurnLimit()
        {
            DMesh3 box = PolyCube(10, 6, 4, (x, y, z) => true);
            MeshAlphaWrap w = Wrap(box);
            DMesh3 raw = w.Result;
            int v = raw.VertexIndices().Where(i => { Vector3d p = raw.GetVertex(i); return p.z > 4 && p.x > 3 && p.x < 7 && p.y > 2 && p.y < 4; }).First();
            Vector3d x = raw.GetVertex(v) + w.UsedAlpha * Vector3d.AxisZ;
            foreach (double turn in new[] { 30.0, 100.0 }) {
                var p = new AlphaWrapFeaturePass(new DMesh3(raw, true), box, w.UsedAlpha, w.UsedOffset) {
                    MinAngleFloorDegrees = 0, MaxAngleCeilingDegrees = 180, MaxNormalTurnDegrees = turn };
                Assert.True(p.Prepare());
                Assert.Equal(turn > 50, p.TryMove(v, x));
            }
        }

        // the input's orientation does not matter (a soup can come in any): the L-shape reversed, and with every other triangle
        // reversed, gives the same pass on the same wrap, bit for bit (both miter sides, faces by their consistent orientation)
        [Fact]
        public void FeaturePass_InputOrientation_DoesNotMatter()
        {
            DMesh3 input = LShape();
            MeshAlphaWrap w = Wrap(input);
            var p0 = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
            Assert.True(p0.Compute());
            string h0 = AlphaWrapManifoldStepTests.Hash(p0.Mesh);
            DMesh3 reversed = new DMesh3(input);
            reversed.ReverseOrientation();
            DMesh3 mixed = new DMesh3();
            foreach (int v in input.VertexIndices()) mixed.AppendVertex(input.GetVertex(v));
            foreach (int t in input.TriangleIndices()) {
                Index3i tv = input.GetTriangle(t);
                mixed.AppendTriangle(t % 2 == 1 ? new Index3i(tv.a, tv.c, tv.b) : tv);
            }
            foreach (DMesh3 m in new[] { reversed, mixed }) {
                var p = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), m, w.UsedAlpha, w.UsedOffset);
                Assert.True(p.Compute());
                Assert.Equal(h0, AlphaWrapManifoldStepTests.Hash(p.Mesh));
            }
        }

        // crease points only near the input's sharp edges: a thin cylinder next to a box (its neighbouring vertex planes differ by
        // more than 30 degrees, but it has no sharp edge) gets no crease, while the box's edges are recovered
        [Fact]
        public void FeaturePass_NoCreasesOnSmoothParts()
        {
            DMesh3 input = PolyCube(10, 6, 4, (x, y, z) => true);
            DMesh3 cyl = new CappedCylinderGenerator() { BaseRadius = 0.25f, TopRadius = 0.25f, Height = 4, Slices = 64 }.Generate().MakeDMesh();
            // (the caps' rims are sharp edges: the part away from them is checked)
            MeshTransforms.Translate(cyl, new Vector3d(14, 0, 3));
            AxisAlignedBox3d cb = cyl.CachedBounds;
            MeshEditor.Append(input, cyl);
            MeshAlphaWrap w = Wrap(input);
            var p = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
            Assert.True(p.Compute());
            Assert.True(p.CreaseSnaps > 0);
            Func<DMesh3, int> sharpNearCylinder = (m) => {
                int n = 0;
                foreach (int eid in m.EdgeIndices()) {
                    Index2i et = m.GetEdgeT(eid);
                    if (m.GetTriNormal(et.a).Dot(m.GetTriNormal(et.b)) > Math.Cos(45 * MathUtil.Deg2Rad)) continue;
                    Index2i ev = m.GetEdgeV(eid);
                    Vector3d mid = 0.5 * (m.GetVertex(ev.a) + m.GetVertex(ev.b));
                    // (the middle of the cylinder, along its axis y, away from the caps)
                    if (mid.x > 12 && mid.y > cb.Min.y + 1 && mid.y < cb.Max.y - 1) n++;
                }
                return n;
            };
            // (the wrap itself may have a few; the pass adds none there)
            Assert.Equal(sharpNearCylinder(w.Result), sharpNearCylinder(p.Mesh));
        }

        // ---- the validity statement of docs/design/ALPHA_WRAP_FEATURE_VALIDITY.md: one test per premise the pass must check ----

        // a closed bipyramid; with degenerate, the face (bot, l0, l3) is replaced by three triangles around a vertex m on the
        // edge bot-l0: (bot, l0, m) is then exactly collinear (m its midpoint), or a thin proper triangle (m moved off the edge).
        // (The degenerate variant is not a valid input of the pass, twice over: the collinear triangle, and m on the edge of
        // the neighbour (bot, l1, l0), a T-junction; it is the state the refusal is for)
        static DMesh3 Bipyramid(bool withM, bool degenerate, out int top)
        {
            DMesh3 m = new DMesh3();
            top = m.AppendVertex(new Vector3d(0, 0, 1));
            int[] l = { m.AppendVertex(new Vector3d(1, 0, 0.5)), m.AppendVertex(new Vector3d(0, 1, -0.5)),
                m.AppendVertex(new Vector3d(-1, 0, 0.5)), m.AppendVertex(new Vector3d(0, -1, -0.5)) };
            int bot = m.AppendVertex(new Vector3d(0, 0, -1.5));
            for (int k = 0; k < 4; ++k) {
                m.AppendTriangle(top, l[k], l[(k + 1) % 4]);
                if (k == 3 && withM) continue;
                m.AppendTriangle(bot, l[(k + 1) % 4], l[k]);
            }
            if (withM) {
                int mid = m.AppendVertex(degenerate ? new Vector3d(0.5, 0, -0.5) : new Vector3d(0.5, -0.03125, -0.5));
                m.AppendTriangle(bot, l[0], mid); m.AppendTriangle(mid, l[0], l[3]); m.AppendTriangle(bot, mid, l[3]);
            }
            Assert.True(m.IsClosed());
            return m;
        }

        // premise "the new triangles are tested against every unchanged triangle": the exact test beyond shared vertices is not
        // defined for a degenerate triangle, and the pass used to skip such a rest triangle, leaving the pair untested. An
        // operation next to one is now refused; the same move next to a thin proper triangle, and without the extra vertex, passes
        [Fact]
        public void TryMove_NextToADegenerateRestTriangle_IsRefused()
        {
            DMesh3 input = PolyCube(1, 1, 1, (i, j, k) => true);
            MeshTransforms.Scale(input, 0.125); MeshTransforms.Translate(input, new Vector3d(-0.0625, -0.0625, -0.25));
            // (scale: a power of two, under which exact collinearity and every exact test are unchanged)
            Func<bool, bool, double, bool> tryMoveAt = (withM, degenerate, scale) => {
                DMesh3 m = Bipyramid(withM, degenerate, out int top);
                DMesh3 inp = new DMesh3(input);
                MeshTransforms.Scale(m, scale); MeshTransforms.Scale(inp, scale);
                if (withM) {
                    Index3i dt = m.GetTriangle(m.TriangleCount - 3);
                    Triangle3d d = new Triangle3d(m.GetVertex(dt.a), m.GetVertex(dt.b), m.GetVertex(dt.c));
                    Assert.Equal(degenerate, ExactTriangleIntersection.IsDegenerate(ref d));
                }
                var p = new AlphaWrapFeaturePass(m, inp, 0.5 * scale, 0.01 * scale) {
                    MinAngleFloorDegrees = 0, MaxAngleCeilingDegrees = 180, MaxNormalTurnDegrees = 180, MinDistance = 0 };
                Assert.True(p.Prepare());
                bool moved = p.TryMove(top, new Vector3d(0, 0, 1.25 * scale));
                Assert.Equal((moved ? 1.25 : 1.0) * scale, p.Mesh.GetVertex(top).z);
                return moved;
            };
            foreach (double scale in new[] { 1.0, 1024.0, 1.0 / 1024 }) {
                Assert.True(tryMoveAt(false, false, scale), $"the plain bipyramid, scale {scale}");
                Assert.True(tryMoveAt(true, false, scale), $"a thin proper triangle in the neighbourhood, scale {scale}");
                Assert.False(tryMoveAt(true, true, scale), $"an exactly degenerate triangle in the neighbourhood, scale {scale}");
            }
        }

        // premise "no operation creates a degenerate triangle", decided exactly: collinear corners are refused whatever the
        // floating-point normal says (also far from the origin and with unequal spacing), a triangle too thin for a
        // floating-point normal is refused as well, a proper one is accepted with its unit normal
        [Fact]
        public void NotDegenerate_RefusesCollinearCorners_Exactly()
        {
            Vector3d n;
            Assert.False(AlphaWrapFeaturePass.NotDegenerate(new Triangle3d(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1), new Vector3d(3, 3, 3)), out n));
            Vector3d far = new Vector3d(1e6, -2e6, 3e6), d = new Vector3d(0.125, 0.375, -0.0625);
            var collinear = new Triangle3d(far, far + 3 * d, far + 7 * d);
            Assert.True(ExactTriangleIntersection.IsDegenerate(ref collinear));
            Assert.False(AlphaWrapFeaturePass.NotDegenerate(collinear, out n));
            // off the line by one unit in the last place (no Math.BitIncrement on net48): exactly a triangle, too thin for a normal
            var thin = new Triangle3d(Vector3d.Zero, 3 * d, new Vector3d(7 * d.x, 7 * d.y, BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(7 * d.z) - 1)));
            Assert.False(ExactTriangleIntersection.IsDegenerate(ref thin));
            Assert.False(AlphaWrapFeaturePass.NotDegenerate(thin, out n));
            Assert.True(AlphaWrapFeaturePass.NotDegenerate(new Triangle3d(far, far + new Vector3d(1, 0, 0), far + new Vector3d(0, 1, 0)), out n));
            Assert.Equal(new Vector3d(0, 0, 1), n);
        }

        // premise "no input triangle meets the swept tetrahedra": Reducer.TetrahedraMeet (exact faces, then corners strictly
        // inside) against an oracle that shares no code with it, the separating-axis test of a tetrahedron and a triangle on
        // small integer coordinates (every product exact in double): they meet iff no axis separates them strictly. Touching
        // counts as meeting. Many cases touch a face, an edge or a vertex, or lie wholly inside
        [Fact]
        public void TetrahedraMeet_AgreesWithTheSeparatingAxisOracle()
        {
            var rng = new Random(20261122);
            Func<int, Vector3d> pt = (r) => new Vector3d(rng.Next(-r, r + 1), rng.Next(-r, r + 1), rng.Next(-r, r + 1));
            Func<Vector3d, Vector3d> whole = (p) => new Vector3d(Math.Round(p.x), Math.Round(p.y), Math.Round(p.z));
            int meet = 0, apart = 0, inside = 0;
            for (int it = 0; it < 4000; ++it) {
                Vector3d a = 8 * pt(4), b = 8 * pt(4), c = 8 * pt(4), d = 8 * pt(4);
                if (ExactPredicates.Orient3d(a, b, c, d) == 0) continue;
                // every third triangle small and near the tetrahedron's centroid, so that some lie wholly inside it
                bool small = it % 3 == 0;
                Vector3d o = small ? whole((a + b + c + d) / 4) : Vector3d.Zero;
                int r = small ? 2 : 40;
                var tri = new Triangle3d(o + pt(r), o + pt(r), o + pt(r));
                if (ExactTriangleIntersection.IsDegenerate(ref tri)) continue;
                bool expected = !Separated(new[] { a, b, c, d }, new[] { tri.V0, tri.V1, tri.V2 });
                DMesh3 m = new DMesh3();
                m.AppendTriangle(m.AppendVertex(tri.V0), m.AppendVertex(tri.V1), m.AppendVertex(tri.V2));
                bool got = Reducer.TetrahedraMeet(new DMeshAABBTree3(m, true), new[] { a, b, c, d });
                Assert.True(expected == got, $"case {it}: tetrahedron {a} {b} {c} {d}, triangle {tri.V0} {tri.V1} {tri.V2}: oracle {expected}, TetrahedraMeet {got}");
                if (expected) meet++; else apart++;
                // wholly inside: no face of the tetrahedron is touched, only the corner test can find it
                var faces = new List<Triangle3d> { new Triangle3d(a, b, c), new Triangle3d(a, b, d), new Triangle3d(b, c, d), new Triangle3d(c, a, d) };
                if (expected && !Reducer.TrianglesTouch(new DMeshAABBTree3(m, true), faces)) inside++;
            }
            Assert.True(meet > 500 && apart > 500 && inside > 100, $"the cases cover both answers and the inside case: {meet} / {apart} / {inside}");
            // the union of two tetrahedra: met iff one of them is met
            int both = 0;
            for (int it = 0; it < 1000; ++it) {
                var corners = new Vector3d[8];
                for (int k = 0; k < 8; ++k) corners[k] = 8 * pt(4);
                var tri = new Triangle3d(pt(40), pt(40), pt(40));
                if (ExactPredicates.Orient3d(corners[0], corners[1], corners[2], corners[3]) == 0 || ExactPredicates.Orient3d(corners[4], corners[5], corners[6], corners[7]) == 0
                    || ExactTriangleIntersection.IsDegenerate(ref tri)) continue;
                bool e0 = !Separated(corners.Take(4).ToArray(), new[] { tri.V0, tri.V1, tri.V2 }), e1 = !Separated(corners.Skip(4).ToArray(), new[] { tri.V0, tri.V1, tri.V2 });
                DMesh3 m = new DMesh3();
                m.AppendTriangle(m.AppendVertex(tri.V0), m.AppendVertex(tri.V1), m.AppendVertex(tri.V2));
                Assert.True((e0 || e1) == Reducer.TetrahedraMeet(new DMeshAABBTree3(m, true), corners), $"pair {it}");
                if (e0 != e1) both++;
            }
            Assert.True(both > 100, $"pairs where exactly one tetrahedron is met: {both}");
            // a flat tetrahedron (the unit square's corners) has no interior and is covered by its faces: a triangle in its
            // plane inside the square meets it, the same triangle one unit above does not
            foreach (double z in new[] { 0.0, 1.0 }) {
                DMesh3 m = new DMesh3();
                m.AppendTriangle(m.AppendVertex(new Vector3d(0.25, 0.25, z)), m.AppendVertex(new Vector3d(0.5, 0.25, z)), m.AppendVertex(new Vector3d(0.25, 0.5, z)));
                Assert.Equal(z == 0, Reducer.TetrahedraMeet(new DMeshAABBTree3(m, true),
                    new[] { new Vector3d(0, 0, 0), new Vector3d(1, 0, 0), new Vector3d(1, 1, 0), new Vector3d(0, 1, 0) }));
            }
        }

        // two convex point sets with integer coordinates: is there an axis (face normals, edge cross products) on which their
        // projections are strictly apart?
        static bool Separated(Vector3d[] tet, Vector3d[] tri)
        {
            var axes = new List<Vector3d>();
            int[][] f = { new[] { 0, 1, 2 }, new[] { 0, 1, 3 }, new[] { 1, 2, 3 }, new[] { 2, 0, 3 } };
            foreach (int[] q in f) axes.Add((tet[q[1]] - tet[q[0]]).Cross(tet[q[2]] - tet[q[0]]));
            axes.Add((tri[1] - tri[0]).Cross(tri[2] - tri[0]));
            for (int i = 0; i < 4; ++i) for (int j = i + 1; j < 4; ++j)
                for (int k = 0; k < 3; ++k) axes.Add((tet[j] - tet[i]).Cross(tri[(k + 1) % 3] - tri[k]));
            foreach (Vector3d ax in axes) {
                if (ax == Vector3d.Zero) continue;
                double minA = tet.Min(p => p.Dot(ax)), maxA = tet.Max(p => p.Dot(ax)), minB = tri.Min(p => p.Dot(ax)), maxB = tri.Max(p => p.Dot(ax));
                if (maxA < minB || maxB < minA) return true;
            }
            return false;
        }

        // the pipeline statement: the pass, then the simplification with the input kept clear (the Reducer's checked collapses),
        // keeps the wrap's guarantees on the final mesh (closed, manifold, no self-intersections, no contact with the input,
        // the input enclosed), checked by exact tests that are not the pipeline's own. The simplification changes the mesh after
        // the pass, so the statement rests on its checks too; those have their own tests with teeth (AlphaWrapNoContactTests:
        // without the input the simplification crosses it; ReducerSweptClearTests: a collapse that jumps over a small part).
        // Here, after the pass, a simplification without the input does not cross these plates (the pass has put the wrap's
        // vertices on the convex creases' miter lines), so this test states the conclusion and does not repeat those
        // Slow: one wrap at relative alpha 100, the pass and the simplification within half an offset, 2.6 s alone (#1928)
        [Trait("Category", "Slow")]
        [Fact]
        public void Pipeline_PassThenSimplification_KeepsTheGuarantees()
        {
            DMesh3 input = MeshRobustRepairTests.ThinPlates(6);
            MeshAlphaWrap w = Wrap(input, 100);
            var pass = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
            Assert.True(pass.Compute());
            Assert.True(pass.CreaseSnaps + pass.Splits + pass.Flips > 0, "the pass changed the wrap");
            int before = pass.Mesh.TriangleCount;
            DMesh3 simplified = MeshRobustRepair.SimplifyWithin(new DMesh3(pass.Mesh, true), 0.5 * w.UsedOffset, 0.5 * w.UsedOffset, true, () => false,
                out int _, MeshRobustRepair.WrapSimplifyMinQuality, true, MeshRobustRepair.WrapSimplifySlabs, 0, null, input);
            Assert.NotNull(simplified);
            Assert.True(simplified.TriangleCount < before, "the simplification collapsed edges");
            AssertGuarantees(simplified, input, 0, "the pass, then the simplification");       // (the simplified wrap: no distance floor)
            Assert.Equal(0, AlphaWrapNoContactTests.Crossings(simplified, input));
        }

        [Fact]
        public void NotDegenerate_AngleAndHeight_ExtremeScales_AvoidOverflowAndUnderflow()
        {
            MethodInfo angleMi = typeof(AlphaWrapFeaturePass).GetMethod("angle", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo heightMi = typeof(AlphaWrapFeaturePass).GetMethod("height", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo minAngleMi = typeof(AlphaWrapFeaturePass).GetMethod("min_angle", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo maxAngleMi = typeof(AlphaWrapFeaturePass).GetMethod("max_angle", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(angleMi);
            Assert.NotNull(heightMi);
            Assert.NotNull(minAngleMi);
            Assert.NotNull(maxAngleMi);

            double[] scales = { 1.0, ExactPoint3.ScaleB(1.0, 600), ExactPoint3.ScaleB(1.0, -600) };
            Vector3d refNormal;
            Assert.True(AlphaWrapFeaturePass.NotDegenerate(new Triangle3d(Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(0, 1, 0)), out refNormal));
            double refAngle = (double)angleMi.Invoke(null, new object[] { new Vector3d(1, 0, 0), new Vector3d(1, 1, 0) });

            foreach (double s in scales) {
                var tri = new Triangle3d(Vector3d.Zero, new Vector3d(s, 0, 0), new Vector3d(0, s, 0));
                Vector3d n;
                Assert.True(AlphaWrapFeaturePass.NotDegenerate(tri, out n), $"scale {s}: NotDegenerate failed");
                Assert.Equal(refNormal, n);

                double ang = (double)angleMi.Invoke(null, new object[] { new Vector3d(s, 0, 0), new Vector3d(s, s, 0) });
                Assert.Equal(refAngle, ang);

                var m = new DMesh3();
                m.AppendTriangle(m.AppendVertex(tri.V0), m.AppendVertex(tri.V1), m.AppendVertex(tri.V2));
                double h = (double)heightMi.Invoke(null, new object[] { m, 0 });
                Assert.True(Math.Abs(h - s / Math.Sqrt(2.0)) <= 1e-12 * s, $"scale {s}: height {h}");
            }

            // mixed extreme scales (2^600 vs 2^-600)
            double mixed = (double)angleMi.Invoke(null, new object[] {
                new Vector3d(ExactPoint3.ScaleB(1.0, 600), 0, 0),
                new Vector3d(0, ExactPoint3.ScaleB(1.0, -600), 0)
            });
            Assert.True(Math.Abs(mixed - 90.0) <= 1e-12, $"mixed-scale angle {mixed}");

            // opposite-sign coordinates near double.MaxValue whose raw edge differences overflow
            var hugeTri = new Triangle3d(new Vector3d(-1e308, -1e308, 0), new Vector3d(1e308, -1e308, 0), new Vector3d(0, 1e308, 0));
            double minA = (double)minAngleMi.Invoke(null, new object[] { hugeTri });
            double maxA = (double)maxAngleMi.Invoke(null, new object[] { hugeTri });
            Assert.InRange(minA, 53.0, 53.3);
            Assert.InRange(maxA, 63.3, 63.6);
        }

        [Fact]
        public void BuildMiters_ExtremeOffset_CapsDimensionlessShift()
        {
            FieldInfo cosCreaseFi = typeof(AlphaWrapFeaturePass).GetField("cosCrease", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo mitersFi = typeof(AlphaWrapFeaturePass).GetField("miters", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo buildMitersMi = typeof(AlphaWrapFeaturePass).GetMethod("build_miters", BindingFlags.Instance | BindingFlags.NonPublic);
            Type sgType = typeof(AlphaWrapFeaturePass).GetNestedType("SegmentGrid", BindingFlags.NonPublic);
            MethodInfo anyWithinMi = sgType.GetMethod("AnyWithin", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            FieldInfo segsFi = sgType.GetField("segs", BindingFlags.Instance | BindingFlags.NonPublic);

            // Nearly folded wedge (1 + n1.n2 ~ 2e-8 << 2 / MaxMiterShift^2): uncapped shift is ~10000 * offset,
            // so the dimensionless cap must clamp the shift length to exactly MaxMiterShift * offset.
            const double eps = 1e-4;
            Func<double, Vector3d> runScale = (s) => {
                var input = new DMesh3();
                int v0 = input.AppendVertex(new Vector3d(0, 0, 0));
                int v1 = input.AppendVertex(new Vector3d(0, 0, s));
                int v2 = input.AppendVertex(new Vector3d(s, -eps * s, 0));
                int v3 = input.AppendVertex(new Vector3d(s, eps * s, 0));
                input.AppendTriangle(v0, v1, v2);
                input.AppendTriangle(v1, v0, v3);

                double offset = ExactPoint3.ScaleB(s, -10);
                double alpha = ExactPoint3.ScaleB(s, -6);
                var pass = new AlphaWrapFeaturePass(new DMesh3(input), input, alpha, offset);
                cosCreaseFi.SetValue(pass, Math.Cos(30.0 * MathUtil.Deg2Rad));
                buildMitersMi.Invoke(pass, null);

                object miters = mitersFi.GetValue(pass);
                Assert.True(miters != null, $"scale {s}: miters must be built");
                var segs = (List<Segment3d>)segsFi.GetValue(miters);
                Assert.Equal(2, segs.Count);

                // The capped miter lies at (+4 * offset, 0, z) and (-4 * offset, 0, z); origin is 4 * offset away.
                bool hitsExpected = (bool)anyWithinMi.Invoke(miters, new object[] { new Vector3d(4.0 * offset, 0, 0.5 * s), 0.1 * offset });
                bool missesOrigin = !(bool)anyWithinMi.Invoke(miters, new object[] { new Vector3d(0, 0, 0.5 * s), 0.5 * offset });
                Assert.True(hitsExpected, $"scale {s}: expected miter at +4*offset, got seg0.P0={segs[0].P0}");
                Assert.True(missesOrigin, $"scale {s}: miter collapsed onto input edge");
                return segs[0].P0;
            };

            Vector3d refP0 = runScale(1.0);
            Vector3d bigP0 = runScale(ExactPoint3.ScaleB(1.0, 600));
            Vector3d smallP0 = runScale(ExactPoint3.ScaleB(1.0, -600));
            Assert.Equal(ExactPoint3.ScaleB(refP0.x, 600), bigP0.x);
            Assert.Equal(ExactPoint3.ScaleB(refP0.x, -600), smallP0.x);

            // Box whose diagonal exceeds double.MaxValue (~1.9e308) and miter edge length > double.MaxValue (but Extent < double.MaxValue)
            var huge = new DMesh3();
            int hv0 = huge.AppendVertex(new Vector3d(0, 0, 0));
            int hv1 = huge.AppendVertex(new Vector3d(1.3e308, 1.3e308, 0));
            int hv2 = huge.AppendVertex(new Vector3d(0, 0, 1e308));
            int hv3 = huge.AppendVertex(new Vector3d(1.3e308, 0, 0));
            huge.AppendTriangle(hv0, hv1, hv2);
            huge.AppendTriangle(hv1, hv0, hv3);
            var hugePass = new AlphaWrapFeaturePass(new DMesh3(huge), huge, 1e306, 1e305);
            cosCreaseFi.SetValue(hugePass, Math.Cos(30.0 * MathUtil.Deg2Rad));
            buildMitersMi.Invoke(hugePass, null);
            object hugeMiters = mitersFi.GetValue(hugePass);
            Assert.True(hugeMiters != null, "diagonal > double.MaxValue must still build miters");
            var hugeSegs = (List<Segment3d>)segsFi.GetValue(hugeMiters);
            Assert.Equal(2, hugeSegs.Count);
            Assert.True(hugeSegs[0].Extent > 9e307 && !double.IsInfinity(hugeSegs[0].Extent), $"unexpected miter extent {hugeSegs[0].Extent}");
        }

        [Fact]
        public void SegmentGrid_SubnormalAndOverflowingRadius_AndWideSegment_Safe()
        {
            Type sgType = typeof(AlphaWrapFeaturePass).GetNestedType("SegmentGrid", BindingFlags.NonPublic);
            ConstructorInfo ctor = sgType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
                new[] { typeof(List<Segment3d>), typeof(double), typeof(Vector3d) }, null);
            MethodInfo anyWithinMi = sgType.GetMethod("AnyWithin", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(ctor);
            Assert.NotNull(anyWithinMi);

            // 1. Subnormal r^2 == 0 and overflowing r^2 == +Inf (checked first so base fails immediately without hanging)
            foreach (int exp in new[] { -540, 600 }) {
                double r = ExactPoint3.ScaleB(1.0, exp);
                var seg = new Segment3d(new Vector3d(0.5 * r, 0, 0), Vector3d.AxisX, 0.5 * r);
                object grid = ctor.Invoke(new object[] { new List<Segment3d> { seg }, r, Vector3d.Zero });
                bool near = (bool)anyWithinMi.Invoke(grid, new object[] { new Vector3d(0.5 * r, 0.5 * r, 0), r });
                bool far = (bool)anyWithinMi.Invoke(grid, new object[] { new Vector3d(0.5 * r, 2.0 * r, 0), r });
                Assert.True(near, $"exp {exp}: near point must be within r");
                Assert.False(far, $"exp {exp}: far point at 2*r must not falsely match r");
            }

            // 2. Wide segment exceeding Int32.MaxValue steps and huge query radius (routed via wideSegs / linear scan)
            var wide = new Segment3d(new Vector3d(5e11, 0, 0), Vector3d.AxisX, 5e11);
            object wideGrid = ctor.Invoke(new object[] { new List<Segment3d> { wide }, 1.0, Vector3d.Zero });
            Assert.True((bool)anyWithinMi.Invoke(wideGrid, new object[] { new Vector3d(5e11, 0.5, 0), 1.0 }));
            Assert.False((bool)anyWithinMi.Invoke(wideGrid, new object[] { new Vector3d(5e11, 2.0, 0), 1.0 }));

            var unit = new Segment3d(new Vector3d(0.5, 0, 0), Vector3d.AxisX, 0.5);
            object unitGrid = ctor.Invoke(new object[] { new List<Segment3d> { unit }, 1.0, Vector3d.Zero });
            Assert.True((bool)anyWithinMi.Invoke(unitGrid, new object[] { new Vector3d(0, 1e11, 0), 1e12 }));
            Assert.False((bool)anyWithinMi.Invoke(unitGrid, new object[] { new Vector3d(0, 2e12, 0), 1e12 }));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void FeaturePass_Rounds_BitIdenticalAcrossMaxThreads(bool varifold)
        {
            DMesh3 input = LShape();
            MeshAlphaWrap w = Wrap(input);

            AlphaWrapFeaturePass run(int maxThreads)
            {
                var p = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) {
                    VarifoldCreases = varifold,
                    MaxThreads = maxThreads
                };
                Assert.True(p.Compute());
                return p;
            }

            var t1 = run(1);
            Assert.True(t1.PlaneSubRounds > 0 && t1.CreaseSubRounds > 0, $"sub-rounds plane={t1.PlaneSubRounds}, crease={t1.CreaseSubRounds}");
            Assert.True(ConcaveCoverage(t1.Mesh, w.UsedOffset, Similarity.Identity) > 0.8);
            AssertGuarantees(t1.Mesh, input, w.UsedOffset, $"varifold={varifold} threads=1");
            string refHash = AlphaWrapManifoldStepTests.Hash(t1.Mesh);

            foreach (int mt in new[] { 1, 2, 2, 4, 4, 8, 0 }) {
                var tk = run(mt);
                Assert.Equal(refHash, AlphaWrapManifoldStepTests.Hash(tk.Mesh));
                Assert.Equal(t1.PlaneMoves, tk.PlaneMoves);
                Assert.Equal(t1.CreaseSnaps, tk.CreaseSnaps);
                Assert.Equal(t1.Splits, tk.Splits);
                Assert.Equal(t1.Flips, tk.Flips);
                Assert.Equal(t1.Rejected, tk.Rejected);
                Assert.Equal(t1.CrossingEdges, tk.CrossingEdges);
                Assert.Equal(t1.InputCreases, tk.InputCreases);
                Assert.Equal(t1.VarifoldQueries, tk.VarifoldQueries);
                Assert.Equal(t1.PlaneSubRounds, tk.PlaneSubRounds);
                Assert.Equal(t1.CreaseSubRounds, tk.CreaseSubRounds);
                Assert.Equal(t1.CornerSnaps, tk.CornerSnaps);
                Assert.Equal(t1.CornerRejected, tk.CornerRejected);
                Assert.Equal(t1.RetryPlaneMoves, tk.RetryPlaneMoves);
                Assert.Equal(t1.RetryCreaseSnaps, tk.RetryCreaseSnaps);
                Assert.Equal(t1.RetrySplits, tk.RetrySplits);
                Assert.Equal(t1.RetryCorners, tk.RetryCorners);
                Assert.Equal(t1.RetryFlips, tk.RetryFlips);
            }
        }

        // Proves independent-set serialization soundness and plane-pass completeness without relying on a pinned hash:
        // Replaying the exact recorded vertex order one vertex at a time (evaluating and committing each vertex before the next)
        // must produce the bit-identical mesh and counters, and planeOrder must cover every eligible RoundWindow=0 plane vertex
        // exactly once. A broken conflict check, dropped conflicted vertices, missing 1-ring in MoveBox, or skipped dirty
        // deferral in crease_snap_pass_rounds (exercised at RoundWindow = 2 where a neighbor snaps earlier in the same sweep)
        // fails immediately.
        [Theory]
        [InlineData(256, false)]
        [InlineData(256, true)]
        [InlineData(2, false)]
        public void FeaturePass_Rounds_MatchSequentialReplay(int window, bool varifold)
        {
            DMesh3 input = LShape();
            MeshAlphaWrap w = Wrap(input);
            var serialPlaneOrder = new List<int>();
            var serial = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) {
                RoundWindow = 0,
                VarifoldCreases = varifold,
                RecordPlaneOrder = serialPlaneOrder
            };
            Assert.True(serial.Compute());

            var planeOrder = new List<int>();
            var creaseOrder = new List<int>();
            var batched = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) {
                RoundWindow = window,
                VarifoldCreases = varifold,
                MaxThreads = 2,
                RecordPlaneOrder = planeOrder,
                RecordCreaseOrder = creaseOrder
            };
            Assert.True(batched.Compute());
            Assert.NotEmpty(planeOrder);
            Assert.NotEmpty(creaseOrder);

            // Completeness: plane_pass_rounds must visit every eligible RoundWindow=0 plane vertex once and only once
            var planeSet = new HashSet<int>(planeOrder);
            Assert.Equal(planeOrder.Count, planeSet.Count);
            Assert.True(planeSet.SetEquals(serialPlaneOrder), $"planeOrder count={planeOrder.Count} vs serial={serialPlaneOrder.Count}");
            Assert.Equal(serial.PlaneMoves + serial.PlaneRejected, batched.PlaneMoves + batched.PlaneRejected);
            AssertGuarantees(batched.Mesh, input, w.UsedOffset, $"replay window={window} varifold={varifold}");

            var replayed = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) {
                VarifoldCreases = varifold
            };
            Assert.True(replayed.ComputeReplayOrder(planeOrder, creaseOrder));

            Assert.Equal(AlphaWrapManifoldStepTests.Hash(replayed.Mesh), AlphaWrapManifoldStepTests.Hash(batched.Mesh));
            Assert.Equal(replayed.PlaneMoves, batched.PlaneMoves);
            Assert.Equal(replayed.PlaneRejected, batched.PlaneRejected);
            Assert.Equal(replayed.CreaseSnaps, batched.CreaseSnaps);
            Assert.Equal(replayed.Splits, batched.Splits);
            Assert.Equal(replayed.Flips, batched.Flips);
            Assert.Equal(replayed.Rejected, batched.Rejected);
            Assert.Equal(replayed.CornerSnaps, batched.CornerSnaps);
            Assert.Equal(replayed.CornerRejected, batched.CornerRejected);
            Assert.Equal(replayed.RetryPlaneMoves, batched.RetryPlaneMoves);
            Assert.Equal(replayed.RetryCreaseSnaps, batched.RetryCreaseSnaps);
            Assert.Equal(replayed.RetrySplits, batched.RetrySplits);
            Assert.Equal(replayed.RetryCorners, batched.RetryCorners);
            Assert.Equal(replayed.RetryFlips, batched.RetryFlips);
        }

        // Opposing sheets whose 1-rings sit in separated BoxConflictSet cells (empty cell between them), while plane_pass
        // moves the bottom sheet up to z = 1.0 and the top sheet down to z = 0.95 (crossing at the gap midpoint).
        // With target in MoveBox, the conflict boxes overlap in the middle cell so the moves serialize cleanly (no
        // self-intersections, bit-identical to sequential replay). Without target in MoveBox, both are admitted in the same
        // batch, cross each other, introduce exact self-intersections, and diverge from sequential replay.
        [Fact]
        public void FeaturePass_Rounds_OpposingSheets_RequiresTargetInMoveBox()
        {
            static DMesh3 makeBox(Vector3d min, Vector3d max, int edgeVerts)
            {
                var g = new GridBox3Generator() {
                    Box = new Box3d(0.5 * (min + max), 0.5 * (max - min)),
                    EdgeVertices = edgeVerts
                };
                g.Generate();
                return g.MakeDMesh();
            }

            // Input: two boxes with opposing faces at z = 0 (+Z -> offset plane z = 1.0) and z = 1.95 (-Z -> offset plane z = 0.95)
            DMesh3 input = makeBox(new Vector3d(-6, -6, -2), new Vector3d(6, 6, 0), 2);
            MeshEditor.Append(input, makeBox(new Vector3d(-6, -6, 1.95), new Vector3d(6, 6, 3.95), 2));

            // Starting wrap: two closed boxes whose facing sheets sit at z = 0.1 and z = 1.85 (> 1.5 grid cells apart)
            DMesh3 start = makeBox(new Vector3d(-8, -8, -3.9), new Vector3d(8, 8, 0.1), 17);
            MeshEditor.Append(start, makeBox(new Vector3d(-8, -8, 1.85), new Vector3d(8, 8, 5.85), 17));

            const double alpha = 2.0, offset = 1.0;
            var serialPlaneOrder = new List<int>();
            var serial = new AlphaWrapFeaturePass(new DMesh3(start, true), input, alpha, offset) {
                RoundWindow = 0,
                RecordPlaneOrder = serialPlaneOrder
            };
            Assert.True(serial.Compute());

            var planeOrder = new List<int>();
            var creaseOrder = new List<int>();
            var batched = new AlphaWrapFeaturePass(new DMesh3(start, true), input, alpha, offset) {
                RoundWindow = AlphaWrapVertexRounds.DefaultRoundWindow,
                MaxThreads = 2,
                RecordPlaneOrder = planeOrder,
                RecordCreaseOrder = creaseOrder
            };
            Assert.True(batched.Compute());
            Assert.NotEmpty(planeOrder);
            Assert.True(batched.PlaneMoves > 0);
            Assert.True(new HashSet<int>(planeOrder).SetEquals(serialPlaneOrder));
            Assert.Equal(serial.PlaneMoves + serial.PlaneRejected, batched.PlaneMoves + batched.PlaneRejected);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(batched.Mesh));

            var replayed = new AlphaWrapFeaturePass(new DMesh3(start, true), input, alpha, offset);
            Assert.True(replayed.ComputeReplayOrder(planeOrder, creaseOrder));
            Assert.Equal(AlphaWrapManifoldStepTests.Hash(replayed.Mesh), AlphaWrapManifoldStepTests.Hash(batched.Mesh));
            Assert.Equal(replayed.PlaneMoves, batched.PlaneMoves);
            Assert.Equal(replayed.PlaneRejected, batched.PlaneRejected);
            Assert.Equal(replayed.CreaseSnaps, batched.CreaseSnaps);
            Assert.Equal(replayed.Rejected, batched.Rejected);
        }

        [Fact]
        public void FeaturePass_WindowOne_MatchesSerialPlaneAndCleanCreasePass()
        {
            DMesh3 input = LShape();
            MeshAlphaWrap w = Wrap(input);
            // Isolate plane_pass (MaxMiterDistance < 0 skips crease snaps and splits): RoundWindow = 1 matches RoundWindow = 0 bit-for-bit
            var p0 = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) {
                RoundWindow = 0, MaxMiterDistance = -1
            };
            Assert.True(p0.Compute());
            var p1 = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) {
                RoundWindow = 1, MaxThreads = 1, MaxMiterDistance = -1
            };
            Assert.True(p1.Compute());
            Assert.Equal(p0.PlaneMoves, p1.PlaneMoves);
            Assert.Equal(p0.Rejected, p1.Rejected);
            Assert.Equal(AlphaWrapManifoldStepTests.Hash(p0.Mesh), AlphaWrapManifoldStepTests.Hash(p1.Mesh));

            // Full pass with RoundWindow = 1 keeps guarantees and crease coverage (dirty-neighbor deferral changes crease visit order vs RoundWindow = 0)
            var w0 = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) { RoundWindow = 0 };
            Assert.True(w0.Compute());
            var w1 = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) { RoundWindow = 1, MaxThreads = 1 };
            Assert.True(w1.Compute());
            Assert.Equal(w0.PlaneMoves, w1.PlaneMoves);
            Assert.True(w1.CreaseSnaps > 0);
            Assert.True(ConcaveCoverage(w1.Mesh, w.UsedOffset, Similarity.Identity) > 0.8);
            AssertGuarantees(w1.Mesh, input, w.UsedOffset, "window=1");
        }

        [Fact]
        public void FeaturePass_CancelMidRounds_KeepsGuarantees()
        {
            DMesh3 input = LShape();
            MeshAlphaWrap w = Wrap(input);
            int calls = 0;
            var pass = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) {
                MaxThreads = 2,
                RoundWindow = 32,
                CancelF = () => ++calls >= 5
            };
            Assert.False(pass.Compute());
            Assert.True(pass.PlaneSubRounds > 0);
            AssertGuarantees(pass.Mesh, input, w.UsedOffset, "cancelled mid-rounds");
        }

        // ---- corners (3+ planes) and bounded retry tests ----

        static DMesh3 Prism(List<Vector2d> poly, double h)
        {
            var mesh = new DMesh3();
            int n = poly.Count;
            for (int i = 0; i < n; ++i) mesh.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 0));
            for (int i = 0; i < n; ++i) mesh.AppendVertex(new Vector3d(poly[i].x, poly[i].y, h));
            // convex / star-shaped fan from centroid or simple ear-clipping
            var idx = new List<int>(n);
            for (int i = 0; i < n; ++i) idx.Add(i);
            Func<Vector2d, Vector2d, Vector2d, double> cross = (a, b, c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            while (idx.Count > 3) {
                bool clipped = false;
                for (int k = 0; k < idx.Count && !clipped; ++k) {
                    int a = idx[(k + idx.Count - 1) % idx.Count], b = idx[k], c = idx[(k + 1) % idx.Count];
                    if (cross(poly[a], poly[b], poly[c]) <= 1e-12) continue;
                    bool ear = true;
                    foreach (int o in idx) {
                        if (o == a || o == b || o == c) continue;
                        if (cross(poly[a], poly[b], poly[o]) >= 0 && cross(poly[b], poly[c], poly[o]) >= 0 && cross(poly[c], poly[a], poly[o]) >= 0) { ear = false; break; }
                    }
                    if (!ear) continue;
                    mesh.AppendTriangle(a, c, b);
                    mesh.AppendTriangle(n + a, n + b, n + c);
                    idx.RemoveAt(k);
                    clipped = true;
                }
                Assert.True(clipped, "ear clipping failed");
            }
            mesh.AppendTriangle(idx[0], idx[2], idx[1]);
            mesh.AppendTriangle(n + idx[0], n + idx[1], n + idx[2]);
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                mesh.AppendTriangle(i, j, n + j);
                mesh.AppendTriangle(i, n + j, n + i);
            }
            return mesh;
        }

        static DMesh3 ChamferedBox()
        {
            return Prism(new List<Vector2d> {
                new Vector2d(1.5, 0), new Vector2d(8.5, 0), new Vector2d(10, 1.5), new Vector2d(10, 4.5),
                new Vector2d(8.5, 6), new Vector2d(1.5, 6), new Vector2d(0, 4.5), new Vector2d(0, 1.5)
            }, 4);
        }

        // square pyramid: 4 base 3-plane corners and 1 4-plane apex (tests rank-3 QEF with 4 planes)
        static DMesh3 SquarePyramid()
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(0, 0, 0));
            int v1 = m.AppendVertex(new Vector3d(8, 0, 0));
            int v2 = m.AppendVertex(new Vector3d(8, 8, 0));
            int v3 = m.AppendVertex(new Vector3d(0, 8, 0));
            int apex = m.AppendVertex(new Vector3d(4, 4, 6));
            m.AppendTriangle(v0, v2, v1);
            m.AppendTriangle(v0, v3, v2);
            m.AppendTriangle(v0, v1, apex);
            m.AppendTriangle(v1, v2, apex);
            m.AppendTriangle(v2, v3, apex);
            m.AppendTriangle(v3, v0, apex);
            return m;
        }

        static DMesh3 FilletedBlock()
        {
            var p = new List<Vector2d>();
            double[] cx = { 8.5, 8.5, 1.5, 1.5 }, cy = { 1.5, 4.5, 4.5, 1.5 };
            for (int c = 0; c < 4; ++c)
                for (int k = 0; k <= 12; ++k) {
                    double t = (c - 1) * Math.PI / 2 + k * Math.PI / 24;
                    p.Add(new Vector2d(cx[c] + 1.5 * Math.Cos(t), cy[c] + 1.5 * Math.Sin(t)));
                }
            return Prism(p, 4);
        }

        // exact mitered offset corners of a clean polyhedron (vertices where >= 3 distinct face planes meet)
        static List<Vector3d> MiteredCorners(DMesh3 solid, double delta)
        {
            double cosSame = Math.Cos(5.0 * MathUtil.Deg2Rad);
            var corners = new List<Vector3d>();
            foreach (int vid in solid.VertexIndices()) {
                var ns = new List<Vector3d>();
                foreach (int tid in solid.VtxTrianglesItr(vid)) {
                    Vector3d n = solid.GetTriNormal(tid);
                    if (n.LengthSquared < 0.5 || ns.Any(m => m.Dot(n) > cosSame)) continue;
                    ns.Add(n);
                }
                if (ns.Count < 3) continue;
                var a = new double[9];
                Vector3d rhs = Vector3d.Zero;
                foreach (Vector3d n in ns) {
                    for (int i = 0; i < 3; ++i) for (int j = 0; j < 3; ++j) a[3 * i + j] += n[i] * n[j];
                    rhs += delta * n;
                }
                var mat = new Matrix3d(a);
                if (Math.Abs(mat.Determinant) < 1e-6) continue;
                Vector3d d = mat.Inverse() * rhs;
                double len = d.Length;
                if (len > 4 * delta) d *= 4 * delta / len;
                corners.Add(solid.GetVertex(vid) + d);
            }
            return corners;
        }

        static double CornerHitShare(DMesh3 mesh, List<Vector3d> corners, double tol)
        {
            int hit = 0;
            double tol2 = tol * tol;
            foreach (Vector3d c in corners) {
                double best = double.MaxValue;
                foreach (int vid in mesh.VertexIndices())
                    best = Math.Min(best, mesh.GetVertex(vid).DistanceSquared(c));
                if (best <= tol2) hit++;
            }
            return corners.Count == 0 ? 1.0 : (double)hit / corners.Count;
        }

        // CAD solids (cube, L-shape, chamfered block, 4-plane square pyramid): corners recovered within 0.25 offset
        // (and < 1 offset), strictly improving on Corners = false, while keeping every guarantee of the wrap.
        [Fact]
        public void Corners_CadSolids_RecoveredWithinOneOffset()
        {
            var cases = new (string name, DMesh3 mesh, double minShare)[] {
                ("box", PolyCube(10, 6, 4, (x, y, z) => true), 1.0),
                ("lshape", LShape(), 0.9),
                ("chamfer", ChamferedBox(), 1.0),
                ("pyramid", SquarePyramid(), 1.0),
            };
            foreach (var (name, input, minShare) in cases) {
                MeshAlphaWrap w = Wrap(input, 50);
                List<Vector3d> corners = MiteredCorners(input, w.UsedOffset);
                Assert.True(corners.Count >= 5, $"{name}: expected corners");

                var off = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) { Corners = false };
                Assert.True(off.Compute());
                Assert.Equal(0, off.CornerSnaps);
                double before025 = CornerHitShare(off.Mesh, corners, 0.25 * w.UsedOffset);

                var on = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
                Assert.True(on.Compute());
                double after025 = CornerHitShare(on.Mesh, corners, 0.25 * w.UsedOffset);
                double after1 = CornerHitShare(on.Mesh, corners, 1.0 * w.UsedOffset);

                Assert.True(on.CornerSnaps >= corners.Count - 1, $"{name}: CornerSnaps={on.CornerSnaps} / {corners.Count}");
                Assert.True(after025 >= minShare, $"{name}: corner025 {before025:F2} -> {after025:F2}");
                Assert.True(after1 >= minShare, $"{name}: corner1 -> {after1:F2}");
                Assert.True(after025 > before025 + 0.5, $"{name}: corner step must strictly improve {before025:F2} -> {after025:F2}");
                AssertGuarantees(on.Mesh, input, w.UsedOffset, $"corners {name}");
            }
        }

        // Unwelded triangle soup with VarifoldCreases = true: corners recovered without input edge connectivity
        [Fact]
        public void Corners_VarifoldSoup_Recovered()
        {
            DMesh3 solid = PolyCube(10, 6, 4, (x, y, z) => true);
            DMesh3 soup = new DMesh3();
            foreach (int tid in solid.TriangleIndices()) {
                Index3i t = solid.GetTriangle(tid);
                soup.AppendTriangle(soup.AppendVertex(solid.GetVertex(t.a)), soup.AppendVertex(solid.GetVertex(t.b)), soup.AppendVertex(solid.GetVertex(t.c)));
            }
            MeshAlphaWrap w = Wrap(soup, 45);
            List<Vector3d> corners = MiteredCorners(solid, w.UsedOffset);
            Assert.Equal(8, corners.Count);

            var off = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), soup, w.UsedAlpha, w.UsedOffset) { VarifoldCreases = true, Corners = false };
            Assert.True(off.Compute());
            double before025 = CornerHitShare(off.Mesh, corners, 0.25 * w.UsedOffset);

            var on = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), soup, w.UsedAlpha, w.UsedOffset) { VarifoldCreases = true };
            Assert.True(on.Compute());
            double after025 = CornerHitShare(on.Mesh, corners, 0.25 * w.UsedOffset);

            Assert.Equal(8, on.CornerSnaps);
            Assert.Equal(1.0, after025);
            Assert.True(before025 < 0.5, $"expected < 0.5 without corners, got {before025}");
            AssertGuarantees(on.Mesh, soup, w.UsedOffset, "varifold soup corners");
        }

        // Smooth / filleted parts and curved cylinder cap rims (whose 1-rings span > 30 degrees near sharp cap rims) must
        // produce zero false corners because their confirmed creases lie in a single plane and do not span 3D.
        [Fact]
        public void Corners_SmoothAndFillet_NoFalseCorners()
        {
            DMesh3 fillet = FilletedBlock();
            MeshAlphaWrap wf = Wrap(fillet, 45);
            foreach (bool vf in new[] { false, true }) {
                var pf = new AlphaWrapFeaturePass(new DMesh3(wf.Result, true), fillet, wf.UsedAlpha, wf.UsedOffset) { VarifoldCreases = vf };
                Assert.True(pf.Compute());
                Assert.Equal(0, pf.CornerSnaps);
                Assert.Equal(0, pf.RetryCorners);
                AssertGuarantees(pf.Mesh, fillet, wf.UsedOffset, $"fillet vf={vf}");
            }

            // Box (8 true corners) + thin capped cylinder (0 true corners, cap rim creases span only 2D)
            DMesh3 box = PolyCube(10, 6, 4, (x, y, z) => true);
            DMesh3 cyl = new CappedCylinderGenerator() { BaseRadius = 0.25f, TopRadius = 0.25f, Height = 4, Slices = 64 }.Generate().MakeDMesh();
            MeshTransforms.Translate(cyl, new Vector3d(14, 0, 3));
            DMesh3 scene = new DMesh3(box, true);
            MeshEditor.Append(scene, cyl);
            MeshAlphaWrap ws = Wrap(scene, 50);
            var ps = new AlphaWrapFeaturePass(new DMesh3(ws.Result, true), scene, ws.UsedAlpha, ws.UsedOffset);
            Assert.True(ps.Compute());
            // Exactly the 8 corners of the box are snapped; zero false corners on the cylinder rims
            Assert.Equal(8, ps.CornerSnaps + ps.RetryCorners);
            AssertGuarantees(ps.Mesh, scene, ws.UsedOffset, "box+thin cylinder");
        }

        // Bounded retry round: recovers operations refused earlier once neighbours moved, stays off when RetryRefused = false,
        // and preserves every guarantee.
        [Fact]
        public void RetryRefused_RecoversBlockedOperation_AndFailsWhenDisabled()
        {
            DMesh3 input = PolyCube(8, 8, 8, (x, y, z) => !(x >= 4 && y >= 4 && z >= 4));
            MeshAlphaWrap w = Wrap(input, 50);

            var off = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) { RetryRefused = false };
            Assert.True(off.Compute());
            Assert.Equal(0, off.RetryPlaneMoves + off.RetryCreaseSnaps + off.RetrySplits + off.RetryCorners + off.RetryFlips);

            var on = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset) { RetryRefused = true };
            Assert.True(on.Compute());
            int recovered = on.RetryPlaneMoves + on.RetryCreaseSnaps + on.RetrySplits + on.RetryCorners + on.RetryFlips;
            Assert.True(recovered > 0, "expected at least one refused operation recovered on the bounded retry round");
            Assert.True(on.RetrySkippedUnchanged > 0, "expected unchanged-neighbourhood refused vertices to be skipped on retry");
            Assert.Equal(0, off.RetrySkippedUnchanged);
            Assert.NotEqual(AlphaWrapManifoldStepTests.Hash(off.Mesh), AlphaWrapManifoldStepTests.Hash(on.Mesh));
            AssertGuarantees(on.Mesh, input, w.UsedOffset, "retry octant");
        }

        // Square pyramid whose apex is split into a tiny ridge shorter than the 0.5-offset corner dedupe radius:
        // two distinct 3-plane corner targets lie within 0.5 offset of each other at the apex, so try_move/clear()
        // alone would allow both vertices to snap; snappedCorners.ContainsNear deduplicates them to one corner snap.
        static DMesh3 HippedPyramid(double halfRidge)
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(0, 0, 0));
            int v1 = m.AppendVertex(new Vector3d(8, 0, 0));
            int v2 = m.AppendVertex(new Vector3d(8, 8, 0));
            int v3 = m.AppendVertex(new Vector3d(0, 8, 0));
            int a0 = m.AppendVertex(new Vector3d(4 - halfRidge, 4, 6));
            int a1 = m.AppendVertex(new Vector3d(4 + halfRidge, 4, 6));
            m.AppendTriangle(v0, v2, v1);
            m.AppendTriangle(v0, v3, v2);
            m.AppendTriangle(v0, v1, a1);
            m.AppendTriangle(v0, a1, a0);
            m.AppendTriangle(v2, v3, a0);
            m.AppendTriangle(v2, a0, a1);
            m.AppendTriangle(v3, v0, a0);
            m.AppendTriangle(v1, v2, a1);
            return m;
        }

        [Fact]
        public void Corners_NearbyCandidates_DeduplicatedToOneSnapPerCorner()
        {
            // Base diagonal ~12.8; at RelativeAlpha = 50, offset ~0.0256, so ridge length 0.01 is ~0.39 offset (< 0.5 offset).
            DMesh3 input = HippedPyramid(0.005);
            MeshAlphaWrap w = Wrap(input, 50);
            var pass = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), input, w.UsedAlpha, w.UsedOffset);
            Assert.True(pass.Compute());
            Assert.Equal(5, pass.CornerSnaps + pass.RetryCorners);
            AssertGuarantees(pass.Mesh, input, w.UsedOffset, "hipped pyramid corner dedupe");
        }

        // Invariance over Similarity.All() (2^k scales bit-for-bit), determinism across MaxThreads, and reuse (second Compute
        // resets counters and snappedCorners both on the already-snapped mesh and on a fresh raw wrap).
        [Fact]
        public void Corners_Invariance_Determinism_AndReuse()
        {
            DMesh3 input = PolyCube(10, 6, 4, (x, y, z) => true);
            MeshAlphaWrap w0 = Wrap(input, 30);
            var p0 = new AlphaWrapFeaturePass(new DMesh3(w0.Result, true), input, w0.UsedAlpha, w0.UsedOffset);
            Assert.True(p0.Compute());
            Assert.Equal(8, p0.CornerSnaps);
            Assert.Equal(1.0, CornerHitShare(p0.Mesh, MiteredCorners(input, w0.UsedOffset), 0.25 * w0.UsedOffset));
            string h0 = AlphaWrapManifoldStepTests.Hash(p0.Mesh);

            // Determinism across MaxThreads and repeated runs
            foreach (int mt in new[] { 1, 2, 4, 0, 1 }) {
                var pm = new AlphaWrapFeaturePass(new DMesh3(w0.Result, true), input, w0.UsedAlpha, w0.UsedOffset) { MaxThreads = mt };
                Assert.True(pm.Compute());
                Assert.Equal(h0, AlphaWrapManifoldStepTests.Hash(pm.Mesh));
                Assert.Equal(p0.CornerSnaps, pm.CornerSnaps);
            }

            // Similarity.All(): 2^k scales exact bit-for-bit, rotations/translations recover all 8 corners cleanly
            foreach (Similarity s in Similarity.All()) {
                DMesh3 m = new DMesh3(input);
                MeshTransforms.PerVertexTransform(m, s.Apply);
                MeshAlphaWrap w = Wrap(m, 30);
                var p = new AlphaWrapFeaturePass(new DMesh3(w.Result, true), m, w.UsedAlpha, w.UsedOffset);
                Assert.True(p.Compute(), s.Name);
                AssertGuarantees(p.Mesh, m, w.UsedOffset, s.Name);
                Assert.Equal(1.0, CornerHitShare(p.Mesh, MiteredCorners(m, w.UsedOffset), 0.25 * w.UsedOffset));
                if (s.IsExact) {
                    Assert.Equal(8, p.CornerSnaps);
                    Assert.Equal(p0.Mesh.TriangleCount, p.Mesh.TriangleCount);
                    Assert.True(p0.Mesh.VertexIndices().All(v => p.Mesh.GetVertex(v) == s.Apply(p0.Mesh.GetVertex(v))), s.Name);
                }
            }

            // Reuse on the same instance with a fresh raw wrap must reset snappedCorners and reproduce h0 bit-for-bit
            p0.Mesh = new DMesh3(w0.Result, true);
            Assert.True(p0.Compute());
            Assert.Equal(8, p0.CornerSnaps);
            Assert.Equal(h0, AlphaWrapManifoldStepTests.Hash(p0.Mesh));

            // Reuse on the already-snapped mesh is idempotent and matches a fresh instance bit-for-bit
            var fresh = new AlphaWrapFeaturePass(new DMesh3(p0.Mesh, false), input, w0.UsedAlpha, w0.UsedOffset);
            Assert.True(fresh.Compute());
            Assert.True(p0.Compute());
            Assert.Equal(0, p0.CornerSnaps);
            Assert.Equal(fresh.CornerSnaps, p0.CornerSnaps);
            Assert.Equal(AlphaWrapManifoldStepTests.Hash(new DMesh3(fresh.Mesh, true)), AlphaWrapManifoldStepTests.Hash(new DMesh3(p0.Mesh, true)));
        }

        [Fact]
        public void SegmentGrid_AnyWithinCorner_ExtremeScales_AndDirectionAlignment()
        {
            Type sgType = typeof(AlphaWrapFeaturePass).GetNestedType("SegmentGrid", BindingFlags.NonPublic);
            ConstructorInfo ctor = sgType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
                new[] { typeof(List<Segment3d>), typeof(double), typeof(Vector3d) }, null);
            MethodInfo anyCornerMi = sgType.GetMethod("AnyWithinCorner", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(ctor);
            Assert.NotNull(anyCornerMi);
            double cosAlign = Math.Cos(15.0 * MathUtil.Deg2Rad);

            foreach (int exp in new[] { 0, -600, 600 }) {
                double s = ExactPoint3.ScaleB(1.0, exp);
                double off = ExactPoint3.ScaleB(s, -6);
                var seg = new Segment3d(new Vector3d(0.5 * s, 0, 0), Vector3d.AxisX, 0.5 * s);
                object grid = ctor.Invoke(new object[] { new List<Segment3d> { seg }, s, Vector3d.Zero });

                // Corner lying 2.5 offsets past segment endpoint along X, 0.5 offsets off line: must match X, reject Y
                Vector3d corner = new Vector3d(s + 2.5 * off, 0.5 * off, 0);
                Assert.True((bool)anyCornerMi.Invoke(grid, new object[] { corner, Vector3d.AxisX, cosAlign, 1.0 * off, 4.0 * off }), $"exp={exp} aligned");
                Assert.False((bool)anyCornerMi.Invoke(grid, new object[] { corner, Vector3d.AxisY, cosAlign, 1.0 * off, 4.0 * off }), $"exp={exp} orthogonal rejected");
                // Perpendicular distance 2 offsets > perpTol (1 offset): rejected
                Assert.False((bool)anyCornerMi.Invoke(grid, new object[] { new Vector3d(0.5 * s, 2.0 * off, 0), Vector3d.AxisX, cosAlign, 1.0 * off, 4.0 * off }), $"exp={exp} perp rejected");
                // Extension 5 offsets > extTol (4 offsets): rejected
                Assert.False((bool)anyCornerMi.Invoke(grid, new object[] { new Vector3d(s + 5.0 * off, 0, 0), Vector3d.AxisX, cosAlign, 1.0 * off, 4.0 * off }), $"exp={exp} ext rejected");
            }

            // Non-finite segment center/direction and degenerate zero-extent segment must safely return false (no recursion crash)
            var badSegs = new List<Segment3d> {
                new Segment3d(new Vector3d(double.PositiveInfinity, 0, 0), Vector3d.AxisX, 1.0),
                new Segment3d(Vector3d.Zero, new Vector3d(double.NaN, 0, 0), 1.0),
                new Segment3d(Vector3d.Zero, Vector3d.AxisX, 0.0),
            };
            object badGrid = ctor.Invoke(new object[] { badSegs, 1.0, Vector3d.Zero });
            Assert.False((bool)anyCornerMi.Invoke(badGrid, new object[] { Vector3d.Zero, Vector3d.AxisX, cosAlign, 1.0, 4.0 }));

            // Opposite-sign 1e308 coordinates along diagonal (1,1,1)/sqrt(3): dot product would overflow without rescaling
            Vector3d diagDir = new Vector3d(1, 1, 1).Normalized;
            var hugeSeg = new Segment3d(new Vector3d(-6e307, -6e307, -6e307), diagDir, 1e307);
            object hugeGrid = ctor.Invoke(new object[] { new List<Segment3d> { hugeSeg }, 1e307, Vector3d.Zero });
            Vector3d hugePt = hugeSeg.Center + 1.2e307 * diagDir;
            Assert.True((bool)anyCornerMi.Invoke(hugeGrid, new object[] { hugePt, diagDir, cosAlign, 1e306, 5e306 }));
            Assert.False((bool)anyCornerMi.Invoke(hugeGrid, new object[] { new Vector3d(6e307, 6e307, 6e307), diagDir, cosAlign, 1e306, 5e306 }));

            // wideSegs and MaxQueryCells fallback paths
            var wide = new Segment3d(new Vector3d(5e11, 0, 0), Vector3d.AxisX, 5e11);
            object wideGrid = ctor.Invoke(new object[] { new List<Segment3d> { wide }, 1.0, Vector3d.Zero });
            Assert.True((bool)anyCornerMi.Invoke(wideGrid, new object[] { new Vector3d(1e12 + 2.0, 0.5, 0), Vector3d.AxisX, cosAlign, 1.0, 4.0 }));
            Assert.False((bool)anyCornerMi.Invoke(wideGrid, new object[] { new Vector3d(1e12 + 2.0, 0.5, 0), Vector3d.AxisY, cosAlign, 1.0, 4.0 }));

            var unit = new Segment3d(new Vector3d(0.5, 0, 0), Vector3d.AxisX, 0.5);
            object unitGrid = ctor.Invoke(new object[] { new List<Segment3d> { unit }, 1.0, Vector3d.Zero });
            Assert.True((bool)anyCornerMi.Invoke(unitGrid, new object[] { new Vector3d(1.5, 0.5, 0), Vector3d.AxisX, cosAlign, 1.0, 1e6 }));
            Assert.False((bool)anyCornerMi.Invoke(unitGrid, new object[] { new Vector3d(1.5, 5.0, 0), Vector3d.AxisX, cosAlign, 1.0, 1e6 }));
        }

        [Fact]
        public void CornerSolvers_EdgeCases_RankTwoAtOrigin_ExtremeScales_AndNonFinite()
        {
            Type peType = typeof(AlphaWrapFeaturePass).GetNestedType("PlaneEntry", BindingFlags.NonPublic);
            FieldInfo nFi = peType.GetField("N"), dFi = peType.GetField("D");
            MethodInfo solve3Mi = typeof(AlphaWrapFeaturePass).GetMethod("solve_three_planes", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo solveQefMi = typeof(AlphaWrapFeaturePass).GetMethod("solve_qef_planes", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(solve3Mi);
            Assert.NotNull(solveQefMi);

            object makePlane(Vector3d n, double d)
            {
                object pe = Activator.CreateInstance(peType);
                nFi.SetValue(pe, n);
                dFi.SetValue(pe, d);
                return pe;
            }

            Type listType = typeof(List<>).MakeGenericType(peType);
            MethodInfo addMi = listType.GetMethod("Add");
            var solver = new SymmetricEigenSolver(3, 64);

            // Rank-2 pencil of 4 planes all passing through v = (0,0,0) (mr == 0): QEF must still reject rank < 3!
            object rank2 = Activator.CreateInstance(listType);
            addMi.Invoke(rank2, new[] { makePlane(Vector3d.AxisX, 0) });
            addMi.Invoke(rank2, new[] { makePlane(Vector3d.AxisY, 0) });
            addMi.Invoke(rank2, new[] { makePlane(new Vector3d(1, 1, 0).Normalized, 0) });
            addMi.Invoke(rank2, new[] { makePlane(new Vector3d(1, -1, 0).Normalized, 0) });
            var qArgs = new object[] { rank2, Vector3d.Zero, solver, Vector3d.Zero };
            Assert.False((bool)solveQefMi.Invoke(null, qArgs));

            // Extreme scales 2^±600: exact scaled solution in both solve_three_planes and solve_qef_planes
            foreach (int exp in new[] { 0, -600, 600 }) {
                double s = ExactPoint3.ScaleB(1.0, exp);
                var p0 = makePlane(Vector3d.AxisX, s);
                var p1 = makePlane(Vector3d.AxisY, s);
                var p2 = makePlane(Vector3d.AxisZ, s);
                var p3 = makePlane(new Vector3d(1, 1, 1).Normalized, Math.Sqrt(3.0) * s);

                var args3 = new object[] { p0, p1, p2, Vector3d.Zero, Vector3d.Zero };
                Assert.True((bool)solve3Mi.Invoke(null, args3), $"solve3 exp={exp}");
                Assert.Equal(new Vector3d(s, s, s), (Vector3d)args3[4]);

                object qPlanes = Activator.CreateInstance(listType);
                addMi.Invoke(qPlanes, new[] { p0 });
                addMi.Invoke(qPlanes, new[] { p1 });
                addMi.Invoke(qPlanes, new[] { p2 });
                addMi.Invoke(qPlanes, new[] { p3 });
                var argsQ = new object[] { qPlanes, Vector3d.Zero, solver, Vector3d.Zero };
                Assert.True((bool)solveQefMi.Invoke(null, argsQ), $"solveQef exp={exp}");
                Vector3d got = (Vector3d)argsQ[3];
                Assert.True((got - new Vector3d(s, s, s)).MaxAbs <= 1e-12 * s, $"solveQef exp={exp} got={got}");
            }

            // Non-finite v or D must safely return false
            object badQ = Activator.CreateInstance(listType);
            addMi.Invoke(badQ, new[] { makePlane(Vector3d.AxisX, double.NaN) });
            addMi.Invoke(badQ, new[] { makePlane(Vector3d.AxisY, 1) });
            addMi.Invoke(badQ, new[] { makePlane(Vector3d.AxisZ, 1) });
            Assert.False((bool)solveQefMi.Invoke(null, new object[] { badQ, Vector3d.Zero, solver, Vector3d.Zero }));
            Assert.False((bool)solve3Mi.Invoke(null, new object[] { makePlane(Vector3d.AxisX, double.PositiveInfinity), makePlane(Vector3d.AxisY, 1), makePlane(Vector3d.AxisZ, 1), Vector3d.Zero, Vector3d.Zero }));
        }
    }
}
