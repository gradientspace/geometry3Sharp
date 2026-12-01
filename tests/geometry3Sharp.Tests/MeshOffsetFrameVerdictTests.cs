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
                    yield return new object[] { seed, s.Name };
        }

        static MeshOffset Offset(DMesh3 m, double d, double scale = 1) =>
            new MeshOffset(m, d * scale) { RelativeCellSize = 0.5, UseParallel = false };

        // seed 300245 (utm), 300236 and 300399 (rotated, scale 1e-3, utm): intersection-free at the origin, SelfIntersectionFree false in that one frame before the repeat.
        // (Seed 300184 is another case: its input is itself rounded into a self-intersection by the frame, utm and scale 1e3, and refused as InvalidInput.)
        [Theory]
        [MemberData(nameof(Cases))]
        public void Verdict_IsTheSameInEveryFrame_AndTheResultClean(int seed, string frame)
        {
            Similarity s = Similarity.ByName(frame);
            DMesh3 input = FuzzerInput(seed, out double d);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(input));
            MeshOffset at0 = Offset(new DMesh3(input), d);
            Assert.True(at0.Compute());
            Assert.True(at0.SelfIntersectionFree);
            MeshOffset moved = Offset(Invariance.Transformed(input, s), d, s.Scale);
            Assert.True(moved.Compute(), frame + ": " + moved.ResultStatus);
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
