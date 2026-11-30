using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The pipeline fuzzer (#1786 part 2, Harness/PipelineFuzzer.cs): a small seeded smoke set for the PR tier, a nightly run with a fixed seed budget, and
    /// tests of the machinery itself with faulty steps (every kind of failure is found, the shrinker returns the minimal chain, the report is a regression test).
    /// </summary>
    public class PipelineFuzzerTests
    {
        // ------------------------------------------------------------------ the smoke set and the nightly run
        // seeds that run in 0.3 s or less each here (the chains differ in input and steps); the others are the nightly's
        public static IEnumerable<object[]> SmokeSeeds() => new[] { 2, 4, 5, 8, 14, 15, 16, 20, 24, 26 }.Select(s => new object[] { s });

        static void AssertHolds(PipelineChain chain, PipelineOptions options)
        {
            PipelineFailure f = PipelineFuzzer.Run(chain, options);
            if (f != null) Assert.Fail(PipelineFuzzer.Report(chain, f, options));
        }

        [Theory]
        [MemberData(nameof(SmokeSeeds))]
        public void Smoke_ChainKeepsTheContract(int seed)
        {
            var options = new PipelineOptions();
            PipelineChain chain = PipelineFuzzer.Generate(seed);
            AssertHolds(chain, options);
            Assert.True(options.StepsRun >= 1, "no step ran: " + chain);
        }

        // Nightly: the run is the check (hundreds of chains: a chain takes 0.85 s on average with the repeated runs and the frames, up to 13 s with
        // MeshOffset on a large input, 1500 chains are about 21 minutes, within the 90 minute budget of the job); the seeds are fixed, so a failure is
        // reproduced by its chain text (a failing chain is also shrunk, 2 minutes at most each; the loop stops after 40 minutes, the job allows 90). Findings so far: #1975 (Reducer with PreventSelfIntersections, seed 100422: skipped above MaxTriangles)
        [Fact]
        [Trait("Category", "Nightly")]
        public void Nightly_FixedSeedBudget()
        {
            const int first = 100000, count = 1500;
            var failures = new List<string>();
            var wall = System.Diagnostics.Stopwatch.StartNew();
            int ran = 0;
            for (int seed = first; seed < first + count && wall.Elapsed.TotalMinutes < 40; ++seed, ++ran) {
                var options = new PipelineOptions { InvarianceRate = 0.5 };
                PipelineChain chain = PipelineFuzzer.Generate(seed);
                PipelineFailure f = PipelineFuzzer.Run(chain, options);
                if (f != null) failures.Add("seed " + seed + ": " + PipelineFuzzer.Report(chain, f, options));
            }
            Assert.True(failures.Count == 0, failures.Count + " failing chains of " + ran + ":\n" + string.Join("\n", failures));
            Assert.True(ran >= 500, "only " + ran + " chains in " + wall.Elapsed);
        }

        // ------------------------------------------------------------------ the chain text and the generator
        [Fact]
        public void ChainText_RoundTrips()
        {
            for (int seed = 0; seed < 50; ++seed) {
                PipelineChain c = PipelineFuzzer.Generate(seed);
                Assert.Equal(c.ToString(), PipelineChain.Parse(c.ToString()).ToString());
            }
            Assert.Equal("sphere 8 4 | Remesh 17 | Offset 5", PipelineChain.Parse("sphere 8 4 | Remesh 17 | Offset 5").ToString());
            Assert.Equal("box 1 0", PipelineChain.Parse("box 1 0").ToString());
        }

        [Fact]
        public void Generate_IsSeeded_AndComposesThreeToSixKnownSteps()
        {
            var names = new HashSet<string>(PipelineFuzzer.Steps.Select(s => s.Name));
            var used = new HashSet<string>(); var inputs = new HashSet<string>();
            for (int seed = 0; seed < 300; ++seed) {
                PipelineChain c = PipelineFuzzer.Generate(seed);
                Assert.Equal(c.ToString(), PipelineFuzzer.Generate(seed).ToString());
                Assert.InRange(c.Steps.Count, 3, 6);
                foreach (var st in c.Steps) { Assert.Contains(st.Name, names); used.Add(st.Name); }
                var (lo, hi) = PipelineFuzzer.SizeRange(c.Input);
                Assert.InRange(c.Size, lo, hi);
                inputs.Add(c.Input);
                Assert.True(PipelineFuzzer.BuildInput(c).TriangleCount > 0);
            }
            Assert.Equal(names.Count, used.Count);      // every step is used
            Assert.Equal(PipelineFuzzer.InputKinds.Length, inputs.Count);
        }

        [Fact]
        public void Run_IsDeterministic()
        {
            PipelineChain c = PipelineFuzzer.Generate(5);
            var a = new PipelineOptions(); var b = new PipelineOptions();
            Assert.Null(PipelineFuzzer.Run(c, a));
            Assert.Null(PipelineFuzzer.Run(c, b));
            Assert.Equal(a.StepsRun, b.StepsRun);
        }

        // ------------------------------------------------------------------ faulty steps: every kind of failure is found
        sealed class FaultStep : PipelineStep
        {
            readonly string name; readonly Func<DMesh3, Random, FuzzStepResult> f;
            public FaultStep(string name, Func<DMesh3, Random, FuzzStepResult> f) { this.name = name; this.f = f; }
            public override string Name => name;
            public override FuzzStepResult Run(DMesh3 m, Random rng) => f(m, rng);
        }

        static PipelineOptions With(params PipelineStep[] faulty) =>
            new PipelineOptions { Steps = PipelineFuzzer.Steps.Concat(faulty).ToList(), InvarianceRate = 0 };

        static PipelineFailure RunFault(PipelineStep fault, PipelineOptions options = null, string input = "sphere 4 0")
        {
            options = options ?? With(fault);
            if (options.Steps == null || !options.Steps.Contains(fault)) options.Steps = (options.Steps ?? PipelineFuzzer.Steps.ToList()).Concat(new[] { fault }).ToList();
            return PipelineFuzzer.Run(PipelineChain.Parse(input + " | Smooth 3 | " + fault.Name + " 7 | Smooth 4"), options);
        }

        [Fact]
        public void Faults_AreFoundByKind()
        {
            DMesh3 Moved(DMesh3 m, double dx) { var c = new DMesh3(m); MeshTransforms.Translate(c, new Vector3d(dx, 0, 0)); return c; }
            int calls = 0;
            var cases = new (string kind, PipelineStep step)[] {
                ("status", new FaultStep("Status", (m, r) => FuzzStepResult.Fail("an unexpected status"))),
                ("finite", new FaultStep("Nan", (m, r) => { var c = new DMesh3(m); c.SetVertex(c.VertexIndices().First(), new Vector3d(double.NaN, 0, 0)); return new FuzzStepResult { Mesh = c }; })),
                ("empty", new FaultStep("Empty", (m, r) => new FuzzStepResult { Mesh = new DMesh3() })),
                ("closed", new FaultStep("Opens", (m, r) => { var c = new DMesh3(m); c.RemoveTriangle(c.TriangleIndices().First()); return new FuzzStepResult { Mesh = c, Keeps = true }; })),
                ("clean", new FaultStep("Dirty", (m, r) => { var c = new DMesh3(m); c.RemoveTriangle(c.TriangleIndices().First()); return new FuzzStepResult { Mesh = c, Solid = true }; })),
                ("exception", new FaultStep("Throws", (m, r) => throw new InvalidOperationException("boom"))),
                ("determinism", new FaultStep("Unstable", (m, r) => new FuzzStepResult { Mesh = Moved(m, Interlocked.Increment(ref calls) * 1e-3) })),
                ("serial", new FaultStep("SerialDiffers", (m, r) => new FuzzStepResult { Mesh = Moved(m, gParallel.SerialOnThisThread ? 1e-3 : 0) })),
                ("time", new FaultStep("Slow", (m, r) => { Thread.Sleep(60); return new FuzzStepResult { Mesh = new DMesh3(m) }; })),
            };
            foreach (var (kind, step) in cases) {
                PipelineOptions o = With(step);
                if (kind == "time") o.StepSeconds = 0.02;
                PipelineFailure f = RunFault(step, o);
                Assert.True(f != null, kind + ": not found");
                Assert.Equal(kind, f.Kind);
                Assert.Equal(step.Name, f.StepName);
                Assert.Equal(1, f.StepIndex);
            }
        }

        [Fact]
        public void Skipped_StepIsNoFailure_AndIsNotCounted()
        {
            var skip = new FaultStep("Skips", (m, r) => FuzzStepResult.Skip());
            PipelineOptions o = With(skip);
            Assert.Null(PipelineFuzzer.Run(PipelineChain.Parse("sphere 4 0 | Skips 1 | Smooth 2 | Skips 3"), o));
            Assert.Equal(1, o.StepsRun);
        }

        [Fact]
        public void LargeMesh_SkipsTheStep()
        {
            var seen = new List<int>();
            var look = new FaultStep("Look", (m, r) => { seen.Add(m.TriangleCount); return new FuzzStepResult(); });
            PipelineOptions o = With(look); o.MaxTriangles = 10;
            Assert.Null(PipelineFuzzer.Run(PipelineChain.Parse("sphere 4 0 | Look 1 | Smooth 2"), o));
            Assert.Empty(seen);
            Assert.Equal(0, o.StepsRun);
        }

        [Fact]
        public void ReadOnlySteps_ContinueWithTheSameMesh()
        {
            var seen = new List<int>();
            var look = new FaultStep("Look", (m, r) => { seen.Add(m.TriangleCount); return new FuzzStepResult(); });
            PipelineOptions o = With(look); o.Determinism = false;
            Assert.Null(PipelineFuzzer.Run(PipelineChain.Parse("sphere 4 0 | Look 1 | Smooth 2 | Look 3"), o));
            Assert.Equal(seen[0], seen[seen.Count - 1]);      // (Smooth keeps the topology)
        }

        [Fact]
        public void Invariance_FindsAStepWithAnAbsoluteLength()
        {
            // a step that moves by 1 whatever the scale: a power of two scale does not give the same mesh back
            var absolute = new FaultStep("Absolute", (m, r) => { var c = new DMesh3(m); MeshTransforms.Translate(c, new Vector3d(1, 0, 0)); return new FuzzStepResult { Mesh = c }; });
            PipelineOptions o = With(absolute); o.InvarianceRate = 1; o.Determinism = false;
            int found = 0;
            for (int seed = 0; seed < 40; ++seed) {
                PipelineFailure f = PipelineFuzzer.Run(PipelineChain.Parse("sphere 4 0 | Absolute " + seed), o);
                if (f != null) { Assert.Equal("invariance", f.Kind); Assert.NotNull(f.Frame); ++found; }
            }
            Assert.True(found > 0, "no frame found it");
            // the frame of a failure is kept: the report forces it, whatever the other steps are
            int failing = Enumerable.Range(0, 40).First(sd => PipelineFuzzer.Run(PipelineChain.Parse("sphere 4 0 | Absolute " + sd), o) != null);
            var withSmooth = PipelineChain.Parse("sphere 4 0 | Smooth 1 | Absolute " + failing);
            PipelineFailure ff = PipelineFuzzer.Run(withSmooth, new PipelineOptions { Steps = o.Steps, InvarianceRate = 1, Determinism = false });
            Assert.NotNull(ff);
            string report = PipelineFuzzer.Report(withSmooth, ff, o);
            Assert.Contains("ForcedFrame", report);
            Assert.Contains("ForcedStep = \"Absolute\"", report);
            // and a step with relative lengths only passes in every frame
            var relative = new FaultStep("Relative", (m, r) => { var c = new DMesh3(m); MeshTransforms.Translate(c, new Vector3d(m.GetBounds().MaxDim, 0, 0)); return new FuzzStepResult { Mesh = c }; });
            o = With(relative); o.InvarianceRate = 1; o.Determinism = false;
            for (int seed = 0; seed < 40; ++seed) {
                PipelineFailure f = PipelineFuzzer.Run(PipelineChain.Parse("sphere 4 0 | Relative " + seed), o);
                Assert.True(f == null, f?.ToString());
            }
        }

        // ------------------------------------------------------------------ the shrinker and the report
        [Fact]
        public void Shrink_ReturnsTheMinimalChainAndInput()
        {
            // fails at the step "Big" when its input has at least 40 vertices: the other steps and the size above the threshold go
            var big = new FaultStep("Big", (m, r) => m.VertexCount >= 40 ? FuzzStepResult.Fail("too big") : new FuzzStepResult());
            PipelineOptions o = With(big); o.Determinism = false;
            var chain = PipelineChain.Parse("sphere 8 3 | Smooth 1 | Remesh 2 | Big 3 | Reduce 4 | Smooth 5");
            PipelineFailure f = PipelineFuzzer.Run(chain, o);
            Assert.NotNull(f);
            Assert.Equal(2, f.StepIndex);
            PipelineChain small = PipelineFuzzer.Shrink(chain, f, o);
            Assert.Equal("Big 3", string.Join(" | ", small.Steps.Select(s => s.ToString())));
            Assert.Equal("sphere", small.Input);
            Assert.Equal(0, small.Variant);
            // the smallest size that still has 40 vertices (the Remesh step is dropped: it was not needed)
            Assert.NotNull(PipelineFuzzer.Run(small, o));
            var (lo, _) = PipelineFuzzer.SizeRange("sphere");
            if (small.Size > lo)
                Assert.Null(PipelineFuzzer.Run(new PipelineChain(small.Input, small.Size - 1, small.Variant, small.Steps), o));
        }

        [Fact]
        public void Shrink_KeepsTheStepsTheFailureNeeds()
        {
            // "Needs" fails only after Smooth changed the mesh: the Smooth step stays, the Reduce and the second Smooth go
            var needs = new FaultStep("Needs", (m, r) => m.GetBounds().MaxDim < 1.9999 ? FuzzStepResult.Fail("shrunk") : new FuzzStepResult());
            var shrinks = new FaultStep("Shrinks", (m, r) => { var c = new DMesh3(m); MeshTransforms.Scale(c, 0.5 * Vector3d.One, Vector3d.Zero); return new FuzzStepResult { Mesh = c, Keeps = true }; });
            PipelineOptions o = With(needs, shrinks); o.Determinism = false;
            var chain = PipelineChain.Parse("sphere 5 2 | Smooth 1 | Shrinks 2 | Reduce 3 | Needs 4 | Smooth 5");
            PipelineFailure f = PipelineFuzzer.Run(chain, o);
            Assert.NotNull(f);
            PipelineChain small = PipelineFuzzer.Shrink(chain, f, o);
            Assert.Equal("Shrinks 2 | Needs 4", string.Join(" | ", small.Steps.Select(s => s.ToString())));
        }

        [Fact]
        public void Report_IsAReadyToPasteRegressionTest()
        {
            var big = new FaultStep("Big", (m, r) => FuzzStepResult.Fail("too big"));
            PipelineOptions o = With(big);
            var chain = PipelineChain.Parse("torus 8 3 | Smooth 1 | Big 2 | Smooth 3");
            PipelineFailure f = PipelineFuzzer.Run(chain, o);
            string report = PipelineFuzzer.Report(chain, f, o);
            Assert.Contains("[Fact]", report);
            Assert.Contains("PipelineChain.Parse(\"torus 6 0 | Big 2\")", report);
            Assert.Contains("PipelineFuzzer.Run(chain", report);
            Assert.Contains("step 1 (Big): status: too big", report);
            Assert.Contains("chain torus 8 3 | Smooth 1 | Big 2 | Smooth 3", report);
        }
    }
}
