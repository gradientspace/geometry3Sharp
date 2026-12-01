using System.Collections.Generic;
using g3;

namespace g3.Examples
{
    /// <summary>
    /// Exact multi-material conformal partitioning of overlapping closed solids in a single exact arrangement,
    /// producing a shared-vertex <see cref="NTMesh3"/> complex, certified exact per-material volume intervals,
    /// and clean closed 2-manifold per-material extractions with bit-identical shared interfaces.
    /// </summary>
    public static class ExactMeshPartitionExample
    {
        static DMesh3 Box(Vector3d min, Vector3d max)
        {
            return new TrivialBox3Generator() {
                Box = new Box3d(0.5 * (min + max), 0.5 * (max - min))
            }.Generate().MakeDMesh();
        }

        /// <summary>
        /// Partitions three overlapping boxes under the default <see cref="PartitionMaterialRule.LowestIndexWins"/>
        /// rule (first input takes precedence on overlaps) and extracts one closed 2-manifold <see cref="DMesh3"/>
        /// per material with conformal bit-identical shared interface triangles.
        /// </summary>
        public static ExactMeshPartition PartitionThreeBoxes(out Dictionary<int, DMesh3> materials)
        {
            DMesh3 a = Box(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2));
            DMesh3 b = Box(new Vector3d(1, 0.5, 0.5), new Vector3d(3, 2.5, 2.5));
            DMesh3 c = Box(new Vector3d(0.5, 1, 0.25), new Vector3d(2.5, 3, 2.25));

            var partition = new ExactMeshPartition(a, b, c) {
                Rule = PartitionMaterialRule.LowestIndexWins,   // default
                StrictRounding = true,
                TrackFaceProvenance = true
            };
            materials = new Dictionary<int, DMesh3>();
            if (!partition.Compute() || !partition.RoundingClean)
                return partition;

            foreach (int matId in partition.MaterialIds)
                materials[matId] = partition.ExtractMaterial(matId);
            return partition;
        }

        /// <summary>
        /// Partitions three overlapping boxes into all 7 distinct non-empty boolean occupancy regions
        /// (<see cref="PartitionMaterialRule.ExactOccupancyMask"/>) with deterministic lexicographic material IDs.
        /// </summary>
        public static ExactMeshPartition PartitionByOccupancyMask()
        {
            DMesh3 a = Box(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2));
            DMesh3 b = Box(new Vector3d(1, 0.5, 0.5), new Vector3d(3, 2.5, 2.5));
            DMesh3 c = Box(new Vector3d(0.5, 1, 0.25), new Vector3d(2.5, 3, 2.25));

            var partition = new ExactMeshPartition(a, b, c) {
                Rule = PartitionMaterialRule.ExactOccupancyMask
            };
            partition.Compute();
            return partition;
        }
    }
}
