using g3;

namespace g3.Examples
{
    /// <summary>
    /// Keeping CAD face ids and rendering attributes through a boolean: triangle groups, face provenance and the
    /// transfer of UVs, normals and colors from the inputs to the result.
    /// </summary>
    public static class BooleanAttributeTransferExample
    {
        public sealed class Output
        {
            public DMesh3 Result;
            /// <summary> per result triangle: the input mesh, the input triangle and whether the facet is flipped (Difference) </summary>
            public TriangleProvenance[] Provenance;
            /// <summary> vertices that the seam split added (UV, normal and color discontinuities, group borders) </summary>
            public int SplitVertices;
            /// <summary> corners that could not be moved to a split vertex (0 on a valid mesh) </summary>
            public int RefusedCorners;
        }

        /// <summary> A box minus an overlapping box. Face ids: box A 10..15, box B 100..105 (GroupOffsets keeps them apart). Returns null if Compute() fails. </summary>
        public static Output Run()
        {
            DMesh3 a = Box(new Vector3d(1, 1, 1), 1.0, new Vector3f(0.9f, 0.2f, 0.2f));
            DMesh3 b = Box(new Vector3d(2, 2, 2), 1.0, new Vector3f(0.2f, 0.2f, 0.9f));

            var boolean = new ExactMeshBoolean(a, b, ExactMeshBoolean.Operations.Difference) {
                PreserveTriangleGroups = true,              // Result.TriangleGroups: the face id of each supporting input triangle (+ GroupOffsets[mesh])
                GroupOffsets = new[] { 10, 100 },           // the two boxes both number their faces 0..5
                TrackFaceProvenance = true                  // ResultProvenance: which input triangle each result triangle lies on
            };
            if (!boolean.Compute())
                return null;

            // Evaluates the attributes at each result corner from the source triangle's corners (local barycentric coordinates),
            // flips the normals of Reversed facets, and splits the vertices where the corners disagree (a crease, a color change, a group border).
            // Run it as a rendering / export pass: the split opens the seams of the mesh.
            int refused;
            int splits = MeshAttributeTransfer.Transfer(boolean, new AttributeTransferOptions { SplitAttributeSeams = true }, out refused);

            return new Output { Result = boolean.Result, Provenance = boolean.ResultProvenance, SplitVertices = splits, RefusedCorners = refused };
        }

        // box of half size h around c with a face id per side (0..5), per-face normals and one color
        static DMesh3 Box(Vector3d c, double h, Vector3f color)
        {
            DMesh3 m = new TrivialBox3Generator() { Box = new Box3d(c, new Vector3d(h, h, h)), NoSharedVertices = true }.Generate().MakeDMesh();
            m.EnableTriangleGroups(0);
            m.EnableVertexNormals(Vector3f.AxisY);
            m.EnableVertexUVs(Vector2f.Zero);
            m.EnableVertexColors(color);
            foreach (int tid in m.TriangleIndices()) {
                Vector3d n = m.GetTriNormal(tid);
                int face = System.Math.Abs(n.x) > 0.5 ? (n.x > 0 ? 0 : 1) : System.Math.Abs(n.y) > 0.5 ? (n.y > 0 ? 2 : 3) : (n.z > 0 ? 4 : 5);
                m.SetTriangleGroup(tid, face);
                Index3i tv = m.GetTriangle(tid);
                for (int k = 0; k < 3; ++k) {
                    Vector3d p = m.GetVertex(tv[k]);
                    m.SetVertexNormal(tv[k], new Vector3f((float)n.x, (float)n.y, (float)n.z));
                    m.SetVertexUV(tv[k], new Vector2f((float)p.x, (float)p.y));
                }
            }
            return m;
        }
    }
}
