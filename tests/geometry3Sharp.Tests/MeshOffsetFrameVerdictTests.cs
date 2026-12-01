using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1977: MeshOffset returned Success with SelfIntersectionFree false in the UTM frame (and in the rotated, scaled one) for inputs whose offset is
    /// intersection-free in the other frames: far from the origin the contour is made near it and translated back, and the rounding of the way back (half an
    /// ulp of the position) turned a fold, that the exact check had allowed, into an intersection (4 of 141 offsets of the pipeline fuzzer's inputs; none at the
    /// origin). The contouring is repeated with another grid shift then. The inputs are the ones of the fuzzer chains before their Offset step.
    /// </summary>
    public class MeshOffsetFrameVerdictTests
    {
        // the input of the Offset step of the pipeline fuzzer's chain of this seed, and the distance it draws (PipelineFuzzerSteps.OffsetStep)
        internal static DMesh3 FuzzerInput(int seed, out double distance)
        {
            PipelineChain chain = PipelineFuzzer.Generate(seed);
            DMesh3 m = PipelineFuzzer.BuildInput(chain);
            foreach (PipelineStepSpec spec in chain.Steps) {
                if (spec.Name == "Offset") {
                    var rng = new Random(spec.Seed);
                    double sign = rng.Next(2) == 0 ? 1 : -1;
                    distance = sign * m.GetBounds().MaxDim * (0.02 + 0.06 * rng.NextDouble());
                    return m;
                }
                FuzzStepResult r = PipelineFuzzer.FindStep(spec.Name).Run(new DMesh3(m), new Random(spec.Seed));
                if (r.Mesh != null) m = r.Mesh;
            }
            throw new InvalidOperationException("no Offset step in the chain of seed " + seed);
        }

        public static IEnumerable<object[]> Cases()
        {
            foreach (int seed in new[] { 300245, 300236, 300399 })
                foreach (Similarity s in Similarity.All())
                    if (!(seed == 300399 && s == Similarity.RotatedUtmMillimetre))      // (Seed300399_FarFrame below)
                        yield return new object[] { seed, s.Name };
        }

        // Slow: the offset of seed 300399 in the far frame repeats the contouring, about 5 s alone by itself; this one test runs it once and
        // asserts both the verdict of the frame and the repeat (the rows of the theory above and of
        // MeshOffsetFrameVerdictAttemptsTests.FarFrame_RepeatsTheContouring_OriginDoesNot for this frame, #1928)
        [Trait("Category", "Slow")]
        [Fact]
        public void Seed300399_FarFrame_VerdictAndRepeat()
        {
            Verdict_IsTheSameInEveryFrame_AndTheResultClean(300399, Similarity.RotatedUtmMillimetre.Name);
            new MeshOffsetFrameVerdictAttemptsTests().FarFrame_RepeatsTheContouring_OriginDoesNot(300399, Similarity.RotatedUtmMillimetre.Name);
        }

        static MeshOffset Offset(DMesh3 m, double d, double scale = 1) =>
            new MeshOffset(m, d * scale) { RelativeCellSize = 0.5, UseParallel = false };

        // the input, its distance and the offset at the origin of each seed, made once for all its frames and for
        // MeshOffsetFrameVerdictAttemptsTests (#1928: each of the 27 rows made them again; the offset is deterministic and serial)
        internal sealed class Origin
        {
            public DMesh3 Input;
            public double Distance;
            public MeshOffset At0;
        }
        static readonly Dictionary<int, Origin> origins = new Dictionary<int, Origin>();

        // the offset of the seed's input in a frame, made once for this class and MeshOffsetFrameVerdictAttemptsTests (the far frames of the
        // latter are rows of this one: the same call)
        static readonly Dictionary<string, MeshOffset> moved = new Dictionary<string, MeshOffset>();

        internal static MeshOffset InFrame(int seed, Similarity s)
        {
            Origin origin = AtOrigin(seed);
            string key = seed + " " + s.Name;
            lock (moved) {
                if (!moved.TryGetValue(key, out MeshOffset o)) {
                    o = Offset(Invariance.Transformed(origin.Input, s), origin.Distance, s.Scale);
                    Assert.True(o.Compute(), s.Name + ": " + o.ResultStatus);
                    moved[key] = o;
                }
                return o;
            }
        }

        internal static Origin AtOrigin(int seed)
        {
            lock (origins) {
                if (!origins.TryGetValue(seed, out Origin o)) {
                    o = new Origin { Input = FuzzerInput(seed, out double d) };
                    o.Distance = d;
                    o.At0 = Offset(new DMesh3(o.Input), d);
                    Assert.True(o.At0.Compute());
                    origins[seed] = o;
                }
                return o;
            }
        }

        // seed 300245 (utm), 300236 and 300399 (rotated, scale 1e-3, utm): intersection-free at the origin, SelfIntersectionFree false in that one frame before the repeat.
        // (Seed 300184 is another case: its input is itself rounded into a self-intersection by the frame, utm and scale 1e3, and refused as InvalidInput.)
        [Theory]
        [MemberData(nameof(Cases))]
        public void Verdict_IsTheSameInEveryFrame_AndTheResultClean(int seed, string frame)
        {
            Similarity s = Similarity.ByName(frame);
            Origin origin = AtOrigin(seed);
            DMesh3 input = origin.Input;
            double d = origin.Distance;
            Assert.Equal("", MeshRobustRepair.NotCleanReason(input));
            MeshOffset at0 = origin.At0;
            Assert.True(at0.SelfIntersectionFree);
            MeshOffset moved = InFrame(seed, s);
            Assert.True(moved.SelfIntersectionFree, frame + ": SelfIntersectionFree is false");
            Assert.Equal("", MeshRobustRepair.NotCleanReason(moved.Result));
            if (s.IsExact)      // a power of two: the same mesh bit for bit
                Assert.Equal("", Invariance.Difference(at0.Result, Invariance.MappedBack(moved.Result, s)));
        }

        [Fact]
        public void Compute_Twice_GivesTheSameResult_AtTheFarFrame()
        {
            DMesh3 input = FuzzerInput(300245, out double d);
            MeshOffset o = Offset(Invariance.Transformed(input, Similarity.Utm), d);
            Assert.True(o.Compute());
            DMesh3 first = new DMesh3(o.Result);
            bool free = o.SelfIntersectionFree;
            Assert.True(o.Compute());
            Assert.Equal(free, o.SelfIntersectionFree);
            Assert.Equal("", Invariance.Difference(first, o.Result));
        }
    }
}
