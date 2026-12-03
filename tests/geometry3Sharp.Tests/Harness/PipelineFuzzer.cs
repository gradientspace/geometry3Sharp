using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using g3;
using gs;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Pipeline fuzzer of the stabilisation phase (#1786, part 2): a seeded generator composes chains of 3 to 6 steps (a real
    /// operation each) on a procedural input and checks the contract of #1786 after every step:
    ///   - the status the step documents (an unexpected one is a failure; a documented refusal makes the step a no-op, see FuzzStepResult.Skipped),
    ///   - finite coordinates, a non-empty result,
    ///   - closed in, closed out where the step promises it (Keeps), and MeshRobustRepair.NotCleanReason == "" where it promises a solid (Solid;
    ///     NotCleanReason is used as a checker only),
    ///   - determinism: a second run of the step on a copy of its input gives the same mesh (bit for bit, or as a set of triangles where
    ///     the step's ids follow a thread schedule), and a run with the library's loops serial equals the parallel one,
    ///   - Similarity.All() invariance on a sampled subset of the steps: the step on the transformed input, with the same relative parameters,
    ///     keeps the contract in that frame, and for scaling by a power of two gives the same mesh bit for bit,
    ///   - a time budget per step (a library operation above 20 s on one input is a potential defect, CLAUDE.md "Test time").
    /// A failing chain is shrunk to a minimal chain and input (PipelineFuzzer.Shrink) and printed as a ready-to-paste regression test
    /// (PipelineFuzzer.RegressionTest).
    ///
    /// A step has only relative parameters (fractions of the extent of its input) drawn from its own seed, so a chain is a short text:
    /// "sphere 8 4 | Remesh 17 | Offset 5 | Reduce 99", and the same text gives the same run. Extending: derive a PipelineStep (Name,
    /// Run) and add an instance to PipelineFuzzer.SecondSteps (or a later set), not to Steps: Generate maps a seed to its chain by the index into
    /// Steps, and tests reproduce inputs from those seeds. GenerateExtended draws from ExtendedSteps (sets 1-3) and all input kinds;
    /// GenerateLong draws 10 to 30 steps from AllSteps (sets 1-4) and all input kinds.
    /// </summary>
    public sealed class PipelineStepSpec
    {
        public string Name;
        public int Seed;
        public PipelineStepSpec(string name, int seed) { Name = name; Seed = seed; }
        public override string ToString() => Name + " " + Seed;
    }

    /// <summary> an input kind with its two integers (Size: resolution; Variant: shape parameter) and the steps: a chain, as text </summary>
    public sealed class PipelineChain
    {
        public string Input;
        public int Size, Variant;
        public List<PipelineStepSpec> Steps = new List<PipelineStepSpec>();

        public PipelineChain(string input, int size, int variant, IEnumerable<PipelineStepSpec> steps)
        {
            Input = input; Size = size; Variant = variant; Steps = steps.ToList();
        }

        public override string ToString() => Input + " " + Size + " " + Variant + (Steps.Count == 0 ? "" : " | " + string.Join(" | ", Steps));

        public static PipelineChain Parse(string text)
        {
            string[] parts = text.Split('|').Select(p => p.Trim()).ToArray();
            string[] head = parts[0].Split(' ');
            var steps = new List<PipelineStepSpec>();
            for (int i = 1; i < parts.Length; ++i) {
                string[] p = parts[i].Split(' ');
                steps.Add(new PipelineStepSpec(p[0], int.Parse(p[1])));
            }
            return new PipelineChain(head[0], int.Parse(head[1]), int.Parse(head[2]), steps);
        }
    }

    public sealed class PipelineFailure
    {
        /// <summary> input (the input could not be built; StepIndex -1), exception, status, finite, empty, closed, clean, determinism, serial, invariance, time </summary>
        public string Kind;
        public int StepIndex;
        public string StepName;
        public string Detail;
        /// <summary> the Similarity of an invariance failure, else null </summary>
        public string Frame;
        public override string ToString() => $"step {StepIndex} ({StepName}): {Kind}" + (Frame != null ? " in frame '" + Frame + "'" : "") + ": " + Detail;
    }

    public sealed class PipelineOptions
    {
        /// <summary> per step; a step above it is a failure of kind "time" </summary>
        public double StepSeconds = 20;
        /// <summary>
        /// a step is skipped on a mesh with more triangles (default 30000): a chain cannot be stopped inside a step, and one step on a huge input
        /// (MeshOffset of a small distance makes 70000 triangles, a Reducer with PreventSelfIntersections took 12 minutes on them) would stall the whole run;
        /// a time failure is reported on the sizes below it, the larger ones are for a benchmark of their own
        /// </summary>
        public int MaxTriangles = 30000;
        /// <summary>
        /// run the step named ForcedStep in this frame of Similarity.All() (by name), whatever InvarianceRate and the step's index say: the
        /// shrinker and the printed regression test use it, as the frame sampled for a chain depends on its steps
        /// </summary>
        public string ForcedFrame, ForcedStep;
        /// <summary> the chance that a step is also run in a frame of Similarity.All() (0 = never, 1 = every step) </summary>
        public double InvarianceRate = 0.25;
        public bool Determinism = true;
        /// <summary> the steps a chain's names refer to; null: PipelineFuzzer.AllSteps (a test of the machinery gives its own, with faulty steps) </summary>
        public List<PipelineStep> Steps;
        /// <summary> filled by Run: the chain's steps that ran (not skipped) and the seconds they took </summary>
        public int StepsRun;
        /// <summary> filled by Run: the names of the steps that ran (not skipped) in the chain's own run, in order </summary>
        public List<string> StepNamesRun = new List<string>();
        public double Seconds;
        public static PipelineOptions Default => new PipelineOptions();
    }

    /// <summary> what a step returns: the next mesh and what it promises, or a refusal/no-op, or an error found inside the step </summary>
    public sealed class FuzzStepResult
    {
        /// <summary> the mesh the chain continues with (null: the input stays, a read-only step) </summary>
        public DMesh3 Mesh;
        /// <summary> a contract violation found inside the step (an unexpected status, a value out of its range) </summary>
        public string Error;
        /// <summary> the step did not apply (a documented refusal or a precondition that the mesh does not meet): not a failure </summary>
        public bool Skipped;
        /// <summary> closed in, closed out </summary>
        public bool Keeps;
        /// <summary> the result is a solid: MeshRobustRepair.NotCleanReason == "" </summary>
        public bool Solid;
        /// <summary> the step's ids follow a thread schedule: determinism is compared as sets of triangles </summary>
        public bool UnorderedIds;
        public static FuzzStepResult Skip() => new FuzzStepResult { Skipped = true };
        public static FuzzStepResult Fail(string error) => new FuzzStepResult { Error = error };
    }

    /// <summary> a step of the fuzzer; Run gets a mesh it may keep (a private copy) and a generator seeded from the step's seed </summary>
    public abstract class PipelineStep
    {
        public abstract string Name { get; }
        public abstract FuzzStepResult Run(DMesh3 mesh, Random rng);
        /// <summary>
        /// false: the step is not run in the frames of the invariance check (the I/O round trip stores floats: at the coordinates of a UTM frame it
        /// loses the mesh by design, and it checks the formats, not the geometry). Read-only steps are run in a frame for their contract only:
        /// the harness compares no values of them (a documented gap: eg the curvature at 2^k scales).
        /// </summary>
        public virtual bool RunsInFrames => true;

        protected static double Extent(DMesh3 m) => m.GetBounds().MaxDim;
        protected static bool IsClosedMesh(DMesh3 m) => m.TriangleCount > 0 && m.IsClosed();
    }

    public static class PipelineFuzzer
    {
        // ------------------------------------------------------------------ inputs
        public static readonly string[] InputKinds = { "sphere", "torus", "cylinder", "box", "patch" };
        /// <summary>
        /// the input kinds of GenerateExtended: InputKinds and "profile" (a 2D outline with a hole, QualityMesh2, extruded: ProfileInput). Generate keeps
        /// InputKinds, so a seed of the first set gives the chain it always gave (tests reproduce inputs from such seeds, eg MeshOffsetFrameVerdictTests)
        /// </summary>
        public static readonly string[] AllInputKinds = { "sphere", "torus", "cylinder", "box", "patch", "profile" };

        /// <summary> the smallest and the largest Size of an input kind (a chain's Size is within them; the shrinker goes down to the first) </summary>
        public static (int min, int max) SizeRange(string kind)
        {
            switch (kind) {
                case "sphere": return (3, 9);
                case "torus": return (6, 10);
                case "cylinder": return (3, 24);
                case "box": return (1, 1);
                case "profile": return (6, 24);
                default: return (2, 16);
            }
        }

        public static DMesh3 BuildInput(PipelineChain c)
        {
            switch (c.Input) {
                case "sphere": return ScenarioInputs.BumpySphere(c.Size, 0.02 * (c.Variant % 5));
                case "torus": {
                    var t = new ScenarioInputs.TorusImplicit { R = 1, r = 0.25 + 0.05 * (c.Variant % 4) };
                    return ScenarioInputs.ContouredTorus(t, 2.6 / c.Size);
                }
                case "cylinder": return ScenarioParts.Cylinder(0, 0, 0, 1 + 0.5 * (c.Variant % 3), 0.5, c.Size);
                case "box": return ScenarioParts.Box(new Vector3d(0, 0, 0), new Vector3d(1, 1 + 0.5 * (c.Variant % 3), 0.6));
                case "profile": return ProfileInput.Build(c.Size, c.Variant);
                default: return ScenarioInputs.HeightGridMesh(c.Size, 1, (x, y) => 0.15 * Math.Sin(3 * x + c.Variant) * Math.Cos(2 * y));
            }
        }

        // ------------------------------------------------------------------ steps (the extensible list)
        /// <summary> the first set (the chains of Generate: a seed of it gives the chain it always gave) </summary>
        public static readonly List<PipelineStep> Steps = new List<PipelineStep> {
            new RemeshStep(), new ReduceStep(), new OffsetStep(), new AutoRepairStep(), new SmoothStep(),
            new IoRoundTripStep(), new GeodesicStep(), new CurvatureStep(),
        };

        /// <summary> the second set (#1786: the Booleans, MeshRobustRepair, QuadRemesher with its CrossField, RemeshQualityPass; PipelineFuzzerSteps2) </summary>
        public static readonly List<PipelineStep> SecondSteps = new List<PipelineStep> {
            new ExactBooleanStep(), new SolidBooleanStep(), new RobustRepairStep(), new QuadRemeshStep(), new RemeshQualityStep(),
        };

        /// <summary> the third set (#1786: MeshMiteredOffset, MeshAlphaWrap, CertifiedRemesher, solid-feeding I/O round trip, similarity transform; PipelineFuzzerSteps3) </summary>
        public static readonly List<PipelineStep> ThirdSteps = new List<PipelineStep> {
            new MiteredOffsetStep(), new AlphaWrapStep(), new CertifiedRemeshStep(), new SolidIoRoundTripStep(), new SimilarityTransformStep(),
        };

        /// <summary> sets 1-3: the chains of GenerateExtended (kept stable so existing GenerateExtended seeds keep their chains) </summary>
        public static readonly List<PipelineStep> ExtendedSteps = Steps.Concat(SecondSteps).Concat(ThirdSteps).ToList();

        /// <summary> the fourth set (#1786: near-degenerate Booleans with volume checks, and UTM far offset 5712043.5; PipelineFuzzerSteps4) </summary>
        public static readonly List<PipelineStep> FourthSteps = new List<PipelineStep> {
            new NearDegenerateExactBooleanStep(), new NearDegenerateSolidBooleanStep(), new FarOffsetStep(),
        };

        /// <summary> all sets (1-4): the chains of GenerateLong, and the steps a chain's names are looked up in </summary>
        public static readonly List<PipelineStep> AllSteps = ExtendedSteps.Concat(FourthSteps).ToList();

        public static PipelineStep FindStep(string name, IList<PipelineStep> steps = null)
        {
            PipelineStep s = (steps ?? AllSteps).FirstOrDefault(x => x.Name == name);
            if (s == null) throw new ArgumentException("no step " + name);
            return s;
        }

        /// <summary> a seeded chain of 3 to 6 steps on a seeded input: the same seed gives the same chain </summary>
        public static PipelineChain Generate(int seed, int minSteps = 3, int maxSteps = 6, IList<PipelineStep> steps = null, string[] kinds = null)
        {
            IList<PipelineStep> pool = steps ?? Steps;
            kinds = kinds ?? InputKinds;
            var rng = new Random(seed);
            string kind = kinds[rng.Next(kinds.Length)];
            var (lo, hi) = SizeRange(kind);
            int size = lo + rng.Next(hi - lo + 1), variant = rng.Next(100);
            int n = minSteps + rng.Next(maxSteps - minSteps + 1);
            var specs = new List<PipelineStepSpec>();
            for (int i = 0; i < n; ++i)
                specs.Add(new PipelineStepSpec(pool[rng.Next(pool.Count)].Name, rng.Next(1000000)));
            return new PipelineChain(kind, size, variant, specs);
        }

        /// <summary> a seeded chain of 3 to 6 steps over ExtendedSteps (sets 1-3) and every input kind (AllInputKinds) </summary>
        public static PipelineChain GenerateExtended(int seed, int minSteps = 3, int maxSteps = 6) =>
            Generate(seed, minSteps, maxSteps, ExtendedSteps, AllInputKinds);

        /// <summary> a seeded long chain of 10 to 30 steps over all step sets (AllSteps, sets 1-4) and every input kind (AllInputKinds) </summary>
        public static PipelineChain GenerateLong(int seed, int minSteps = 10, int maxSteps = 30) =>
            Generate(seed, minSteps, maxSteps, AllSteps, AllInputKinds);

        // ------------------------------------------------------------------ running
        /// <summary> runs the chain and checks the contract after every step; null if it holds </summary>
        public static PipelineFailure Run(PipelineChain chain, PipelineOptions options = null)
        {
            options = options ?? PipelineOptions.Default;
            options.StepsRun = 0; options.Seconds = 0; options.StepNamesRun = new List<string>();
            DMesh3 mesh;
            try {
                mesh = BuildInput(chain);
            } catch (Exception e) {
                // (an input that cannot be built, eg a 2D mesher failure of the profile: a failure of the chain, not of the loop that runs it)
                return new PipelineFailure { Kind = "input", StepIndex = -1, StepName = chain.Input, Detail = e.GetType().Name + ": " + e.Message };
            }
            string[] frameNames = Similarity.All().Select(s => s.Name).ToArray();
            var total = Stopwatch.StartNew();
            for (int i = 0; i < chain.Steps.Count; ++i) {
                PipelineStepSpec spec = chain.Steps[i];
                PipelineFailure f = null;
                try {
                    PipelineStep step = FindStep(spec.Name, options.Steps);
                    f = CheckStep(chain, i, step, spec, ref mesh, options, frameNames);
                } catch (Exception e) {
                    f = new PipelineFailure { Kind = "exception", StepIndex = i, StepName = spec.Name, Detail = e.GetType().Name + ": " + e.Message };
                }
                if (f != null) { options.Seconds = total.Elapsed.TotalSeconds; return f; }
            }
            options.Seconds = total.Elapsed.TotalSeconds;
            return null;
        }

        static PipelineFailure Fail(string kind, int i, PipelineStep step, string detail, string frame = null) =>
            new PipelineFailure { Kind = kind, StepIndex = i, StepName = step.Name, Detail = detail, Frame = frame };

        // the contract of a result against its input
        static string ContractError(DMesh3 input, FuzzStepResult r, DMesh3 output)
        {
            if (output == null || output.TriangleCount == 0) return "empty";
            if (!Invariance.AllFinite(output)) return "finite";
            if (r.Keeps && IsClosedInput(input) && !output.IsClosed()) return "closed";
            if (r.Solid && MeshRobustRepair.NotCleanReason(output) != "") return "clean:" + MeshRobustRepair.NotCleanReason(output);
            return null;
        }

        static bool IsClosedInput(DMesh3 m) => m.TriangleCount > 0 && m.IsClosed();

        static FuzzStepResult RunStep(PipelineStep step, DMesh3 input, int seed, bool serial)
        {
            var copy = new DMesh3(input);
            return serial ? ScenarioParts.Serial(() => step.Run(copy, new Random(seed))) : step.Run(copy, new Random(seed));
        }

        static PipelineFailure CheckStep(PipelineChain chain, int i, PipelineStep step, PipelineStepSpec spec, ref DMesh3 mesh, PipelineOptions options, string[] frameNames)
        {
            if (mesh.TriangleCount > options.MaxTriangles) return null;
            var timer = Stopwatch.StartNew();
            FuzzStepResult r = RunStep(step, mesh, spec.Seed, false);
            double seconds = timer.Elapsed.TotalSeconds;
            if (r.Error != null) return Fail("status", i, step, r.Error);
            if (seconds > options.StepSeconds) return Fail("time", i, step, seconds.ToString("F1") + " s on " + mesh.TriangleCount + " triangles (budget " + options.StepSeconds + " s)" + (r.Skipped ? " (refused)" : ""));
            if (r.Skipped) return null;
            ++options.StepsRun;
            options.StepNamesRun.Add(step.Name);
            if (r.Mesh != null) {
                string err = ContractError(mesh, r, r.Mesh);
                if (err != null) return Fail(err.Split(':')[0], i, step, err);
            }
            if (options.Determinism && r.Mesh != null) {
                // the same run again (a repeated run equals the first), then with the loops serial on this thread (equal to the parallel run)
                foreach (bool serial in new[] { false, true }) {
                    FuzzStepResult r2 = RunStep(step, mesh, spec.Seed, serial);
                    string d = r2.Mesh == null ? "no result in the second run" : (r.UnorderedIds ? Invariance.GeometricDifference(r.Mesh, r2.Mesh) : Invariance.Difference(r.Mesh, r2.Mesh));
                    if (d != "") return Fail(serial ? "serial" : "determinism", i, step, d);
                }
            }
            // (the frame is drawn from the step's own seed: dropping other steps from the chain does not change it)
            var rng = new Random(spec.Seed ^ 0x2545F491);
            string frame = null;
            if (options.ForcedFrame != null) { if (options.ForcedStep == null || options.ForcedStep == step.Name) frame = options.ForcedFrame; }
            else if (rng.NextDouble() < options.InvarianceRate) frame = frameNames[rng.Next(frameNames.Length)];
            if (frame != null && step.RunsInFrames) {
                Similarity s = Similarity.ByName(frame);
                FuzzStepResult rf;
                try {
                    DMesh3 moved = Invariance.Transformed(mesh, s);
                    var ftimer = Stopwatch.StartNew();
                    rf = RunStep(step, moved, spec.Seed, false);
                    double fseconds = ftimer.Elapsed.TotalSeconds;
                    if (rf.Error != null) return Fail("invariance", i, step, "status: " + rf.Error, s.Name);
                    if (fseconds > options.StepSeconds) return Fail("time", i, step, fseconds.ToString("F1") + " s on " + moved.TriangleCount + " triangles (budget " + options.StepSeconds + " s)" + (rf.Skipped ? " (refused)" : ""), s.Name);
                    // (a refusal that depends on the numbers of the frame, eg a status that a rounding of the coordinates changes, is a no-op there;
                    // at a power of two the frame changes no bit, so there it is a failure)
                    if (rf.Skipped && s.IsExact) return Fail("invariance", i, step, "refused in this frame, not in the input's", s.Name);
                    if (rf.Mesh != null) {
                        string err = ContractError(moved, rf, rf.Mesh);
                        if (err != null) return Fail("invariance", i, step, err, s.Name);
                        if (s.IsExact && r.Mesh != null) {
                            DMesh3 back = Invariance.MappedBack(rf.Mesh, s);
                            string d = r.UnorderedIds ? Invariance.GeometricDifference(r.Mesh, back) : Invariance.Difference(r.Mesh, back);
                            if (d != "") return Fail("invariance", i, step, "not the same mesh at a power of two: " + d, s.Name);
                        }
                    }
                } catch (Exception e) {
                    return Fail("invariance", i, step, "exception: " + e.GetType().Name + ": " + e.Message, s.Name);
                }
            }
            if (r.Mesh != null) mesh = r.Mesh;
            return null;
        }

        // ------------------------------------------------------------------ shrinking
        /// <summary>
        /// The smallest chain that still fails the same way (same kind, same step name): the steps after the failing one are dropped, then the others
        /// are removed one at a time (repeated while that works), then the input's Size is lowered (the smallest size that still fails) and its Variant set to 0.
        /// At most maxRuns runs of the chain and maxSeconds of wall clock (a run of a failing chain can take its step budget).
        /// </summary>
        public static PipelineChain Shrink(PipelineChain chain, PipelineFailure failure, PipelineOptions options = null, int maxRuns = 200, double maxSeconds = 120)
        {
            options = options ?? PipelineOptions.Default;
            int runs = 0;
            var clock = Stopwatch.StartNew();
            // (a failure in a frame is reproduced in that frame, at the step that failed, whatever the chain looks like after the shrinking)
            string forcedFrame = failure.Frame, forcedStep = failure.Frame != null ? failure.StepName : null;
            Func<PipelineChain, bool> fails = c => {
                if (runs >= maxRuns || clock.Elapsed.TotalSeconds > maxSeconds) return false;
                ++runs;
                PipelineFailure f = Run(c, new PipelineOptions { StepSeconds = options.StepSeconds, InvarianceRate = forcedFrame != null ? 0 : options.InvarianceRate, Determinism = options.Determinism, Steps = options.Steps, MaxTriangles = options.MaxTriangles, ForcedFrame = forcedFrame, ForcedStep = forcedStep });
                return f != null && f.Kind == failure.Kind && f.StepName == failure.StepName;
            };
            PipelineChain best = new PipelineChain(chain.Input, chain.Size, chain.Variant, chain.Steps.Take(failure.StepIndex + 1));
            // Fast delta-debugging prefix/chunk reduction for long (10-30 step) chains before the 1-by-1 pass:
            if (best.Steps.Count > 2) {
                var lastOnly = new PipelineChain(best.Input, best.Size, best.Variant, new[] { best.Steps[best.Steps.Count - 1] });
                if (fails(lastOnly)) best = lastOnly;
            }
            for (int chunk = (best.Steps.Count - 1) / 2; chunk >= 2 && best.Steps.Count > 2; chunk /= 2) {
                for (int start = 0; start < best.Steps.Count - 1; start += chunk) {
                    int len = Math.Min(chunk, best.Steps.Count - 1 - start);
                    if (len < 2) break;
                    var steps = best.Steps.ToList(); steps.RemoveRange(start, len);
                    if (steps.Count <= 1) continue;
                    var c = new PipelineChain(best.Input, best.Size, best.Variant, steps);
                    if (fails(c)) { best = c; start -= chunk; }
                }
            }
            bool changed = true;
            while (changed) {
                changed = false;
                for (int k = 0; k < best.Steps.Count - 1; ++k) {      // (the last step is the failing one)
                    var steps = best.Steps.ToList(); steps.RemoveAt(k);
                    var c = new PipelineChain(best.Input, best.Size, best.Variant, steps);
                    if (fails(c)) { best = c; changed = true; --k; }
                }
            }
            int min = SizeRange(best.Input).min;
            foreach (int size in Enumerable.Range(min, Math.Max(0, best.Size - min)).Distinct()) {     // from the smallest up: the first that still fails
                var c = new PipelineChain(best.Input, size, best.Variant, best.Steps);
                if (fails(c)) { best = c; break; }
            }
            if (best.Variant != 0) {
                var c = new PipelineChain(best.Input, best.Size, 0, best.Steps);
                if (fails(c)) best = c;
            }
            return best;
        }

        /// <summary> the failing chain as a test to paste into a test class (the chain is its text: the same text gives the same run) </summary>
        public static string RegressionTest(PipelineChain chain, PipelineFailure failure, string issue = "#NNNN")
        {
            var sb = new StringBuilder();
            string detail = failure.ToString().Replace("\r", " ").Replace("\n", " ");
            string ident = new string((failure.StepName + "_" + failure.Kind).Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
            sb.AppendLine("        // " + issue + ": pipeline fuzzer, " + detail);
            sb.AppendLine("        [Fact]");
            sb.AppendLine("        public void PipelineChain_" + ident + "()");
            sb.AppendLine("        {");
            sb.AppendLine("            var chain = PipelineChain.Parse(\"" + chain + "\");");
            if (failure.Frame != null)
                sb.AppendLine("            PipelineFailure f = PipelineFuzzer.Run(chain, new PipelineOptions { ForcedFrame = \"" + failure.Frame + "\", ForcedStep = \"" + failure.StepName + "\" });");
            else
                sb.AppendLine("            PipelineFailure f = PipelineFuzzer.Run(chain, new PipelineOptions { InvarianceRate = 0 });");
            sb.AppendLine("            Assert.True(f == null, f?.ToString());");
            sb.AppendLine("        }");
            return sb.ToString();
        }

        /// <summary> Run with the shrunk chain and the test text in the message: what a test asserts to get a ready-to-paste failure </summary>
        public static string Report(PipelineChain chain, PipelineFailure failure, PipelineOptions options = null)
        {
            PipelineChain small = Shrink(chain, failure, options);
            PipelineFailure again = Run(small, options) ?? failure;
            return "pipeline fuzzer: " + failure + "\n  chain " + chain + "\n  shrunk " + small + " (" + again + ")\n" + RegressionTest(small, again);
        }

        /// <summary>
        /// Open-issue ratchet for Nightly_LongChainsOfTheDay (#1786, like alkis_known.json): each entry matches a narrow signature
        /// (step, failure kind, and coordinate-frame precondition) of an already-filed library issue so the nightly stays focused on new
        /// findings while those issues are open. Remove an entry as soon as its issue is fixed.
        /// </summary>
        public static readonly PipelineKnownFinding[] KnownFindings = {
            new PipelineKnownFinding {
                Issue = "#2134",
                StepName = "Geodesic",
                Kind = "time",
                RequiresFar = true,
                RequiresRefusedDetail = true,
                Description = "PolyhedralGeodesicDistance >20 s before WindowLimit at UTM/far coordinates"
            },
            new PipelineKnownFinding {
                Issue = "#2135",
                StepName = "RobustRepair",
                Kind = "time",
                RequiresFarOrRotated = true,
                RequiresRefusedDetail = false,
                Description = "MeshRobustRepair >20 s on rotated/UTM mesh via wrap fallback"
            },
        };

        /// <summary> Returns the matching open-issue ratchet entry for a failure, or null if the failure is new. </summary>
        public static PipelineKnownFinding MatchKnownFinding(PipelineChain chain, PipelineFailure failure)
        {
            if (chain == null || failure == null) return null;
            bool hasFar = failure.Frame != null && failure.Frame.IndexOf("utm", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasRotated = failure.Frame != null && failure.Frame.IndexOf("rotated", StringComparison.OrdinalIgnoreCase) >= 0;
            if (failure.StepIndex > 0) {
                int limit = Math.Min(failure.StepIndex, chain.Steps.Count);
                for (int i = 0; i < limit && !(hasFar && hasRotated); ++i) {
                    PipelineStepSpec sp = chain.Steps[i];
                    if (sp.Name == "FarOffset") {
                        hasFar = true;
                    } else if (sp.Name == "SimilarityTransform") {
                        SimilarityTransformStep.ClassifySeed(sp.Seed, out bool rot, out bool far);
                        if (rot) hasRotated = true;
                        if (far) hasFar = true;
                    }
                }
            }
            bool isRefused = failure.Detail != null && failure.Detail.IndexOf("(refused)", StringComparison.Ordinal) >= 0;
            foreach (PipelineKnownFinding k in KnownFindings) {
                if (k.StepName != failure.StepName || k.Kind != failure.Kind) continue;
                if (k.RequiresFar && !hasFar) continue;
                if (k.RequiresFarOrRotated && !(hasFar || hasRotated)) continue;
                if (k.RequiresRefusedDetail && !isRefused) continue;
                return k;
            }
            return null;
        }
    }

    /// <summary> One entry in the known-findings ratchet (PipelineFuzzer.KnownFindings); remove once its issue is closed. </summary>
    public sealed class PipelineKnownFinding
    {
        public string Issue;
        public string StepName;
        public string Kind;
        public bool RequiresFar;
        public bool RequiresFarOrRotated;
        public bool RequiresRefusedDetail;
        public string Description;
    }

    /// <summary>
    /// The seeds of a nightly run of the pipeline fuzzer (#1786: the exit criterion is "nothing new in 7 consecutive nightly runs", so every
    /// night runs new chains). The base seed comes from the UTC date of the run: First + (days since Epoch) * PerDay, so two dates have disjoint
    /// ranges and the same date the same one; the run takes GenerateCount seeds of Generate from the base, ExtendedCount seeds of
    /// GenerateExtended after them, and LongCount seeds of GenerateLong (10-30 steps, all sets including near-degenerate Booleans) after those.
    /// The variable OverrideVariable (a base seed) replaces the date, to repeat a run: the test prints the base.
    /// First lies above the fixed seeds the tests use (the smoke sets, 100000 to 101000 and 200000 to 200500 of the nightly before #1786
    /// rotated, MeshOffsetFrameVerdictTests' 300000s).
    /// </summary>
    public static class NightlySeeds
    {
        public static readonly DateTime Epoch = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        public const int First = 1000000, PerDay = 2000, GenerateCount = 1000, ExtendedCount = 500, LongCount = 200;
        public const string OverrideVariable = "G3_FUZZ_NIGHTLY_BASE";

        /// <summary> the base seed of the UTC date of utc (a date before Epoch is an error) </summary>
        public static int BaseFor(DateTime utc)
        {
            if (utc.Kind == DateTimeKind.Local) utc = utc.ToUniversalTime();
            long day = (long)(utc.Date - Epoch).TotalDays;
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(utc), "the nightly seeds start at " + Epoch.ToString("yyyy-MM-dd"));
            return checked((int)(First + day * PerDay));
        }

        /// <summary> the override if it is set (a base seed, an integer from 0 to int.MaxValue - PerDay), else the base of the date </summary>
        public static int Resolve(DateTime utcNow, string overrideValue)
        {
            if (string.IsNullOrWhiteSpace(overrideValue)) return BaseFor(utcNow);
            int b = int.Parse(overrideValue.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture);
            if (b < 0 || b > int.MaxValue - PerDay) throw new ArgumentOutOfRangeException(nameof(overrideValue), OverrideVariable + " must be from 0 to " + (int.MaxValue - PerDay));
            return b;
        }

        /// <summary> the Generate, GenerateExtended, and GenerateLong (10-30 steps) seed ranges of a base </summary>
        public static (int first, int count) GenerateRange(int baseSeed) => (baseSeed, GenerateCount);
        public static (int first, int count) ExtendedRange(int baseSeed) => (baseSeed + GenerateCount, ExtendedCount);
        public static (int first, int count) LongRange(int baseSeed) => (baseSeed + GenerateCount + ExtendedCount, LongCount);
    }
}
