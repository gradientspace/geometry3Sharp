using g3;

namespace g3.Examples
{
    /// <summary>
    /// Certified remeshing (CertifiedRemesher): restricted Delaunay refinement of a clean closed mesh. Certified means
    /// the result is homeomorphic to the input and within MaxBallRadius of it both ways.
    /// </summary>
    public static class CertifiedRemeshExample
    {
        /// <summary>
        /// Remeshes a sphere of radius 1 (a coarse normalized-cube triangulation) with surface Delaunay balls of radius
        /// at most 0.1 and returns the remesher (Status, Result, Violations).
        /// </summary>
        public static CertifiedRemesher RemeshSphere()
        {
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { EdgeVertices = 8, Radius = 1 }.Generate().MakeDMesh();

            var remesher = new CertifiedRemesher {
                MaxBallRadius = 0.1,      // the distance bound of the result, both ways
                RadiusEdgeBound = 1       // the goal: angles of at least 30 degrees
            };
            remesher.Compute(sphere);
            // remesher.Status == CertifiedRemesher.ResultStatus.Certified: remesher.Result is a closed, manifold mesh
            // homeomorphic to the sphere; otherwise remesher.Violations counts what is left
            return remesher;
        }
    }
}
