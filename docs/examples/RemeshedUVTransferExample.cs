using System.Collections.Generic;
using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// Scenario S5 (#1786): a textured mesh is remeshed and decimated, and its UVs are carried onto the new mesh. MeshAttributeTransfer
    /// needs a provenance per result triangle; a boolean gives one, here it is built from the nearest source triangle. With a smooth source,
    /// ClampBarycentric = false extrapolates the source triangle instead of snapping a corner that lies outside it to its border.
    /// Then the decimated disc is flattened (BFF) and checked for overlaps.
    /// </summary>
    public static class RemeshedUVTransferExample
    {
        /// <summary> source: a mesh with vertex UVs. Returns the remeshed, decimated copy with transferred UVs, and its own BFF layout. </summary>
        public static DMesh3 Run(DMesh3 source, double edgeLength, int triangles, out ParameterizationResult flat, out UVOverlap overlap, out int refusedCorners)
        {
            // remesh a copy (the boundary stays where it is), then decimate it without self-intersections
            var mesh = new DMesh3(source);
            mesh.DiscardVertexUVs();
            var remesher = new Remesher(mesh);
            remesher.SetTargetEdgeLength(edgeLength);
            remesher.SetProjectionTarget(MeshProjectionTarget.Auto(source));
            MeshConstraintUtil.FixAllBoundaryEdges(remesher);
            for (int pass = 0; pass < 10; ++pass)
                remesher.BasicRemeshPass();
            var reducer = new Reducer(mesh) { PreventSelfIntersections = true };
            var constraints = new MeshConstraints();
            MeshConstraintUtil.FixAllBoundaryEdges(constraints, mesh);
            reducer.SetExternalConstraints(constraints);
            reducer.ReduceToTriangleCount(triangles);
            mesh = new DMesh3(mesh, true);

            // provenance: the source triangle nearest to each result triangle, then the transfer
            var tree = new DMeshAABBTree3(source, true);
            var provenance = new TriangleProvenance[mesh.MaxTriangleID];
            foreach (int t in mesh.TriangleIndices())
                provenance[t] = new TriangleProvenance { MeshIndex = 0, SourceTriangle = tree.FindNearestTriangle(mesh.GetTriCentroid(t)) };
            var options = new AttributeTransferOptions { TransferNormals = false, TransferColors = false, ClampBarycentric = false };
            MeshAttributeTransfer.Transfer(mesh, provenance, new List<DMesh3> { source }, options, out refusedCorners);   // 0 on a manifold mesh

            // a layout of its own: BFF on the disc, and the exact overlap test
            flat = new BoundaryFirstFlattening(mesh).Compute();
            overlap = flat.Succeeded ? UVOverlap.Compute(mesh, flat.UV) : null;
            return mesh;
        }
    }
}
