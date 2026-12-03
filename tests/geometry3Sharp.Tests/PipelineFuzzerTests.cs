using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The pipeline fuzzer (#1786 part 2, Harness/PipelineFuzzer.cs): a small seeded smoke set for the PR tier, a nightly run with new seeds every night (NightlySeeds), and
    /// tests of the machinery itself with faulty steps (every kind of failure is found, the shrinker returns the minimal chain, the report is a regression test).
    /// </summary>
    public class PipelineFuzzerTests
    {
        readonly ITestOutputHelper output;
        public PipelineFuzzerTests(ITestOutputHelper output) { this.output = output; }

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

        // the chains over all step sets and every input kind (GenerateExtended: second and third sets plus the extruded 2D profile): seeds that run
        // in 1.5 s or less each here; each names the second- and third-set steps that run in its chain (not skipped), and together they run every
        // step of SecondSteps and ThirdSteps and start from the profile
        public static IEnumerable<object[]> ExtendedSmokeSeeds() => new[] {
            new object[] { 200003, "ExactBoolean,RemeshQuality,RobustRepair,SolidIoRoundTrip" },
            new object[] { 200005, "ExactBoolean,QuadRemesh,SolidIoRoundTrip" },
            new object[] { 200006, "AlphaWrap,SolidIoRoundTrip,profile" },
            new object[] { 200008, "AlphaWrap,SimilarityTransform,profile" },
            new object[] { 200011, "RemeshQuality,SolidBoolean" },
            new object[] { 200016, "CertifiedRemesh,RobustRepair" },
            new object[] { 300002, "AlphaWrap,SolidIoRoundTrip" },
            new object[] { 300004, "ExactBoolean,MiteredOffset,RemeshQuality" },
            new object[] { 300008, "ExactBoolean,SimilarityTransform,SolidBoolean" },
            new object[] { 300011, "CertifiedRemesh,SolidBoolean,SolidIoRoundTrip" }
        };

        [Theory]
        [MemberData(nameof(ExtendedSmokeSeeds))]
        public void Smoke_ExtendedChainKeepsTheContract(int seed, string mustRun)
        {
            var options = new PipelineOptions();
            PipelineChain chain = PipelineFuzzer.GenerateExtended(seed);
            AssertHolds(chain, options);
            foreach (string name in mustRun.Split(','))
                Assert.True(name == "profile" ? chain.Input == "profile" : options.StepNamesRun.Contains(name), name + " did not run in " + chain + " (ran: " + string.Join(", ", options.StepNamesRun) + ")");
        }

        [Fact]
        public void ExtendedSmokeSeeds_RunEveryExtendedSetStepAndTheProfile()
        {
            var ran = new HashSet<string>(ExtendedSmokeSeeds().SelectMany(o => ((string)o[1]).Split(',')));
            Assert.True(ran.SetEquals(PipelineFuzzer.SecondSteps.Concat(PipelineFuzzer.ThirdSteps).Select(s => s.Name).Concat(new[] { "profile" })), string.Join(", ", ran));
            foreach (object[] o in ExtendedSmokeSeeds()) {
                PipelineChain c = PipelineFuzzer.GenerateExtended((int)o[0]);
                foreach (string name in ((string)o[1]).Split(','))
                    Assert.True(name == "profile" ? c.Input == "profile" : c.Steps.Any(s => s.Name == name), name + " is not in " + c);
            }
        }

        // PR-tier smoke set of long chains (10-15 steps over AllSteps, <= 1 s each): together they execute every step of FourthSteps
        // (NearDegenerateExactBoolean, NearDegenerateSolidBoolean, FarOffset) inside multi-step pipelines
        public static IEnumerable<object[]> LongSmokeSeeds() => new[] {
            new object[] { 400002, "FarOffset,NearDegenerateSolidBoolean" },
            new object[] { 400033, "NearDegenerateExactBoolean" },
            new object[] { 400503, "FarOffset,NearDegenerateExactBoolean,NearDegenerateSolidBoolean" }
        };

        [Theory]
        [MemberData(nameof(LongSmokeSeeds))]
        public void Smoke_LongChainKeepsTheContract(int seed, string mustRun)
        {
            var options = new PipelineOptions();
            PipelineChain chain = PipelineFuzzer.GenerateLong(seed, 10, 15);
            AssertHolds(chain, options);
            Assert.True(options.StepsRun >= 6, "too few steps ran (" + options.StepsRun + "): " + chain);
            foreach (string name in mustRun.Split(','))
                Assert.True(options.StepNamesRun.Contains(name), name + " did not run in " + chain + " (ran: " + string.Join(", ", options.StepNamesRun) + ")");
        }

        [Fact]
        public void LongSmokeSeeds_RunEveryFourthSetStep()
        {
            var ran = new HashSet<string>(LongSmokeSeeds().SelectMany(o => ((string)o[1]).Split(',')));
            Assert.True(ran.SetEquals(PipelineFuzzer.FourthSteps.Select(s => s.Name)), string.Join(", ", ran));
            foreach (object[] o in LongSmokeSeeds()) {
                PipelineChain c = PipelineFuzzer.GenerateLong((int)o[0], 10, 15);
                Assert.InRange(c.Steps.Count, 10, 15);
                foreach (string name in ((string)o[1]).Split(','))
                    Assert.True(c.Steps.Any(s => s.Name == name), name + " is not in " + c);
            }
        }

        [Fact]
        public void Run_ReportsAnInputThatCannotBeBuilt()
        {
            // (a profile of two points is no polygon: the 2D mesher refuses it; the run reports it instead of throwing out of a nightly loop)
            var chain = new PipelineChain("profile", 2, 0, new[] { new PipelineStepSpec("Smooth", 1) });
            PipelineFailure f = PipelineFuzzer.Run(chain, new PipelineOptions { InvarianceRate = 0 });
            Assert.NotNull(f);
            Assert.Equal("input", f.Kind);
            Assert.Equal(-1, f.StepIndex);
        }

        // Nightly: the run is the check (hundreds of chains, the reason for the tier). Every night runs new seeds (#1786: the exit criterion is
        // "nothing new in 7 consecutive nightly runs", which a fixed range meets by design after its first night): NightlySeeds takes a base seed
        // from the UTC date (disjoint ranges for different dates), printed in the output and in a failure; the variable G3_FUZZ_NIGHTLY_BASE set
        // to that base repeats the run, and every failure keeps its seed and chain text (a failing chain is also shrunk, 2 minutes at most each),
        // which reproduce it alone. Two parts within one cap of 40 minutes (the job allows 90): 1000 chains of the first set (Generate; 0.85 s
        // on average with the repeated runs and the frames, up to 13 s with MeshOffset on a large input: about 14 minutes, at most 25), then 500
        // chains over all sets (GenerateExtended; 1.91 s on average over 200 chains with all three sets) until the 40 minutes. The fixed ranges of before (100000 to 100999, 200000 to 200499) are not
        // run any more: they find nothing new after their first night, the PR-tier smoke sets keep fixed chains as the regression check, and on a
        // slower runner they would take the cap from the new seeds. Findings so far: #1975 (Reducer with PreventSelfIntersections, seed 100422:
        // skipped above MaxTriangles); #2063 (QuadRemesher on a coarse open mesh: fixed, QuadRemeshStep.JudgeOpenCoverage)
        [Fact]
        [Trait("Category", "Nightly")]
        public void Nightly_SeedsOfTheDay()
        {
            int baseSeed = NightlySeeds.Resolve(DateTime.UtcNow, Environment.GetEnvironmentVariable(NightlySeeds.OverrideVariable));
            var (genFirst, genCount) = NightlySeeds.GenerateRange(baseSeed);
            var (extFirst, extCount) = NightlySeeds.ExtendedRange(baseSeed);
            string seeds = "nightly base seed " + baseSeed + " (Generate " + genFirst + ".." + (genFirst + genCount - 1) + ", GenerateExtended "
                + extFirst + ".." + (extFirst + extCount - 1) + "; repeat with " + NightlySeeds.OverrideVariable + "=" + baseSeed + ")";
            output.WriteLine(seeds);
            var failures = new List<string>();
            var wall = System.Diagnostics.Stopwatch.StartNew();
            int ran = 0, ranExtended = 0;
            void One(int seed, PipelineChain chain)
            {
                var options = new PipelineOptions { InvarianceRate = 0.5 };
                PipelineFailure f = PipelineFuzzer.Run(chain, options);
                if (f != null) failures.Add("seed " + seed + ": " + PipelineFuzzer.Report(chain, f, options));
            }
            for (int seed = genFirst; seed < genFirst + genCount && wall.Elapsed.TotalMinutes < 25; ++seed, ++ran)
                One(seed, PipelineFuzzer.Generate(seed));
            for (int seed = extFirst; seed < extFirst + extCount && wall.Elapsed.TotalMinutes < 40; ++seed, ++ranExtended)
                One(seed, PipelineFuzzer.GenerateExtended(seed));
            output.WriteLine(ran + " + " + ranExtended + " chains in " + wall.Elapsed);
            Assert.True(failures.Count == 0, seeds + ": " + failures.Count + " failing chains of " + (ran + ranExtended) + ":\n" + string.Join("\n", failures));
            Assert.True(ran >= 500 && ranExtended >= 200, seeds + ": only " + ran + " + " + ranExtended + " chains in " + wall.Elapsed);
        }

        // Nightly long chains (#1786): 10 to 30 steps over AllSteps (including near-degenerate Booleans with volume plausibility checks
        // and FarOffset 5712043.5). Uses NightlySeeds.LongRange(baseSeed) so every night tests new seeds within a 15-minute cap.
        // Open-issue ratchet (PipelineFuzzer.KnownFindings): #2134 (Geodesic >20 s before WindowLimit at UTM, seed 1001515) and
        // #2135 (RobustRepair >20 s on rotated/UTM open patch, seed 1001506) are logged without failing or shrinking; remove once closed.
        [Fact]
        [Trait("Category", "Nightly")]
        public void Nightly_LongChainsOfTheDay()
        {
            int baseSeed = NightlySeeds.Resolve(DateTime.UtcNow, Environment.GetEnvironmentVariable(NightlySeeds.OverrideVariable));
            var (longFirst, longCount) = NightlySeeds.LongRange(baseSeed);
            string seeds = "nightly long base seed " + baseSeed + " (GenerateLong " + longFirst + ".." + (longFirst + longCount - 1)
                + "; repeat with " + NightlySeeds.OverrideVariable + "=" + baseSeed + ")";
            output.WriteLine(seeds);
            var failures = new List<string>();
            var knownHits = new List<string>();
            var wall = System.Diagnostics.Stopwatch.StartNew();
            int ran = 0;
            for (int seed = longFirst; seed < longFirst + longCount && wall.Elapsed.TotalMinutes < 15; ++seed, ++ran) {
                PipelineChain chain = PipelineFuzzer.GenerateLong(seed);
                var options = new PipelineOptions { InvarianceRate = 0.25 };
                PipelineFailure f = PipelineFuzzer.Run(chain, options);
                if (f != null) {
                    PipelineKnownFinding known = PipelineFuzzer.MatchKnownFinding(chain, f);
                    if (known != null) {
                        string note = "known " + known.Issue + " at seed " + seed + ": " + f;
                        knownHits.Add(note);
                        output.WriteLine(note);
                    } else {
                        failures.Add("seed " + seed + ": " + PipelineFuzzer.Report(chain, f, options));
                    }
                }
            }
            output.WriteLine(ran + " long chains (10-30 steps) in " + wall.Elapsed + " (" + knownHits.Count + " known ratchet hits)");
            Assert.True(failures.Count == 0, seeds + ": " + failures.Count + " new failing long chains of " + ran + " (" + knownHits.Count + " known):\n" + string.Join("\n", failures));
            Assert.True(ran >= 30, seeds + ": only " + ran + " long chains in " + wall.Elapsed);
        }

        // the seeds of the nightly run (NightlySeeds): new ones every date, the same on one date, the override first
        [Fact]
        public void NightlySeeds_TwoDatesHaveDisjointRanges_OneDateTheSame()
        {
            var d0 = new DateTime(2026, 12, 2, 3, 15, 0, DateTimeKind.Utc);
            Assert.Equal(NightlySeeds.BaseFor(d0), NightlySeeds.BaseFor(new DateTime(2026, 12, 2, 23, 59, 59, DateTimeKind.Utc)));
            Assert.Equal(NightlySeeds.First, NightlySeeds.BaseFor(NightlySeeds.Epoch));
            int Last(int b) => NightlySeeds.LongRange(b).first + NightlySeeds.LongRange(b).count - 1;
            foreach (int days in new[] { 1, 2, 7, 365, 10000 }) {
                int a = NightlySeeds.BaseFor(d0), b = NightlySeeds.BaseFor(d0.AddDays(days));
                Assert.True(Last(a) < b, days + " days: " + a + ".." + Last(a) + " and " + b);
            }
            // within a base the three parts are disjoint and above the fixed seeds of the other tests
            int x = NightlySeeds.BaseFor(d0);
            Assert.Equal(x + NightlySeeds.GenerateCount, NightlySeeds.ExtendedRange(x).first);
            Assert.Equal(x + NightlySeeds.GenerateCount + NightlySeeds.ExtendedCount, NightlySeeds.LongRange(x).first);
            Assert.True(NightlySeeds.GenerateRange(x).first >= 1000000);
            Assert.Throws<ArgumentOutOfRangeException>(() => NightlySeeds.BaseFor(NightlySeeds.Epoch.AddDays(-1)));
        }

        [Fact]
        public void NightlySeeds_TheOverrideWins()
        {
            var d = new DateTime(2027, 3, 4, 0, 0, 0, DateTimeKind.Utc);
            Assert.Equal(1234567, NightlySeeds.Resolve(d, "1234567"));
            Assert.Equal(1234567, NightlySeeds.Resolve(d, " 1234567 "));
            Assert.Equal(NightlySeeds.BaseFor(d), NightlySeeds.Resolve(d, null));
            Assert.Equal(NightlySeeds.BaseFor(d), NightlySeeds.Resolve(d, ""));
            Assert.Throws<FormatException>(() => NightlySeeds.Resolve(d, "x"));
            Assert.Throws<ArgumentOutOfRangeException>(() => NightlySeeds.Resolve(d, "-1"));
        }

        // ------------------------------------------------------------------ the second set (#1786)
        [Fact]
        public void Generate_KeepsTheChainsOfTheFirstSet()
        {
            // the second set and the profile input come with GenerateExtended; Generate gives the chains it always gave (tests reproduce inputs from
            // its seeds, eg MeshOffsetFrameVerdictTests from 300245 and 300399, and the smoke seeds above were chosen by their chains)
            Assert.Equal("box 1 16 | Remesh 306680 | Geodesic 445546 | Reduce 11206 | Geodesic 28743 | Remesh 510022 | AutoRepair 279408", PipelineFuzzer.Generate(2).ToString());
            Assert.Equal("torus 7 41 | Smooth 5852 | IoRoundTrip 675701 | Offset 947016 | Curvature 75907 | AutoRepair 512830", PipelineFuzzer.Generate(300245).ToString());
            Assert.Equal("box 1 6 | Remesh 586114 | IoRoundTrip 935099 | Offset 734685 | AutoRepair 305932 | Reduce 632142", PipelineFuzzer.Generate(300399).ToString());
            var first = new HashSet<string>(PipelineFuzzer.Steps.Select(s => s.Name));
            for (int seed = 0; seed < 300; ++seed) {
                PipelineChain c = PipelineFuzzer.Generate(seed);
                Assert.Contains(c.Input, PipelineFuzzer.InputKinds);
                Assert.All(c.Steps, s => Assert.Contains(s.Name, first));
            }
        }

        [Fact]
        public void GenerateExtended_DrawsEveryStepAndInputKind()
        {
            var names = new HashSet<string>();
            var kinds = new HashSet<string>();
            for (int seed = 0; seed < 300; ++seed) {
                PipelineChain c = PipelineFuzzer.GenerateExtended(seed);
                Assert.Equal(c.ToString(), PipelineFuzzer.GenerateExtended(seed).ToString());
                Assert.InRange(c.Steps.Count, 3, 6);
                kinds.Add(c.Input);
                foreach (PipelineStepSpec s in c.Steps) names.Add(s.Name);
                Assert.Equal(c.ToString(), PipelineChain.Parse(c.ToString()).ToString());
            }
            Assert.True(names.SetEquals(PipelineFuzzer.ExtendedSteps.Select(s => s.Name)), string.Join(", ", names));
            Assert.True(kinds.SetEquals(PipelineFuzzer.AllInputKinds), string.Join(", ", kinds));
        }

        [Fact]
        public void GenerateLong_DrawsEveryStepAndInputKind_AndTenToThirtySteps()
        {
            var names = new HashSet<string>();
            var kinds = new HashSet<string>();
            int minSeen = int.MaxValue, maxSeen = 0;
            for (int seed = 0; seed < 200; ++seed) {
                PipelineChain c = PipelineFuzzer.GenerateLong(seed);
                Assert.Equal(c.ToString(), PipelineFuzzer.GenerateLong(seed).ToString());
                Assert.InRange(c.Steps.Count, 10, 30);
                if (c.Steps.Count < minSeen) minSeen = c.Steps.Count;
                if (c.Steps.Count > maxSeen) maxSeen = c.Steps.Count;
                kinds.Add(c.Input);
                foreach (PipelineStepSpec s in c.Steps) names.Add(s.Name);
                Assert.Equal(c.ToString(), PipelineChain.Parse(c.ToString()).ToString());
            }
            Assert.Equal(10, minSeen);
            Assert.Equal(30, maxSeen);
            Assert.True(names.SetEquals(PipelineFuzzer.AllSteps.Select(s => s.Name)), string.Join(", ", names));
            Assert.True(kinds.SetEquals(PipelineFuzzer.AllInputKinds), string.Join(", ", kinds));
        }

        [Theory]
        [InlineData(6, 0)]
        [InlineData(24, 7)]
        public void ProfileInput_IsACleanClosedSolid(int size, int variant)
        {
            // QualityMesh2 of an outline with a hole, extruded along z: a closed prism, outward
            DMesh3 m = ProfileInput.Build(size, variant);
            Assert.True(m.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(m));
            Assert.True(Invariance.Volume(m) > 0.3);
            Assert.Equal("", Invariance.Difference(m, ProfileInput.Build(size, variant)));
        }

        [Fact]
        public void QuadRemesh_JudgesTheCoverageOfAnOpenInput_Issue2063()
        {
            // #2063: on the coarse open patch the step's targets of 0.085 to 0.09 of the extent gave Success with 1 to 7 faces (0.4 to 2.8 % of
            // the area). The step judges an open input's coverage by default now, and the chains pass, also in the frame each step draws
            Assert.True(new QuadRemeshStep().JudgeOpenCoverage);
            foreach (string text in new[] { "patch 8 3 | QuadRemesh 3", "patch 8 3 | QuadRemesh 5", "patch 8 3 | QuadRemesh 7" }) {
                PipelineChain chain = PipelineChain.Parse(text);
                PipelineFailure f = PipelineFuzzer.Run(chain, new PipelineOptions { InvarianceRate = 0 });
                Assert.True(f == null, text + ": " + f);
                PipelineFailure framed = PipelineFuzzer.Run(chain, new PipelineOptions { InvarianceRate = 1 });
                Assert.True(framed == null, text + " in its frame: " + framed);
            }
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
        public void SlowSkippedOrFramedStep_FailsTimeBudget()
        {
            // A refused/skipped step that burns past StepSeconds must still report "time" (eg #2134: Geodesic returning WindowLimit after 217 s).
            // Use generous StepSeconds = 0.3 and 1 s sleep so a GC pause on the fast run never flakes the test.
            var slowSkip = new FaultStep("SlowSkip", (m, r) => { Thread.Sleep(1000); return FuzzStepResult.Skip(); });
            PipelineOptions o1 = With(slowSkip); o1.StepSeconds = 0.3;
            PipelineFailure f1 = RunFault(slowSkip, o1);
            Assert.NotNull(f1);
            Assert.Equal("time", f1.Kind);
            Assert.Equal("SlowSkip", f1.StepName);
            Assert.Contains("refused", f1.Detail);

            // A step that is fast at the origin but exceeds StepSeconds in a similarity frame must report "time" with that frame (eg #2135)
            var slowInUtm = new FaultStep("SlowInUtm", (m, r) => {
                if (m.GetBounds().Center.Length > 1000) Thread.Sleep(1000);
                return new FuzzStepResult { Mesh = new DMesh3(m), Keeps = true };
            });
            PipelineOptions o2 = With(slowInUtm);
            o2.StepSeconds = 0.3; o2.Determinism = false;
            o2.ForcedFrame = Similarity.Utm.Name; o2.ForcedStep = "SlowInUtm";
            PipelineFailure f2 = RunFault(slowInUtm, o2);
            Assert.NotNull(f2);
            Assert.Equal("time", f2.Kind);
            Assert.Equal("SlowInUtm", f2.StepName);
            Assert.Equal(Similarity.Utm.Name, f2.Frame);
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

        // ------------------------------------------------------------------ the third set (#1786)
        [Theory]
        [InlineData("box 1 0 | MiteredOffset 1")]
        [InlineData("box 1 0 | MiteredOffset 2")]
        [InlineData("patch 3 0 | MiteredOffset 1 | ExactBoolean 7")]
        [InlineData("box 1 0 | AlphaWrap 3 | ExactBoolean 5")]
        [InlineData("patch 4 1 | AlphaWrap 4 | SolidBoolean 9")]
        [InlineData("sphere 5 0 | CertifiedRemesh 2 | ExactBoolean 6")]
        public void ThirdSteps_MiteredOffset_AlphaWrap_CertifiedRemesh_KeepCleanSolidsAndFrames(string text)
        {
            // MiteredOffset (Outward & Inward on closed solid, DoubleSided closing an open patch), AlphaWrap (closed & open), CertifiedRemesh:
            // each runs with full determinism, serial-vs-parallel, and a sampled Similarity.All() frame check (InvarianceRate = 1)
            var chain = PipelineChain.Parse(text);
            var opts = new PipelineOptions { InvarianceRate = 1 };
            PipelineFailure f = PipelineFuzzer.Run(chain, opts);
            Assert.True(f == null, text + ": " + f);
            Assert.Contains(chain.Steps[0].Name, opts.StepNamesRun);
        }

        [Fact]
        public void ThirdSteps_MiteredOffset_IsBitExactAtPowerOfTwoScale()
        {
            // Explicit 2^k bit-exact invariance check for MiteredOffset in the PR tier
            var chain = PipelineChain.Parse("box 1 0 | MiteredOffset 1");
            var opts = new PipelineOptions { ForcedFrame = Similarity.Pow2Large.Name, ForcedStep = "MiteredOffset" };
            PipelineFailure f = PipelineFuzzer.Run(chain, opts);
            Assert.True(f == null, f?.ToString());
            Assert.Contains("MiteredOffset", opts.StepNamesRun);
        }

        [Fact]
        public void ThirdSteps_SolidIoRoundTrip_CoversAllFiveVariantsAndFeedsForward()
        {
            // Cover all 5 format variants (stl-bin, obj, off, ply-ascii, ply-bin) and verify a downstream step receives the deserialized mesh:
            // MarkNormals attaches vertex normals before SolidIoRoundTrip; WriteOptions.Defaults omits normals, so a read-only mutant fails CheckDeserialized.
            var markNormals = new FaultStep("MarkNormals", (m, r) => {
                var c = new DMesh3(m);
                c.EnableVertexNormals(Vector3f.AxisZ);
                return new FuzzStepResult { Mesh = c, Keeps = true };
            });
            var seenVariants = new HashSet<string>();
            for (int seed = 0; seed < 100 && seenVariants.Count < 5; ++seed) {
                var r = new Random(seed);
                int fmt = r.Next(4);
                bool binaryPly = r.Next(2) == 0;
                string variant = fmt == 0 ? "stl-bin" : fmt == 1 ? "obj" : fmt == 2 ? "off" : (binaryPly ? "ply-bin" : "ply-ascii");
                if (!seenVariants.Add(variant)) continue;

                var checkDeserialized = new FaultStep("CheckDeserialized", (m, rng) => {
                    if (m.HasVertexNormals) return FuzzStepResult.Fail(variant + ": downstream still sees pre-IO vertex normals");
                    // box 1 0 has Max.z = 0.6 which is not exact in float32: binary STL round trip must quantize it
                    if (variant == "stl-bin" && m.GetBounds().Max.z == 0.6)
                        return FuzzStepResult.Fail("stl-bin: Max.z stayed double 0.6 instead of float32");
                    return new FuzzStepResult();
                });
                var chain = PipelineChain.Parse("box 1 0 | MarkNormals 1 | SolidIoRoundTrip " + seed + " | CheckDeserialized 2 | Smooth 3");
                var opts = new PipelineOptions {
                    Steps = PipelineFuzzer.AllSteps.Concat(new[] { markNormals, checkDeserialized }).ToList(),
                    InvarianceRate = 0
                };
                PipelineFailure f = PipelineFuzzer.Run(chain, opts);
                Assert.True(f == null, variant + " (seed " + seed + "): " + f);
                Assert.Equal(new[] { "MarkNormals", "SolidIoRoundTrip", "CheckDeserialized", "Smooth" }, opts.StepNamesRun);
            }
            Assert.Equal(5, seenVariants.Count);
        }

        [Fact]
        public void ThirdSteps_SolidIoRoundTrip_GuardsContactsSmallOpenAndTinyOff()
        {
            int stlSeed = Enumerable.Range(0, 50).First(sd => new Random(sd).Next(4) == 0);
            int offSeed = Enumerable.Range(0, 50).First(sd => new Random(sd).Next(4) == 2);
            var io = new SolidIoRoundTripStep();

            // 1. Two touching closed boxes with duplicated contact vertices must skip binary STL instead of failing "closed"
            DMesh3 touch = ScenarioParts.Box(Vector3d.Zero, Vector3d.One);
            MeshEditor.Append(touch, ScenarioParts.Box(new Vector3d(1, 0, 0), new Vector3d(2, 1, 1)));
            Assert.True(touch.IsClosed());
            Assert.True(io.Run(touch, new Random(stlSeed)).Skipped);

            // 2. Small open patch with boundary edges below STLReader.WeldTolerance (1e-6f) keeps all triangles via IdenticalVertexWeld
            DMesh3 smallPatch = ScenarioInputs.HeightGridMesh(2, 1e-6, (x, y) => 0);
            FuzzStepResult rSmall = io.Run(smallPatch, new Random(stlSeed));
            Assert.False(rSmall.Skipped, "small open patch should not skip");
            Assert.Null(rSmall.Error);
            Assert.Equal(smallPatch.TriangleCount, rSmall.Mesh.TriangleCount);

            // 3. Tiny mesh below 1e-5 extent skips OFF (F15 fixed-point rounding limit)
            DMesh3 tinyBox = ScenarioParts.Box(Vector3d.Zero, new Vector3d(1e-8, 1e-8, 1e-8));
            Assert.True(io.Run(tinyBox, new Random(offSeed)).Skipped);

            // 4. Unreferenced vertex far from the mesh must not trigger a false bounds mismatch on STL (both SolidIoRoundTrip and IoRoundTrip)
            DMesh3 withUnused = ScenarioParts.Box(Vector3d.Zero, new Vector3d(1, 1, 0.6));
            withUnused.AppendVertex(new Vector3d(5, 5, 5));
            FuzzStepResult rSolidStl = io.Run(withUnused, new Random(stlSeed));
            Assert.False(rSolidStl.Skipped, "unused vertex should not skip stl-bin");
            Assert.True(rSolidStl.Error == null, rSolidStl.Error);
            Assert.Equal(withUnused.TriangleCount, rSolidStl.Mesh.TriangleCount);

            int ioStlSeed = Enumerable.Range(0, 50).First(sd => new Random(sd).Next(3) == 1);
            FuzzStepResult rLegacyStl = new IoRoundTripStep().Run(withUnused, new Random(ioStlSeed));
            Assert.False(rLegacyStl.Skipped, "unused vertex should not skip legacy stl");
            Assert.True(rLegacyStl.Error == null, rLegacyStl.Error);
        }

        [Fact]
        public void ThirdSteps_SimilarityTransform_CoversAllModesAndFeedsForward()
        {
            // Cover all 5 modes (rotation, pow2 scale, decimal scale, translation/UTM, combined), verify each changes the mesh before AlphaWrap
            DMesh3 orig = PipelineFuzzer.BuildInput(PipelineChain.Parse("box 1 0"));
            var checkMoved = new FaultStep("CheckMoved", (m, rng) =>
                Invariance.Difference(orig, m) == "" ? FuzzStepResult.Fail("SimilarityTransform left the mesh unchanged") : new FuzzStepResult());

            var seenModes = new HashSet<int>();
            for (int seed = 0; seed < 50 && seenModes.Count < 5; ++seed) {
                int mode = new Random(seed).Next(5);
                if (!seenModes.Add(mode)) continue;
                var chain = PipelineChain.Parse("box 1 0 | SimilarityTransform " + seed + " | CheckMoved 1 | AlphaWrap 11");
                var opts = new PipelineOptions {
                    Steps = PipelineFuzzer.AllSteps.Concat(new[] { checkMoved }).ToList(),
                    InvarianceRate = 0
                };
                PipelineFailure f = PipelineFuzzer.Run(chain, opts);
                Assert.True(f == null, "mode " + mode + " (seed " + seed + "): " + f);
                Assert.Equal(new[] { "SimilarityTransform", "CheckMoved", "AlphaWrap" }, opts.StepNamesRun);
            }
            Assert.Equal(5, seenModes.Count);
        }

        [Fact]
        public void Shrink_WorksWithThirdSetSteps()
        {
            // 1. Unneeded third-set steps before and after a faulty step are dropped
            var alwaysFails = new FaultStep("AlwaysFails", (m, r) => FuzzStepResult.Fail("boom"));
            var o1 = new PipelineOptions { Steps = PipelineFuzzer.AllSteps.Concat(new[] { alwaysFails }).ToList(), InvarianceRate = 0, Determinism = false };
            var chain1 = PipelineChain.Parse("box 1 0 | SimilarityTransform 1 | SolidIoRoundTrip 2 | AlwaysFails 3 | AlphaWrap 4");
            PipelineFailure f1 = PipelineFuzzer.Run(chain1, o1);
            Assert.NotNull(f1);
            PipelineChain small1 = PipelineFuzzer.Shrink(chain1, f1, o1);
            Assert.Equal("AlwaysFails 3", string.Join(" | ", small1.Steps.Select(s => s.ToString())));

            // 2. A needed third-set step (AlphaWrap closing an open patch) is kept while surrounding steps are dropped
            var failsOnClosed = new FaultStep("FailsOnClosed", (m, r) => m.IsClosed() ? FuzzStepResult.Fail("closed input") : new FuzzStepResult());
            var o2 = new PipelineOptions { Steps = PipelineFuzzer.AllSteps.Concat(new[] { failsOnClosed }).ToList(), InvarianceRate = 0, Determinism = false };
            var chain2 = PipelineChain.Parse("patch 4 2 | Smooth 1 | AlphaWrap 3 | SolidIoRoundTrip 2 | FailsOnClosed 5 | Smooth 6");
            PipelineFailure f2 = PipelineFuzzer.Run(chain2, o2);
            Assert.NotNull(f2);
            PipelineChain small2 = PipelineFuzzer.Shrink(chain2, f2, o2);
            Assert.Equal("AlphaWrap 3 | FailsOnClosed 5", string.Join(" | ", small2.Steps.Select(s => s.ToString())));
            Assert.Equal(2, small2.Size);
            Assert.Equal(0, small2.Variant);
            Assert.NotNull(PipelineFuzzer.Run(small2, o2));

            // 3. A needed SimilarityTransform (shifting the bounds center away from the origin) is kept while surrounding steps are dropped
            int shiftSeed = Enumerable.Range(0, 50).First(sd => new Random(sd).Next(5) == 3);
            var failsWhenShifted = new FaultStep("FailsWhenShifted", (m, r) => m.GetBounds().Center.Length > 5 ? FuzzStepResult.Fail("shifted") : new FuzzStepResult());
            var o3 = new PipelineOptions { Steps = PipelineFuzzer.AllSteps.Concat(new[] { failsWhenShifted }).ToList(), InvarianceRate = 0, Determinism = false };
            var chain3 = PipelineChain.Parse("box 1 0 | Smooth 1 | SimilarityTransform " + shiftSeed + " | SolidIoRoundTrip 1 | FailsWhenShifted 4 | Smooth 5");
            PipelineFailure f3 = PipelineFuzzer.Run(chain3, o3);
            Assert.NotNull(f3);
            PipelineChain small3 = PipelineFuzzer.Shrink(chain3, f3, o3);
            Assert.Equal("SimilarityTransform " + shiftSeed + " | FailsWhenShifted 4", string.Join(" | ", small3.Steps.Select(s => s.ToString())));
        }

        // ------------------------------------------------------------------ the fourth set (#1786)
        static string SubModeOf(string kind)
        {
            if (kind.StartsWith("touching-", StringComparison.Ordinal)) return "touching";
            if (kind.StartsWith("tiny-rot-", StringComparison.Ordinal)) return "tiny-rot";
            if (kind.StartsWith("sliver-", StringComparison.Ordinal)) return "sliver";
            return kind; // coplanar-tri-prism, coplanar-box, self
        }

        static readonly string[] ExpectedNearDegenerateSubModes = {
            "touching", "coplanar-tri-prism", "coplanar-box", "tiny-rot", "sliver", "self"
        };

        [Theory]
        [InlineData("NearDegenerateExactBoolean")]
        [InlineData("NearDegenerateSolidBoolean")]
        public void FourthSteps_NearDegenerateBooleans_CoverAllSixOperandSubModes(string stepName)
        {
            // Cover all 6 near-degenerate sub-modes (touching 2^-k, coplanar-tri-prism, coplanar-box, tiny-rot, sliver, self) on box 1 0,
            // requiring a non-skipped run per sub-mode so none passes vacuously via empty Difference/Intersection
            DMesh3 box = PipelineFuzzer.BuildInput(PipelineChain.Parse("box 1 0"));
            AxisAlignedBox3d boxBounds = MeshRepairMetrics.TriangleBounds(box);
            var seen = new HashSet<string>();
            for (int seed = 0; seed < 300 && seen.Count < ExpectedNearDegenerateSubModes.Length; ++seed) {
                DMesh3 tool = NearDegenerateTool.Make(box, new Random(seed), out bool isSelf, out string kind);
                string subMode = SubModeOf(kind);
                if (seen.Contains(subMode)) continue;
                Assert.True(tool != null && BooleanTool.Applies(tool), $"{subMode} ({kind}): tool not clean: {(tool == null ? "null" : MeshRobustRepair.NotCleanReason(tool))}");
                Assert.Equal(subMode == "self", isSelf);
                if (subMode == "coplanar-box") {
                    // Box3d(Center, Extent) rounds non-dyadic bounds (z = 0.6) by 1 ULP; BooleanFuzzShapes.Box must keep exact coplanarity
                    AxisAlignedBox3d tb = MeshRepairMetrics.TriangleBounds(tool);
                    bool exactFace = tb.Min.x == boxBounds.Min.x || tb.Max.x == boxBounds.Max.x || tb.Min.x == boxBounds.Max.x || tb.Max.x == boxBounds.Min.x
                        || tb.Min.y == boxBounds.Min.y || tb.Max.y == boxBounds.Max.y || tb.Min.y == boxBounds.Max.y || tb.Max.y == boxBounds.Min.y
                        || tb.Min.z == boxBounds.Min.z || tb.Max.z == boxBounds.Max.z || tb.Min.z == boxBounds.Max.z || tb.Max.z == boxBounds.Min.z;
                    Assert.True(exactFace, $"coplanar-box (seed {seed}) did not share an exact face coordinate with box 1 0: box={boxBounds}, tool={tb}");
                }

                var chain = PipelineChain.Parse("box 1 0 | " + stepName + " " + seed);
                var opts = new PipelineOptions { InvarianceRate = 0 };
                PipelineFailure f = PipelineFuzzer.Run(chain, opts);
                Assert.True(f == null, $"{stepName} {subMode} ({kind}, seed {seed}): {f}");
                if (opts.StepNamesRun.Contains(stepName)) seen.Add(subMode);
            }
            Assert.True(seen.SetEquals(ExpectedNearDegenerateSubModes), "covered: " + string.Join(", ", seen));
        }

        [Fact]
        public void FourthSteps_NearDegenerateExactBoolean_IsBitExactAtPowerOfTwoScale()
        {
            // Verify every near-degenerate sub-mode (including both coplanar-box and coplanar-tri-prism) runs non-skipped and is 2^k bit-exact
            DMesh3 box = PipelineFuzzer.BuildInput(PipelineChain.Parse("box 1 0"));
            var seen = new HashSet<string>();
            for (int seed = 0; seed < 300 && seen.Count < ExpectedNearDegenerateSubModes.Length; ++seed) {
                NearDegenerateTool.Make(box, new Random(seed), out _, out string kind);
                string subMode = SubModeOf(kind);
                if (seen.Contains(subMode)) continue;
                var chain = PipelineChain.Parse("box 1 0 | NearDegenerateExactBoolean " + seed);
                var opts = new PipelineOptions { ForcedFrame = Similarity.Pow2Large.Name, ForcedStep = "NearDegenerateExactBoolean", Determinism = false };
                PipelineFailure f = PipelineFuzzer.Run(chain, opts);
                Assert.True(f == null, $"{subMode} ({kind}, seed {seed}): {f}");
                if (opts.StepNamesRun.Contains("NearDegenerateExactBoolean")) seen.Add(subMode);
            }
            Assert.True(seen.SetEquals(ExpectedNearDegenerateSubModes), "covered: " + string.Join(", ", seen));
        }

        [Fact]
        public void FourthSteps_FarOffset_ParksAtUtm5712043_5_AndFeedsForward()
        {
            var checkFar = new FaultStep("CheckFar", (m, r) => {
                Vector3d c = MeshRepairMetrics.TriangleBounds(m).Center;
                if (Math.Abs(c.y - 5712043.5) > 5.0 || Math.Abs(c.x - 632117.25) > 5.0)
                    return FuzzStepResult.Fail("not parked at UTM offset: " + c);
                return new FuzzStepResult();
            });
            var chain = PipelineChain.Parse("box 1 0 | FarOffset 7 | CheckFar 1 | NearDegenerateExactBoolean 2 | ExactBoolean 5");
            var opts = new PipelineOptions { Steps = PipelineFuzzer.AllSteps.Concat(new[] { checkFar }).ToList(), InvarianceRate = 0 };
            PipelineFailure f = PipelineFuzzer.Run(chain, opts);
            Assert.True(f == null, f?.ToString());
            Assert.Equal(new[] { "FarOffset", "CheckFar", "NearDegenerateExactBoolean", "ExactBoolean" }, opts.StepNamesRun);
        }

        [Fact]
        public void BooleanVolumeCheck_AcceptsPlausible_AndRejectsKnownWrongVolumes()
        {
            DMesh3 a = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(2, 2, 2)); // vol = 8
            DMesh3 b = BooleanFuzzShapes.Box(new Vector3d(1, 0, 0), new Vector3d(2, 1, 1)); // vol = 1 (inside a)
            DMesh3 big = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(3, 3, 3)); // vol = 27
            DMesh3 tiny = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(0.5, 0.5, 0.5)); // vol = 0.125
            DMesh3 micro = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(1e-3, 1e-3, 1e-3)); // vol = 1e-9 (below tol)
            DMesh3 inverted = BooleanFuzzShapes.Reversed(tiny); // vol = -0.125

            // Plausible results pass
            Assert.Null(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Union, a));
            Assert.Null(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Intersection, b));
            Assert.Null(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Difference, BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(2, 2, 1.75)))); // vol = 7
            Assert.Null(BooleanVolumeCheck.Check(a, a, ExactMeshBoolean.Operations.Union, a, isSelf: true));
            Assert.Null(BooleanVolumeCheck.Check(a, a, ExactMeshBoolean.Operations.Intersection, a, isSelf: true));
            Assert.Null(BooleanVolumeCheck.Check(a, a, ExactMeshBoolean.Operations.Difference, null, isSelf: true));

            // Known-wrong results fail
            Assert.NotNull(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Union, big));      // 27 > 8 + 1
            Assert.NotNull(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Union, tiny));     // 0.125 < max(8, 1)
            Assert.NotNull(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Union, null));     // empty union
            Assert.NotNull(BooleanVolumeCheck.Check(a, a, ExactMeshBoolean.Operations.Union, big, isSelf: true));
            Assert.NotNull(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Intersection, a)); // 8 > min(8, 1)
            Assert.NotNull(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Intersection, inverted)); // < 0
            Assert.NotNull(BooleanVolumeCheck.Check(a, a, ExactMeshBoolean.Operations.Intersection, null, isSelf: true));
            Assert.NotNull(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Difference, big)); // 27 > 8
            Assert.NotNull(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Difference, tiny)); // 0.125 < 8 - 1
            Assert.NotNull(BooleanVolumeCheck.Check(a, b, ExactMeshBoolean.Operations.Difference, null)); // empty although volA > volB
            Assert.NotNull(BooleanVolumeCheck.Check(a, a, ExactMeshBoolean.Operations.Difference, tiny, isSelf: true)); // non-empty A \ A
            Assert.NotNull(BooleanVolumeCheck.Check(a, a, ExactMeshBoolean.Operations.Difference, micro, isSelf: true)); // non-empty A \ A even with volR << tol

            // EmptyExact (allowRoundingCollapse = false) rejects empty on thin slivers where SafeRounding tolerance exceeds sliver volume
            DMesh3 sliverA = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(1, 1, 2e-6)); // vol = 2e-6 < tol (~1.1e-4)
            DMesh3 sliverB = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(1, 1, 1e-6)); // vol = 1e-6
            Assert.True(Invariance.Volume(sliverA) < BooleanVolumeCheck.Tolerance(sliverA, sliverB, Invariance.Volume(sliverA), Invariance.Volume(sliverB)));
            Assert.NotNull(BooleanVolumeCheck.Check(sliverA, sliverB, ExactMeshBoolean.Operations.Union, null, allowRoundingCollapse: false));
            Assert.NotNull(BooleanVolumeCheck.Check(sliverA, sliverA, ExactMeshBoolean.Operations.Intersection, null, isSelf: true, allowRoundingCollapse: false));
            Assert.NotNull(BooleanVolumeCheck.Check(sliverA, sliverB, ExactMeshBoolean.Operations.Difference, null, allowRoundingCollapse: false));
            // EmptyAfterRounding (allowRoundingCollapse = true) allows sub-tolerance slivers to collapse
            Assert.Null(BooleanVolumeCheck.Check(sliverA, sliverB, ExactMeshBoolean.Operations.Union, null, allowRoundingCollapse: true));
            Assert.Null(BooleanVolumeCheck.Check(sliverA, sliverA, ExactMeshBoolean.Operations.Intersection, null, isSelf: true, allowRoundingCollapse: true));

            // Near-boundary checks around Tolerance at unit scale, 2^10 scale, and UTM 5712043.5
            foreach (Similarity frame in new[] { Similarity.Identity, Similarity.Pow2Large, Similarity.Utm }) {
                DMesh3 af = Invariance.Transformed(a, frame);
                DMesh3 bf = Invariance.Transformed(b, frame);
                double volA = Invariance.Volume(af), volB = Invariance.Volume(bf);
                double tol = BooleanVolumeCheck.Tolerance(af, bf, volA, volB);
                DMesh3 justInside = Invariance.Transformed(BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(2, 2, 2 * ((volA + volB + 0.5 * tol) / volA))), frame);
                DMesh3 justOutside = Invariance.Transformed(BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(2, 2, 2 * ((volA + volB + 1.5 * tol) / volA))), frame);
                Assert.True(BooleanVolumeCheck.Check(af, bf, ExactMeshBoolean.Operations.Union, justInside) == null, frame.Name + " just inside tol");
                Assert.True(BooleanVolumeCheck.Check(af, bf, ExactMeshBoolean.Operations.Union, justOutside) != null, frame.Name + " just outside tol");
            }
        }

        [Fact]
        public void Shrink_WorksWithLongChainsAndFourthSetSteps()
        {
            // 1. A 20-step chain where only the final faulty step fails shrinks to 1 step within maxRuns=4 via fast lastOnly reduction
            //    (the 1-by-1 pass alone would require 19 runs and fail to shrink within maxRuns=4)
            var alwaysFails = new FaultStep("AlwaysFails", (m, r) => FuzzStepResult.Fail("boom"));
            var o1 = new PipelineOptions { Steps = PipelineFuzzer.AllSteps.Concat(new[] { alwaysFails }).ToList(), InvarianceRate = 0, Determinism = false };
            var steps1 = Enumerable.Range(1, 18).Select(i => new PipelineStepSpec(i % 3 == 0 ? "FarOffset" : "Smooth", i)).ToList();
            steps1.Add(new PipelineStepSpec("AlwaysFails", 99));
            steps1.Add(new PipelineStepSpec("Smooth", 100));
            var chain1 = new PipelineChain("box", 1, 0, steps1);
            PipelineFailure f1 = PipelineFuzzer.Run(chain1, o1);
            Assert.NotNull(f1);
            PipelineChain small1 = PipelineFuzzer.Shrink(chain1, f1, o1, maxRuns: 4);
            Assert.Equal("AlwaysFails 99", string.Join(" | ", small1.Steps.Select(s => s.ToString())));

            // 2. A 16-step chain where the fault requires FarOffset shrinks to 2 steps within maxRuns=11 via chunk reduction
            //    (the 1-by-1 pass alone would require 15+ runs and fail to shrink to 2 steps within maxRuns=11)
            var failsAtUtm = new FaultStep("FailsAtUtm", (m, r) =>
                Math.Abs(MeshRepairMetrics.TriangleBounds(m).Center.y - 5712043.5) < 10.0 ? FuzzStepResult.Fail("at utm") : new FuzzStepResult());
            var o2 = new PipelineOptions { Steps = PipelineFuzzer.AllSteps.Concat(new[] { failsAtUtm }).ToList(), InvarianceRate = 0, Determinism = false };
            var steps2 = new List<PipelineStepSpec>();
            for (int i = 1; i <= 7; ++i) steps2.Add(new PipelineStepSpec("Smooth", i));
            steps2.Add(new PipelineStepSpec("FarOffset", 42));
            for (int i = 8; i <= 14; ++i) steps2.Add(new PipelineStepSpec("Smooth", i));
            steps2.Add(new PipelineStepSpec("FailsAtUtm", 77));
            var chain2 = new PipelineChain("box", 1, 0, steps2);
            PipelineFailure f2 = PipelineFuzzer.Run(chain2, o2);
            Assert.NotNull(f2);
            PipelineChain small2 = PipelineFuzzer.Shrink(chain2, f2, o2, maxRuns: 11);
            Assert.Equal("FarOffset 42 | FailsAtUtm 77", string.Join(" | ", small2.Steps.Select(s => s.ToString())));

            // 3. A chain where the fault requires NearDegenerateExactBoolean (increasing triangle count above 12 on box 1 0) keeps only that step + Fault
            int unionSeed = Enumerable.Range(0, 100).First(sd => {
                var r = new Random(sd);
                int mode = r.Next(NearDegenerateTool.ModeCount);
                if (mode != 1) return false;
                DMesh3 box = PipelineFuzzer.BuildInput(PipelineChain.Parse("box 1 0"));
                FuzzStepResult res = new NearDegenerateExactBooleanStep().Run(box, new Random(sd));
                return !res.Skipped && res.Error == null && res.Mesh != null && res.Mesh.TriangleCount > 12;
            });
            var failsWhenRefined = new FaultStep("FailsWhenRefined", (m, r) => m.TriangleCount > 12 ? FuzzStepResult.Fail("refined") : new FuzzStepResult());
            var o3 = new PipelineOptions { Steps = PipelineFuzzer.AllSteps.Concat(new[] { failsWhenRefined }).ToList(), InvarianceRate = 0, Determinism = false };
            var chain3 = PipelineChain.Parse("box 1 0 | Smooth 1 | Smooth 2 | NearDegenerateExactBoolean " + unionSeed + " | Smooth 3 | Smooth 4 | FailsWhenRefined 5 | Smooth 6");
            PipelineFailure f3 = PipelineFuzzer.Run(chain3, o3);
            Assert.NotNull(f3);
            PipelineChain small3 = PipelineFuzzer.Shrink(chain3, f3, o3);
            Assert.Equal("NearDegenerateExactBoolean " + unionSeed + " | FailsWhenRefined 5", string.Join(" | ", small3.Steps.Select(s => s.ToString())));
        }

        [Fact]
        public void BooleanSteps_EnforceVolumeCheck_GridTolerance_AndEmptyExact()
        {
            // Step-level mutation check: unhooking BooleanVolumeCheck from any of the four Boolean steps, or swapping
            // allowRoundingCollapse between EmptyExact and EmptyAfterRounding, must fail this test.
            DMesh3 box = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(1, 1, 0.6)); // vol = 0.6
            DMesh3 bogusHuge = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(5, 5, 5)); // vol = 125

            // 1. All four Boolean steps reject a bogus huge-volume result reported as Success / Solid
            var exactStep = new ExactBooleanStep {
                ComputeForTests = (m, t, op) => new ExactBooleanOutcome { Ok = true, Status = ExactMeshBoolean.BooleanStatus.Success, Result = bogusHuge, RoundingClean = true }
            };
            var solidStep = new SolidBooleanStep {
                ComputeForTests = (m, t, op) => new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.Solid, Result = bogusHuge }
            };
            var nearExactStep = new NearDegenerateExactBooleanStep {
                ComputeForTests = (m, t, op) => new ExactBooleanOutcome { Ok = true, Status = ExactMeshBoolean.BooleanStatus.Success, Result = bogusHuge, RoundingClean = true }
            };
            var nearSolidStep = new NearDegenerateSolidBooleanStep {
                ComputeForTests = (m, t, op) => new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.Solid, Result = bogusHuge }
            };
            foreach (PipelineStep st in new PipelineStep[] { exactStep, solidStep, nearExactStep, nearSolidStep }) {
                FuzzStepResult r = st.Run(box, new Random(1));
                Assert.False(r.Skipped, st.Name + " should not skip on box");
                Assert.True(r.Error != null, st.Name + " accepted a bogus 125x volume without failing");
            }

            // 2. Both SolidBoolean steps reject EmptyExact on a thin sliver for Union, but accept EmptyAfterRounding on the same sliver
            DMesh3 sliver = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(1, 1, 1e-6)); // vol = 1e-6 << SafeRounding tol
            int unionSeedPlain = Enumerable.Range(0, 50).First(sd => {
                var r = new Random(sd);
                BooleanTool.Make(sliver, r);
                return BooleanTool.Operation(r) == ExactMeshBoolean.Operations.Union;
            });
            int unionSeedNear = Enumerable.Range(0, 100).First(sd => {
                var r = new Random(sd);
                DMesh3 t = NearDegenerateTool.Make(sliver, r, out _, out _);
                return t != null && BooleanTool.Applies(t) && BooleanTool.Operation(r) == ExactMeshBoolean.Operations.Union;
            });
            foreach (var (step, seed) in new (PipelineStep, int)[] {
                (new SolidBooleanStep {
                    ComputeForTests = (m, t, op) => new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.EmptyExact }
                }, unionSeedPlain),
                (new NearDegenerateSolidBooleanStep {
                    ComputeForTests = (m, t, op) => new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.EmptyExact }
                }, unionSeedNear)
            }) {
                FuzzStepResult r = step.Run(sliver, new Random(seed));
                Assert.True(r.Error != null, step.Name + " must reject EmptyExact on positive-volume Union sliver");
            }
            int selfUnionSeed = Enumerable.Range(0, 200).First(sd => {
                var r = new Random(sd);
                DMesh3 t = NearDegenerateTool.Make(sliver, r, out bool isSelf, out _);
                return isSelf && t != null && BooleanTool.Applies(t) && BooleanTool.Operation(r) == ExactMeshBoolean.Operations.Union;
            });
            var roundedNearStep = new NearDegenerateSolidBooleanStep {
                ComputeForTests = (m, t, op) => new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.EmptyAfterRounding }
            };
            FuzzStepResult rRoundedNear = roundedNearStep.Run(sliver, new Random(selfUnionSeed));
            Assert.True(rRoundedNear.Skipped && rRoundedNear.Error == null, "NearDegenerateSolidBoolean must allow EmptyAfterRounding on sub-tolerance self-Union sliver: " + rRoundedNear.Error);

            // Direct SolidBooleanStep EmptyAfterRounding vs EmptyExact check via BooleanStepContract.EvaluateSolid
            DMesh3 sliver2 = BooleanFuzzShapes.Box(Vector3d.Zero, new Vector3d(1, 1, 1e-6));
            FuzzStepResult exactEmpty = BooleanStepContract.EvaluateSolid(sliver, sliver2, ExactMeshBoolean.Operations.Union,
                new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.EmptyExact });
            FuzzStepResult roundedEmpty = BooleanStepContract.EvaluateSolid(sliver, sliver2, ExactMeshBoolean.Operations.Union,
                new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.EmptyAfterRounding });
            Assert.NotNull(exactEmpty.Error);
            Assert.True(roundedEmpty.Skipped && roundedEmpty.Error == null, roundedEmpty.Error);

            // 3. Grid-retry tolerance: scale 1e-3 at UTM 5712043.5 has diag ~ 3.5e-3, while Grid cell is 2^12 ulp ~ 3.8e-6 (~100x larger than 1e-5*diag)
            DMesh3 smallUtmA = BooleanFuzzShapes.Box(FarOffsetStep.UtmOffset, FarOffsetStep.UtmOffset + new Vector3d(2e-3, 2e-3, 2e-3));
            DMesh3 smallUtmB = BooleanFuzzShapes.Box(FarOffsetStep.UtmOffset, FarOffsetStep.UtmOffset + new Vector3d(1e-3, 1e-3, 1e-3));
            double gridCell = Math.Pow(2.0, -18); // ~3.81e-6 (2^12 * ulp(5.7e6))
            // Declined/failed Grid retry leaves a Grid step in Report.Route with InputSnappedVertices == 0 -> GridSnapCell must return 0
            var declinedGridReport = new SolidBooleanReport {
                InputSnappedVertices = 0,
                Route = new List<SolidBooleanRouteStep> { new SolidBooleanRouteStep { Name = "Grid", Grid = gridCell } }
            };
            Assert.Equal(0.0, BooleanStepContract.GridSnapCell(declinedGridReport));
            var reportWithGrid = new SolidBooleanReport {
                InputSnappedVertices = 8,
                Route = new List<SolidBooleanRouteStep> { new SolidBooleanRouteStep { Name = "Grid", Grid = gridCell } }
            };
            double snappedCell = BooleanStepContract.GridSnapCell(reportWithGrid);
            Assert.Equal(gridCell, snappedCell);
            // Perturb result by +2.0 * gridCell on one face: outside plain 1e-5*diag tolerance, inside Grid-retry tolerance
            DMesh3 snappedResult = BooleanFuzzShapes.Box(FarOffsetStep.UtmOffset, FarOffsetStep.UtmOffset + new Vector3d(2e-3, 2e-3, 2e-3 + 2.0 * gridCell));
            // Also build a bogus result well outside Tolerance(..., gridCell) so disabling bounds when gridCell > 0 fails
            double tolWithGrid = BooleanVolumeCheck.Tolerance(smallUtmA, smallUtmB, Invariance.Volume(smallUtmA), Invariance.Volume(smallUtmB), snappedCell);
            double dzTooBig = (tolWithGrid * 1.5) / (2e-3 * 2e-3);
            DMesh3 tooBigSnappedResult = BooleanFuzzShapes.Box(FarOffsetStep.UtmOffset, FarOffsetStep.UtmOffset + new Vector3d(2e-3, 2e-3, 2e-3 + dzTooBig));
            // Exercise EvaluateSolid directly so unhooking gridCell: o.GridCell fails
            FuzzStepResult rNoGrid = BooleanStepContract.EvaluateSolid(smallUtmA, smallUtmB, ExactMeshBoolean.Operations.Difference,
                new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.Solid, GridCell = 0, Result = snappedResult });
            FuzzStepResult rWithGrid = BooleanStepContract.EvaluateSolid(smallUtmA, smallUtmB, ExactMeshBoolean.Operations.Difference,
                new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.Solid, GridCell = snappedCell, Result = snappedResult });
            FuzzStepResult rTooBigWithGrid = BooleanStepContract.EvaluateSolid(smallUtmA, smallUtmB, ExactMeshBoolean.Operations.Difference,
                new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.Solid, GridCell = snappedCell, Result = tooBigSnappedResult });
            Assert.NotNull(rNoGrid.Error);
            Assert.Null(rWithGrid.Error);
            Assert.NotNull(rTooBigWithGrid.Error);

            // 4. Penetrating inward coplanar-tri-prism sets mustIntersect and rejects EmptyExact on Intersection
            int inwardPrismIntersectSeed = Enumerable.Range(0, 500).First(sd => {
                var r = new Random(sd);
                DMesh3 t = NearDegenerateTool.Make(box, r, out bool isSelf, out bool mustIntersect, out string kind);
                return !isSelf && mustIntersect && kind == "coplanar-tri-prism" && t != null && BooleanTool.Applies(t)
                    && BooleanTool.Operation(r) == ExactMeshBoolean.Operations.Intersection;
            });
            var emptyIntersectStep = new NearDegenerateSolidBooleanStep {
                ComputeForTests = (m, t, op) => new SolidBooleanOutcome { Ok = true, Status = SolidBooleanPipeline.PipelineStatus.Success, ResultKind = SolidBooleanResultKind.EmptyExact }
            };
            FuzzStepResult rPenetrate = emptyIntersectStep.Run(box, new Random(inwardPrismIntersectSeed));
            Assert.NotNull(rPenetrate.Error);
        }

        [Fact]
        public void NearDegenerateTool_LabelsRoundedCoplanarGapAtUtm()
        {
            DMesh3 utmBox = BooleanFuzzShapes.Box(FarOffsetStep.UtmOffset, FarOffsetStep.UtmOffset + new Vector3d(1, 1, 0.6));
            // At UTM ~5.7e6, ulp is 2^-30: touching-2^-k with k >= 32 rounds away and must be labelled -rounded-coplanar
            bool sawRounded = false;
            for (int seed = 0; seed < 300 && !sawRounded; ++seed) {
                NearDegenerateTool.Make(utmBox, new Random(seed), out _, out string kind);
                if (kind.EndsWith("-rounded-coplanar", StringComparison.Ordinal)) sawRounded = true;
            }
            Assert.True(sawRounded, "expected a touching-2^-k gap below ulp(5.7e6) to be labelled -rounded-coplanar");
        }

        [Fact]
        public void KnownFindingsRatchet_Matches2134And2135_AndRejectsNewFailures()
        {
            // Find representative SimilarityTransform seeds: pure scale (neither rotates nor far-shifts), pure rotation, and UTM far shift
            int pureScaleSeed = Enumerable.Range(0, 100).First(sd => {
                SimilarityTransformStep.ClassifySeed(sd, out bool rot, out bool far);
                return !rot && !far;
            });
            int pureRotSeed = Enumerable.Range(0, 100).First(sd => {
                SimilarityTransformStep.ClassifySeed(sd, out bool rot, out bool far);
                return rot && !far;
            });
            int farSimSeed = Enumerable.Range(0, 100).First(sd => {
                SimilarityTransformStep.ClassifySeed(sd, out bool rot, out bool far);
                return far;
            });

            var utmGeodesicChain = PipelineChain.Parse("box 1 0 | FarOffset 1 | Geodesic 2");
            var farSimGeodesicChain = PipelineChain.Parse("box 1 0 | SimilarityTransform " + farSimSeed + " | Geodesic 2");
            var rotOnlyGeodesicChain = PipelineChain.Parse("box 1 0 | SimilarityTransform " + pureRotSeed + " | Geodesic 2");
            var scaleOnlyGeodesicChain = PipelineChain.Parse("box 1 0 | SimilarityTransform " + pureScaleSeed + " | Geodesic 2");
            var farAfterGeodesicChain = PipelineChain.Parse("box 1 0 | Geodesic 2 | FarOffset 1");
            var originGeodesicChain = PipelineChain.Parse("box 1 0 | Offset 1 | Geodesic 2");
            var rotRepairChain = PipelineChain.Parse("patch 6 43 | SimilarityTransform " + pureRotSeed + " | RobustRepair 2");
            var scaleOnlyRepairChain = PipelineChain.Parse("patch 6 43 | SimilarityTransform " + pureScaleSeed + " | RobustRepair 2");
            var originRepairChain = PipelineChain.Parse("patch 6 43 | Remesh 1 | RobustRepair 2");

            // Matches #2134 (Geodesic slow refused at UTM/far) and #2135 (RobustRepair slow on rotated/UTM)
            Assert.Equal("#2134", PipelineFuzzer.MatchKnownFinding(utmGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "Geodesic", Detail = "217.1 s on 8644 triangles (budget 20 s) (refused)"
            })?.Issue);
            Assert.Equal("#2134", PipelineFuzzer.MatchKnownFinding(farSimGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "Geodesic", Detail = "35.0 s on 8644 triangles (budget 20 s) (refused)"
            })?.Issue);
            Assert.Equal("#2134", PipelineFuzzer.MatchKnownFinding(originGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "Geodesic", Frame = "utm", Detail = "40.0 s on 8644 triangles (budget 20 s) (refused)"
            })?.Issue);
            Assert.Equal("#2135", PipelineFuzzer.MatchKnownFinding(rotRepairChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "RobustRepair", Detail = "21.1 s on 514 triangles (budget 20 s)"
            })?.Issue);
            Assert.Equal("#2135", PipelineFuzzer.MatchKnownFinding(originRepairChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "RobustRepair", Frame = "rotated", Detail = "21.1 s on 514 triangles (budget 20 s)"
            })?.Issue);

            // Must NOT swallow new findings: FarOffset AFTER failing step, pure-scale SimilarityTransform, pure-rotation Geodesic,
            // origin-only timeouts, non-refused Geodesic timeouts, non-time kinds, or other steps
            Assert.Null(PipelineFuzzer.MatchKnownFinding(farAfterGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 0, StepName = "Geodesic", Detail = "25.0 s on 8644 triangles (budget 20 s) (refused)"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(rotOnlyGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "Geodesic", Detail = "25.0 s on 8644 triangles (budget 20 s) (refused)"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(originGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "Geodesic", Frame = "rotated", Detail = "25.0 s on 8644 triangles (budget 20 s) (refused)"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(scaleOnlyGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "Geodesic", Detail = "25.0 s on 8644 triangles (budget 20 s) (refused)"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(scaleOnlyRepairChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "RobustRepair", Detail = "25.0 s on 514 triangles (budget 20 s)"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(originGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "Geodesic", Detail = "25.0 s on 8644 triangles (budget 20 s) (refused)"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(utmGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "Geodesic", Detail = "25.0 s on 8644 triangles (budget 20 s)"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(utmGeodesicChain, new PipelineFailure {
                Kind = "status", StepIndex = 1, StepName = "Geodesic", Detail = "distance below straight"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(originRepairChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "RobustRepair", Detail = "25.0 s on 514 triangles (budget 20 s)"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(rotRepairChain, new PipelineFailure {
                Kind = "clean", StepIndex = 1, StepName = "RobustRepair", Detail = "clean:self-intersections"
            }));
            Assert.Null(PipelineFuzzer.MatchKnownFinding(utmGeodesicChain, new PipelineFailure {
                Kind = "time", StepIndex = 1, StepName = "ExactBoolean", Detail = "25.0 s on 500 triangles (budget 20 s) (refused)"
            }));
        }
    }
}
