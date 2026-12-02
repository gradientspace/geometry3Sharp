using System.Collections.Generic;
using System.Linq;
using Xunit;
using g3;

namespace geometry3Sharp.Tests
{
    public partial class ExactMeshPartitionTests
    {
        [Fact]
        public void Issue2078_MaxRoundingCandidatesPerVertex_CapsDeterministicallyAndRejectsNegative()
        {
            var inputs = BuildIssue2078SlabScene();
            var bad = new ExactMeshPartition(inputs) { MaxRoundingCandidatesPerVertex = -1 };
            Assert.False(bad.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, bad.Status);

            var p1 = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true,
                MaxRoundingCandidatesPerVertex = 52
            };
            var p2 = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true,
                MaxRoundingCandidatesPerVertex = 52
            };
            Assert.True(p1.Compute(), p1.Error);
            Assert.True(p2.Compute(), p2.Error);
            Assert.Equal(1L, p1.Counts["partition_r2_work_cap_hits"]);
            Assert.Equal(53L, p1.Counts["partition_r2_candidates"]);
            Assert.Equal(p1.Counts["partition_r2_candidates"], p2.Counts["partition_r2_candidates"]);
            Assert.Equal(p1.Counts["partition_r2_work_cap_hits"], p2.Counts["partition_r2_work_cap_hits"]);
            AssertBitIdenticalPartitions(p1, p2);

            // Reuse after toggling MaxRoundingCandidatesPerVertex back to 0 clears work_cap_hits.
            p1.MaxRoundingCandidatesPerVertex = 0;
            Assert.True(p1.Compute(), p1.Error);
            Assert.Equal(0L, p1.Counts["partition_r2_work_cap_hits"]);
            Assert.True(p1.Counts["partition_r2_candidates"] > 53L && p1.Counts["partition_r2_candidates"] <= 520L);

            // Counted cap must remain bit-identical across exact 2^k scaling.
            Similarity pow2 = Similarity.Pow2Large;
            var scaled = inputs.Select(m => TransformMesh(m, pow2)).ToArray();
            var pScaled = new ExactMeshPartition(scaled) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true,
                MaxRoundingCandidatesPerVertex = 52
            };
            Assert.True(pScaled.Compute(), pScaled.Error);
            Assert.Equal(p2.Counts["partition_r2_candidates"], pScaled.Counts["partition_r2_candidates"]);
            Assert.Equal(p2.Counts["partition_r2_work_cap_hits"], pScaled.Counts["partition_r2_work_cap_hits"]);
            AssertBitIdenticalScaled(p2, pScaled, 1.0 / pow2.Scale);
        }

        [Fact]
        public void Issue2078_IncidentDefectFloor_ExactLowerBoundAllCases()
        {
            // m = 1 (single triangle): 0.
            var tris1 = new[] { new Index3i(0, 1, 2) };
            Assert.Equal(0, ExactMeshPartition.compute_incident_defect_floor(new List<int> { 0 }, tris1));

            // m = 2 shared=3 pair (reversed winding): min(2, 1) == 1 (never 2).
            var tris2 = new[] { new Index3i(0, 1, 2), new Index3i(0, 2, 1) };
            Assert.Equal(1, ExactMeshPartition.compute_incident_defect_floor(new List<int> { 0, 1 }, tris2));

            // m = 3 shared=3 triple: min(3, 3) == 3.
            var tris3 = new[] { new Index3i(0, 1, 2), new Index3i(2, 0, 1), new Index3i(1, 0, 2) };
            Assert.Equal(3, ExactMeshPartition.compute_incident_defect_floor(new List<int> { 0, 1, 2 }, tris3));

            // m = 4 shared=3 quadruple: min(4, 6) == 4 (never 6).
            var tris4 = new[] {
                new Index3i(0, 1, 2), new Index3i(0, 2, 1),
                new Index3i(1, 2, 0), new Index3i(2, 1, 0)
            };
            Assert.Equal(4, ExactMeshPartition.compute_incident_defect_floor(new List<int> { 0, 1, 2, 3 }, tris4));

            // Two disjoint m = 2 groups at the same vertex: 1 + 1 == 2.
            var trisTwoGroups = new[] {
                new Index3i(0, 1, 2), new Index3i(0, 2, 1),
                new Index3i(0, 3, 4), new Index3i(4, 3, 0),
                new Index3i(0, 5, 6)
            };
            Assert.Equal(2, ExactMeshPartition.compute_incident_defect_floor(new List<int> { 0, 1, 2, 3, 4 }, trisTwoGroups));

            // Duplicate-index triangles (standalone and mixed with a valid m = 2 shared=3 pair).
            var trisDupMixed = new[] {
                new Index3i(0, 1, 2),
                new Index3i(0, 0, 1), // a == b
                new Index3i(0, 2, 2), // b == c
                new Index3i(0, 3, 0), // c == a
                new Index3i(2, 1, 0)  // pairs with index 0 -> +1
            };
            Assert.Equal(4, ExactMeshPartition.compute_incident_defect_floor(new List<int> { 0, 1, 2, 3, 4 }, trisDupMixed));
        }
    }
}
