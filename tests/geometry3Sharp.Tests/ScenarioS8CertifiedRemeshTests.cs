using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using g3.Examples;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stabilisation scenario S8 (#1786): a certified remesh (CertifiedRemesher, #1750) of the outputs of scenario S3
    /// (ScenarioS3ProfileSolidTests, docs/examples/ProfileToSolidExample.cs): the extruded profile, and its difference and union with
    /// the box through the side wall and the flush box (in the identity frame, where it is clean: #2064) after the quality pass. The inputs have 90 degree creases, a hole and a notch.
    /// Contract (docs/guides/remeshing-and-deformation.md, Certified Remeshing): Certified with no violation; the result a new mesh,
    /// a clean solid (MeshRobustRepair.NotCleanReason), finite, oriented like the input, with the input's topology, within
    /// MaxBallRadius of it both ways; checked independently with RemeshCertificate (exact pairs, certified Hausdorff bounds, genus,
    /// components, nesting). The input unchanged. Over Similarity.All() with the input placed in the frame (2^k: bit for bit), repeated
    /// runs and a second Compute on one instance give the same bits. Single-threaded: no parallel path to compare.
    /// </summary>
    public class ScenarioS8CertifiedRemeshTests : IClassFixture<ScenarioS8CertifiedRemeshTests.Inputs>
    {
        /// <summary> builds the S3 outputs and their identity remeshes once per class, before its tests </summary>
        public sealed class Inputs
        {
            public Inputs() { _ = Identity.Value; }
        }

        // the S3 outputs, in the identity frame
        static readonly Lazy<(string name, DMesh3 mesh)[]> S3Outputs = new Lazy<(string, DMesh3)[]>(() => {
            DMesh3 solid = ProfileToSolidExample.Extrude(ProfileToSolidExample.MeshProfile(ProfileToSolidExample.Profile()).Mesh, 2);
            DMesh3 difference = ProfileToSolidExample.Boolean(solid, ProfileToSolidExample.Cutter(), ExactMeshBoolean.Operations.Difference, out string e1);
            DMesh3 union = ProfileToSolidExample.Boolean(solid, ProfileToSolidExample.Cutter(), ExactMeshBoolean.Operations.Union, out string e2);
            DMesh3 flush = ProfileToSolidExample.Boolean(solid, ProfileToSolidExample.FlushCutter(), ExactMeshBoolean.Operations.Difference, out string e3);
            Assert.True(difference != null && union != null && flush != null, e1 + e2 + e3);
            ProfileToSolidExample.Improve(difference, out DMesh3 differenceImproved);
            ProfileToSolidExample.Improve(union, out DMesh3 unionImproved);
            ProfileToSolidExample.Improve(flush, out DMesh3 flushImproved);
            foreach (DMesh3 m in new[] { solid, differenceImproved, unionImproved, flushImproved }) Assert.Equal("", MeshRobustRepair.NotCleanReason(m));
            return new[] { ("solid", solid), ("difference improved", differenceImproved), ("union improved", unionImproved), ("flush difference improved", flushImproved) };
        });

        // the certified remesh of the input in frame s, with the contract checked
        static DMesh3 Remesh(DMesh3 input, string step)
        {
            DMesh3 before = new DMesh3(input);
            double radius = input.CachedBounds.DiagonalLength / 24;
            var remesher = new CertifiedRemesher { MaxBallRadius = radius };
            remesher.Compute(input);
            Assert.True(remesher.Status == CertifiedRemesher.ResultStatus.Certified, $"{step}: {remesher.Status} {remesher.Error}");
            Assert.Equal(0, remesher.Violations.Total);
            DMesh3 r = remesher.Result;
            Assert.NotNull(r);
            Assert.NotSame(input, r);
            Assert.Equal("", Invariance.Difference(before, input));
            Assert.True(ScenarioInputs.Finite(r), step + ": not finite");
            Assert.True(MeshRobustRepair.NotCleanReason(r) == "", step + ": " + MeshRobustRepair.NotCleanReason(r));
            // independently: closed, manifold, no exact self-intersecting pair, the same topology and nesting, the certified Hausdorff
            // bounds both ways within the radius
            RemeshCertificate c = RemeshCertificate.Compute(input, r, radius);
            Assert.True(c.Passed, $"{step}: certificate {c.NotCleanReason} pairs {c.SelfIntersectingPairs} H {c.HausdorffResultToInput / radius:F3} / {c.HausdorffInputToResult / radius:F3} topology {c.TopologyChanges} nesting {c.NestingPreserved}");
            // one component of genus 1 (the profile's hole), before and after
            Assert.Equal(1, c.ComponentsBefore);
            Assert.Equal(1.0, c.GenusBefore);
            Assert.Equal(1.0, c.GenusAfter);
            // oriented like the input: a positive volume, within twice the certified distance times the area of the input's
            double h = Math.Max(c.HausdorffResultToInput, c.HausdorffInputToResult);
            Vector2d va = MeshMeasurements.VolumeArea(input, input.TriangleIndices(), input.GetVertex);
            double v = Invariance.Volume(r);
            Assert.True(v > 0 && Math.Abs(v - va.x) <= 2 * h * va.y, $"{step}: volume {v} vs {va.x} (h {h})");
            return r;
        }

        static (string name, DMesh3 mesh)[] Run(Similarity s) =>
            S3Outputs.Value.Select(o => (o.name, Remesh(Invariance.Transformed(o.mesh, s), s.Name + " " + o.name))).ToArray();

        static readonly Lazy<(string name, DMesh3 mesh)[]> Identity = new Lazy<(string, DMesh3)[]>(() => Run(Similarity.Identity));

        public static IEnumerable<object[]> NonPow2Frames() => Similarity.All().Where(f => !f.IsExact || f == Similarity.Identity).Select(f => new object[] { f.Name });

        // every S3 output, in every frame, is Certified and meets the contract (in Remesh); the 2^k frames: Pow2Frames_BitForBit
        [Theory]
        [MemberData(nameof(NonPow2Frames))]
        public void CertifiedRemesh_OfTheS3Outputs_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            var results = s == Similarity.Identity ? Identity.Value : Run(s);
            foreach (var (step, m) in results)
                Assert.True(m.TriangleCount > 100, $"{s.Name} {step}: {m.TriangleCount} triangles");
        }

        public static IEnumerable<object[]> Pow2Frames() => Similarity.All().Where(f => f.IsExact && f != Similarity.Identity).Select(f => new object[] { f.Name });

        // a power-of-two scale of the input scales the result exactly (and each remesh meets the contract, in Remesh)
        [Theory]
        [MemberData(nameof(Pow2Frames))]
        public void Pow2Frames_BitForBit(string name)
        {
            Similarity s = Similarity.ByName(name);
            foreach (var ((step, a), (_, b)) in Identity.Value.Zip(Run(s), (x, y) => (x, y)))
                Assert.True(Invariance.Difference(a, Invariance.MappedBack(b, s)) == "", $"{s.Name} {step}: not bit for bit");
        }

        // repeated runs on fresh instances, and a second Compute on one instance, give the same bits
        [Fact]
        public void RepeatedRun_AndReuse_AreBitIdentical()
        {
            DMesh3 input = S3Outputs.Value[1].mesh;
            DMesh3 expected = Identity.Value[1].mesh;
            Assert.Equal("", Invariance.Difference(expected, Remesh(input, "again")));
            var remesher = new CertifiedRemesher { MaxBallRadius = input.CachedBounds.DiagonalLength / 24 };
            remesher.Compute(input);
            DMesh3 first = remesher.Result;
            remesher.Compute(input);
            Assert.Equal(CertifiedRemesher.ResultStatus.Certified, remesher.Status);
            Assert.NotSame(first, remesher.Result);
            Assert.Equal("", Invariance.Difference(first, remesher.Result));
            Assert.Equal("", Invariance.Difference(expected, remesher.Result));
        }
    }
}
