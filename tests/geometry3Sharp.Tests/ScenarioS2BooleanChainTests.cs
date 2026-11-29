using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Dogfood scenario S2 of #1786, a CAD Boolean chain: 65 sequential Booleans on a plate (ribs standing on its top face,
    /// a 6 x 4 grid of through holes, bosses and holes through them, randomly rotated boxes and cylinders, an exact and two
    /// near-coincident re-drills (radius + 1e-9, centre + 1e-10), a pad flush with a side face and one 1e-9 inside it, a slot,
    /// a through pocket coplanar with top and bottom, a chamfer, holes along x), with ExactMeshBoolean, SolidBooleanPipeline,
    /// the lazy ExactMesh (one n-ary boolean) and snap rounding (SolidBooleanPipeline.InputGrid). After every step: the
    /// status, finite coordinates, NotCleanReason == ""; over Similarity.All() (2^k bit for bit), repeated runs and serial ==
    /// parallel. Not in here while their issue is open: the lazy chain in the rotated frame (#1804) and snap rounding in the
    /// rotated frames (#1805).
    /// </summary>
    public class ScenarioS2BooleanChainTests
    {
        static readonly ExactMeshBoolean.Operations U = ExactMeshBoolean.Operations.Union, D = ExactMeshBoolean.Operations.Difference;

        static DMesh3 Plate() => ScenarioParts.Box(Vector3d.Zero, new Vector3d(100, 60, 8));

        public static List<(string Name, ExactMeshBoolean.Operations Op, DMesh3 Tool)> Chain()
        {
            var rnd = new Random(7);
            var ops = new List<(string, ExactMeshBoolean.Operations, DMesh3)>();
            for (int i = 0; i < 4; ++i)
                ops.Add(($"rib{i}", U, ScenarioParts.Box(new Vector3d(5 + 25 * i, 2, 8), new Vector3d(9 + 25 * i, 58, 16))));     // on the top face
            ops.Add(("ribX", U, ScenarioParts.Box(new Vector3d(2, 28, 8), new Vector3d(98, 32, 14))));
            for (int i = 0; i < 6; ++i)
                for (int j = 0; j < 4; ++j)
                    ops.Add(($"hole{i}{j}", D, ScenarioParts.Cylinder(15 + 14 * i, 9 + 14 * j, -1, 9, 2.5, 20)));
            for (int i = 0; i < 4; ++i)
                ops.Add(($"boss{i}", U, ScenarioParts.Cylinder(7 + 25 * i, 30, 8, 20, 3.5, 20)));
            for (int i = 0; i < 4; ++i)
                ops.Add(($"bossHole{i}", D, ScenarioParts.Cylinder(7 + 25 * i, 30, 4, 21, 1.5, 16)));
            for (int i = 0; i < 10; ++i) {
                var c = new Vector3d(10 + 80 * rnd.NextDouble(), 5 + 50 * rnd.NextDouble(), 8);
                DMesh3 b = ScenarioParts.Box(c - new Vector3d(3, 1.5, 2), c + new Vector3d(3, 1.5, 3));
                ops.Add(($"rbox{i}", U, ScenarioParts.Rotated(b, c, new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, 1), 360 * rnd.NextDouble())));
            }
            for (int i = 0; i < 6; ++i) {
                var c = new Vector3d(10 + 80 * rnd.NextDouble(), 5 + 50 * rnd.NextDouble(), 8);
                DMesh3 cyl = ScenarioParts.Cylinder(c.x, c.y, 4, 12, 1.8, 16);
                ops.Add(($"rcyl{i}", D, ScenarioParts.Rotated(cyl, c, new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, 1), 360 * rnd.NextDouble())));
            }
            ops.Add(("redrill", D, ScenarioParts.Cylinder(15, 9, -1, 9, 2.5, 20)));
            ops.Add(("redrillNear", D, ScenarioParts.Cylinder(15, 9, -1, 9, 2.5 + 1e-9, 20)));
            ops.Add(("redrillShift", D, ScenarioParts.Cylinder(29 + 1e-10, 9, -1, 9, 2.5, 20)));
            ops.Add(("padFlush", U, ScenarioParts.Box(new Vector3d(100, 10, 0), new Vector3d(104, 20, 8))));
            ops.Add(("padNear", U, ScenarioParts.Box(new Vector3d(100 - 1e-9, 40, 0), new Vector3d(104, 50, 8))));
            ops.Add(("slot", D, ScenarioParts.Box(new Vector3d(30, 20, 4), new Vector3d(70, 24, 9))));
            ops.Add(("pocketThrough", D, ScenarioParts.Box(new Vector3d(45, 40, 0), new Vector3d(55, 50, 8))));
            ops.Add(("chamfer", D, ScenarioParts.Rotated(ScenarioParts.Box(new Vector3d(-3, -5, -3), new Vector3d(3, 65, 3)), new Vector3d(0, 30, 0), Vector3d.AxisY, 45)));
            for (int j = 0; j < 4; ++j)
                ops.Add(($"xhole{j}", D, ScenarioParts.Translated(ScenarioParts.Rotated(ScenarioParts.Cylinder(0, 0, -1, 101, 1.2, 12), Vector3d.Zero, Vector3d.AxisY, 90), new Vector3d(0, 8 + 14 * j, 12))));
            return ops;
        }

        // the volume of the exact result at the end of the chain (measured 2026-11-29, the same in all frames within 1e-6)
        const double FinalVolume = 52335.6539;

        enum Mode { Exact, Pipeline, Grid }

        static double GridFor(Similarity s) => Math.Pow(2, Math.Round(Math.Log(1.2e-4 * s.Scale, 2)));    // 2^-13 at scale 1

        // the chain in frame s with one step per operation; every step is asserted. Returns the result of every step (with keep:
        // null at the steps (k, count) it rejects, except the last, to hold less memory; the list has one entry per step)
        static List<DMesh3> Run(Similarity s, Mode mode, int steps = int.MaxValue, Func<int, int, bool> keep = null)
        {
            var results = new List<DMesh3>();
            DMesh3 cur = Invariance.Transformed(Plate(), s);
            var chain = Chain().Take(steps).ToList();
            foreach (var (name, op, tool0) in chain) {
                DMesh3 tool = Invariance.Transformed(tool0, s);
                DMesh3 res;
                if (mode == Mode.Exact) {
                    var b = new ExactMeshBoolean(cur, tool, op);
                    Assert.True(b.Compute(), $"{s.Name} {name}: {b.Status} {b.Error}");
                    Assert.True(b.RoundingClean, $"{s.Name} {name}: rounding not clean");
                    res = b.Result;
                } else {
                    var p = new SolidBooleanPipeline(cur, tool, op);
                    if (mode == Mode.Grid)
                        p.InputGrid = GridFor(s);
                    Assert.True(p.Compute(), $"{s.Name} {name}: {p.Status} {p.Error}");
                    Assert.True(p.Report.ResultKind == SolidBooleanResultKind.Solid, $"{s.Name} {name}: {p.Report.ResultKind}");
                    res = p.Result;
                }
                ScenarioParts.AssertStep($"{s.Name} {name}", res);
                results.Add(keep == null || results.Count == chain.Count - 1 || keep(results.Count, chain.Count) ? res : null);
                cur = res;
            }
            return results;
        }

        static void AssertFinalVolume(Similarity s, DMesh3 last, double tolerance)
        {
            double v = Invariance.Volume(last) / (s.Scale * s.Scale * s.Scale);
            Assert.True(Math.Abs(v - FinalVolume) <= tolerance * FinalVolume, $"{s.Name}: final volume {v:R} vs {FinalVolume}");
        }

        // the rotated frames keep about 3x the triangles (no face is coplanar with an axis plane any more, so fewer flat regions
        // merge): 4.3 s for the exact chain with its checks and 5.9 s for the pipeline, so they are Slow theories of their own
        // One run of the chain per (frame, mode), shared by the tests of the class (the contract test of a frame, the 2^k bit-for-bit
        // tests, the repeated-run tests), so the identity run and the 2^k runs are not repeated. The first test that needs a run pays
        // for it, so the time of a test depends on the order the tests run in. The meshes are never changed. Not used inside
        // ScenarioParts.Serial (that run must be computed serial). Memory: a run keeps only the steps its consumers read: every step
        // of the Exact runs of the 2^k frames (the bit-for-bit comparison), steps 1-30 of the Pipeline and Grid runs of those frames
        // (the 2^k comparison and the repeated-run tests), and the last result of all runs (the contract tests)
        static readonly ConcurrentDictionary<string, Lazy<List<DMesh3>>> SharedRuns = new ConcurrentDictionary<string, Lazy<List<DMesh3>>>();

        const int HeadSteps = 30;

        static List<DMesh3> Shared(Similarity s, Mode mode)
        {
            bool exactFrame = s.IsExact;
            Func<int, int, bool> keep = (k, n) => exactFrame && (mode == Mode.Exact || k < HeadSteps);
            return SharedRuns.GetOrAdd(s.Name + "|" + mode, _ => new Lazy<List<DMesh3>>(() => Run(s, mode, int.MaxValue, keep))).Value;
        }

        static readonly string[] RotatedFrames = { Similarity.Rotated.Name, Similarity.RotatedUtmMillimetre.Name };
        public static IEnumerable<object[]> AxisFrames() => ScenarioParts.NamesExcept(RotatedFrames);
        public static IEnumerable<object[]> Rotated() => RotatedFrames.Select(n => new object[] { n });

        [Theory]
        [MemberData(nameof(AxisFrames))]
        public void ExactChain_MeetsTheContract_UnderSimilarity(string name) => ExactChain(name);

        [Theory]
        [MemberData(nameof(Rotated))]
        [Trait("Category", "Slow")]     // a rotated frame: 3x the triangles, about 5 s with the full chain (see RotatedFrames)
        public void ExactChain_MeetsTheContract_RotatedFrames(string name) => ExactChain(name);

        static void ExactChain(string name)
        {
            Similarity s = Similarity.ByName(name);
            List<DMesh3> r = Shared(s, Mode.Exact);
            Assert.Equal(Chain().Count, r.Count);
            AssertFinalVolume(s, r.Last(), 1e-6);
            // the repair step of #1786 S2 on the chain's result: a clean solid stays the same solid
            var repair = new MeshRobustRepair(new DMesh3(r.Last()));
            Assert.True(repair.Apply(), repair.ResultReason);
            ScenarioParts.AssertStep(s.Name + " repair", repair.Mesh);
            Assert.True(Math.Abs(Invariance.Volume(repair.Mesh) - Invariance.Volume(r.Last())) <= 1e-12 * Invariance.Volume(r.Last()), s.Name + ": repair changed the volume");
        }

        [Theory]
        [MemberData(nameof(AxisFrames))]
        public void PipelineChain_MeetsTheContract_UnderSimilarity(string name) => PipelineChain(name);

        [Theory]
        [MemberData(nameof(Rotated))]
        [Trait("Category", "Slow")]     // a rotated frame: 3x the triangles, about 6 s with the full chain (see RotatedFrames)
        public void PipelineChain_MeetsTheContract_RotatedFrames(string name) => PipelineChain(name);

        static void PipelineChain(string name)
        {
            Similarity s = Similarity.ByName(name);
            List<DMesh3> r = Shared(s, Mode.Pipeline);
            AssertFinalVolume(s, r.Last(), 1e-6);
        }

        public static IEnumerable<object[]> Pow2Frames() => Similarity.All().Where(f => f.IsExact && f != Similarity.Identity).Select(f => new object[] { f.Name });

        [Theory]
        [MemberData(nameof(Pow2Frames))]
        public void ExactChain_Pow2Frames_BitForBit_EveryStep(string name)
        {
            Similarity s = Similarity.ByName(name);
            List<DMesh3> id = Shared(Similarity.Identity, Mode.Exact), r = Shared(s, Mode.Exact);
            for (int k = 0; k < id.Count; ++k)
                Assert.True(Invariance.GeometricDifference(id[k], Invariance.MappedBack(r[k], s)) == "", $"{s.Name}: step {k + 1} not bit for bit");
        }

        // the first 30 steps (ribs, the hole grid, the bosses): repeated runs and serial == parallel, every step
        [Fact]
        public void ExactChain_RepeatedRun_And_SerialEqualsParallel_EveryStep()
        {
            List<DMesh3> a = Shared(Similarity.Identity, Mode.Exact).Take(30).ToList(), b = Run(Similarity.Identity, Mode.Exact, 30);
            List<DMesh3> serial = ScenarioParts.Serial(() => Run(Similarity.Identity, Mode.Exact, 30));
            for (int k = 0; k < a.Count; ++k) {
                Assert.True(Invariance.Difference(a[k], b[k]) == "", $"repeated: step {k + 1}: {Invariance.Difference(a[k], b[k])}");
                Assert.True(Invariance.GeometricDifference(a[k], serial[k]) == "", $"serial: step {k + 1}: {Invariance.GeometricDifference(a[k], serial[k])}");
            }
        }

        // the pipeline (it has parallel paths of its own): the first 30 steps, repeated and serial == parallel, every step; the
        // 2^k bits of every step for the first 30 steps
        [Fact]
        public void PipelineChain_RepeatedRun_And_SerialEqualsParallel_EveryStep()
        {
            List<DMesh3> a = Shared(Similarity.Identity, Mode.Pipeline).Take(30).ToList(), b = Run(Similarity.Identity, Mode.Pipeline, 30);
            List<DMesh3> serial = ScenarioParts.Serial(() => Run(Similarity.Identity, Mode.Pipeline, 30));
            for (int k = 0; k < a.Count; ++k) {
                Assert.True(Invariance.Difference(a[k], b[k]) == "", $"repeated: step {k + 1}: {Invariance.Difference(a[k], b[k])}");
                Assert.True(Invariance.GeometricDifference(a[k], serial[k]) == "", $"serial: step {k + 1}: {Invariance.GeometricDifference(a[k], serial[k])}");
            }
        }

        // (these compare steps 1-30 of the shared full runs of the Pipeline and Grid chains, which the contract tests also use: the
        // steps after 30 of the identity and 2^k frames are run for the contract tests, not for this one)
        [Theory]
        [MemberData(nameof(Pow2Frames))]
        public void PipelineAndGridChains_Pow2Frames_BitForBit_EveryStep(string name)
        {
            Similarity s = Similarity.ByName(name);
            foreach (Mode mode in new[] { Mode.Pipeline, Mode.Grid }) {
                List<DMesh3> id = Shared(Similarity.Identity, mode), r = Shared(s, mode);
                for (int k = 0; k < HeadSteps; ++k)
                    Assert.True(Invariance.GeometricDifference(id[k], Invariance.MappedBack(r[k], s)) == "", $"{s.Name} {mode}: step {k + 1} not bit for bit");
            }
        }

        // the whole chain as one lazy expression, one n-ary boolean and one rounding: the same solid as the sequential chain
        // (rotated: #1804, the rounding leaves a degenerate triangle and a contact)
        public static IEnumerable<object[]> LazyFrames() => ScenarioParts.NamesExcept(Similarity.Rotated.Name);

        [Theory]
        [MemberData(nameof(LazyFrames))]
        public void LazyChain_OneRounding_MeetsTheContract(string name)
        {
            Similarity s = Similarity.ByName(name);
            ExactMesh e = ExactMesh.FromDMesh(Invariance.Transformed(Plate(), s));
            foreach (var (_, op, tool) in Chain()) {
                ExactMesh t = ExactMesh.FromDMesh(Invariance.Transformed(tool, s));
                e = op == U ? e.Union(t) : e.Difference(t);
            }
            ExactMeshBoolean b = e.ToBoolean();
            Assert.True(b.Compute(), b.Error);
            Assert.True(b.RoundingClean, s.Name + ": rounding not clean");
            ScenarioParts.AssertStep(s.Name + " lazy", b.Result);
            AssertFinalVolume(s, b.Result, 1e-6);
        }

        // snap rounding of the inputs to a grid of 2^-13 (scaled with the frame): the same chain, clean after every step
        // (the rotated frames: #1805, contacts after two steps)
        public static IEnumerable<object[]> GridFrames() => ScenarioParts.NamesExcept(Similarity.Rotated.Name, Similarity.RotatedUtmMillimetre.Name);

        [Theory]
        [MemberData(nameof(GridFrames))]
        public void GridChain_MeetsTheContract(string name)
        {
            Similarity s = Similarity.ByName(name);
            List<DMesh3> r = Shared(s, Mode.Grid);
            AssertFinalVolume(s, r.Last(), 1e-5);     // the grid moves the inputs by up to half a cell
        }

        // a 15 x 15 grid of holes drilled one by one (225 steps): clean after every step, and the step time does not grow with the
        // mesh (measured 50-90 ms per step from 1.8k to 19k triangles, 15 s in all: above the 10 s cap of the PR tier). The time
        // check compares the totals of the first and the last 50 steps (a factor 4: a GC pause or a busy runner moves a few steps,
        // not the total of 50; a step cost growing with the mesh, 10x the triangles, would)
        [Fact]
        [Trait("Category", "Nightly")]      // 225 sequential booleans, about 15 s: the chain's length is the check
        public void LongHoleGrid_StaysClean_AndStepTimeDoesNotGrow()
        {
            const int n = 15;
            DMesh3 cur = ScenarioParts.Box(Vector3d.Zero, new Vector3d(10 * n + 10, 10 * n + 10, 5));
            var times = new List<long>();
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    var sw = Stopwatch.StartNew();
                    var b = new ExactMeshBoolean(cur, ScenarioParts.Cylinder(10 + 10 * i, 10 + 10 * j, -1, 6, 2.5, 20), D);
                    Assert.True(b.Compute(), b.Error);
                    Assert.True(b.RoundingClean);
                    cur = b.Result;
                    times.Add(sw.ElapsedMilliseconds);
                    ScenarioParts.AssertStep($"hole {i},{j}", cur);
                }
            // plate minus 225 prisms of the 20-gon of radius 2.5 through its height 5
            double hole = 0.5 * 20 * 2.5 * 2.5 * Math.Sin(2 * Math.PI / 20) * 5, expected = (10 * n + 10) * (10 * n + 10) * 5 - n * n * hole;
            Assert.True(Math.Abs(Invariance.Volume(cur) - expected) <= 1e-9 * expected, $"{Invariance.Volume(cur):R} vs {expected:R}");
            long first = times.Skip(5).Take(50).Sum(), last = times.Skip(times.Count - 50).Sum();
            Assert.True(last <= 4 * first + 200, $"the time of 50 steps grew from {first} ms to {last} ms");
        }
    }
}
