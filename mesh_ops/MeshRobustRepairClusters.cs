using System;
using System.Collections.Generic;
using g3;

namespace gs
{
    /// <summary>
    /// The clusters of <see cref="MeshRobustRepair"/>'s per-cluster repair (#1930): the input split into its separable parts, components whose
    /// boxes, padded by 1e-3 of their own diagonals (relative to each component's size), meet (the grouping of MeshRobustRepairLostParts). Each
    /// cluster is a compact mesh of its triangles, the triangles in the order of their ids and the vertices in the order of their ids, so a part
    /// appended to a scene is extracted as the same mesh as the part on its own (compacted). Deterministic, no parallel loop.
    /// </summary>
    internal static class MeshRobustRepairClusters
    {
        /// <summary> at most this many clusters are repaired one by one (the cost is the sum of their repairs) </summary>
        internal const int MaxClusters = 64;

        /// <summary>
        /// the predicted work of repairing the clusters: their surface cells at the solidify resolution, the sum of resolution^2 area / diagonal^2
        /// (the cost of each cluster's solidify, about 50 microseconds per cell for solid parts; thin parts that refine cost more). Deterministic
        /// </summary>
        internal static double PredictedWork(List<DMesh3> clusters, int resolution)
        {
            double w = 0;
            foreach (DMesh3 c in clusters) {
                double area = 0;
                foreach (int t in c.TriangleIndices())
                    area += c.GetTriArea(t);
                double d = MeshRobustRepairLostParts.diagonal(MeshRepairMetrics.TriangleBounds(c));
                if (d > 0)
                    w += (double)resolution * resolution * area / (d * d);
            }
            return w;
        }

        /// <summary> the clusters of the mesh; null for fewer than two or more than MaxClusters, or more than MeshRobustRepairLostParts.MaxComponents components </summary>
        internal static List<DMesh3> Split(DMesh3 mesh)
        {
            if (mesh == null || mesh.TriangleCount == 0)
                return null;
            int[] componentOf;
            List<AxisAlignedBox3d> boxes = MeshRepairMetrics.ComponentBoxes(mesh, out componentOf);
            if (boxes.Count < 2 || boxes.Count > MeshRobustRepairLostParts.MaxComponents)
                return null;
            int count;
            int[] clusterOf = MeshRobustRepairSolidifyGuard.group(boxes, MeshRobustRepairLostParts.BoxPadding, out count);
            if (count < 2 || count > MaxClusters)
                return null;
            var tris = new List<int>[count];
            for (int k = 0; k < count; ++k) tris[k] = new List<int>();
            foreach (int t in mesh.TriangleIndices())
                tris[clusterOf[componentOf[mesh.GetTriangle(t).a]]].Add(t);
            var result = new List<DMesh3>(count);
            var map = new int[mesh.MaxVertexID];
            for (int k = 0; k < count; ++k) {
                var used = new SortedSet<int>();
                foreach (int t in tris[k]) {
                    Index3i tv = mesh.GetTriangle(t);
                    used.Add(tv.a); used.Add(tv.b); used.Add(tv.c);
                }
                var m = new DMesh3();
                foreach (int v in used)
                    map[v] = m.AppendVertex(mesh.GetVertex(v));
                foreach (int t in tris[k]) {
                    Index3i tv = mesh.GetTriangle(t);
                    m.AppendTriangle(map[tv.a], map[tv.b], map[tv.c]);
                }
                result.Add(m);
            }
            return result;
        }
    }
}
