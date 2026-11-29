using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// Scenario S6 (#1786): curvature, geodesics and an offset on the output of another operation, here a MarchingCubes contour. Check the
    /// contour first (MeshRobustRepair.NotCleanReason): MeshOffset needs a closed input without self-intersections. Where the surface passes
    /// through grid nodes, MarchingCubes leaves slivers there (#1599); a geodesic source on one can make PolyhedralGeodesicDistance run into
    /// WindowLimit (#1792), so check its status.
    /// </summary>
    public static class PipelineGeodesicsExample
    {
        public struct Result
        {
            public DMesh3 Surface;
            public MeshPrincipalCurvature Curvature;
            public PolyhedralGeodesicStatus ExactStatus;
            public double[] ExactDistance, HeatDistance;
            public MeshOffset Offset;
        }

        /// <summary> contour field, then principal curvatures, exact and heat distances from vertex `source`, and an outward offset by `distance` </summary>
        public static Result Run(BoundedImplicitFunction3d field, double cubeSize, int source, double distance)
        {
            var mc = new MarchingCubes { Implicit = field, Bounds = field.Bounds(), CubeSize = cubeSize };
            mc.Generate();
            var r = new Result { Surface = mc.Mesh };
            r.Curvature = MeshPrincipalCurvature.Compute(r.Surface);       // K1 >= K2 per vertex, Valid[v]
            var exact = new PolyhedralGeodesicDistance(r.Surface);
            r.ExactStatus = exact.Compute(new[] { source });                  // Ok: a distance for every vertex of the component
            r.ExactDistance = exact.Distance;
            var heat = new MeshGeodesicDistance(r.Surface);                   // the heat method: fast, approximate
            r.HeatDistance = heat.Compute(new[] { source }) ? heat.Distance : null;
            r.Offset = new MeshOffset(r.Surface, distance);                   // closed, manifold, BandCertified, SelfIntersectionFree
            r.Offset.Compute();
            return r;
        }
    }
}
