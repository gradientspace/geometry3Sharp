using System;
using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// A remesh whose edges are shorter where the surface curves (RemeshSizing.FromCurvature, after Dunyach et al. 2013) and,
    /// on a solid with thin walls, also where the walls are thin (RemeshSizing.FromWallThickness): the smaller of the two fields.
    /// The global target is the longest edge; the fields only shorten edges.
    /// </summary>
    public static class CurvatureSizingExample
    {
        /// <summary>
        /// remeshes mesh in place: global target targetEdgeLength, edges shortened where the curvature needs them for a chord
        /// error near maxDeviation (relative: times the diagonal), and where walls are thinner than the target if walls is true
        /// </summary>
        public static void Run(DMesh3 mesh, double targetEdgeLength, double maxDeviation = 1e-3, bool walls = false)
        {
            DMesh3 input = new DMesh3(mesh);
            Func<Vector3d, double> curvature = RemeshSizing.FromCurvature(input, maxDeviation * input.CachedBounds.DiagonalLength);
            Func<Vector3d, double> wall = walls ? RemeshSizing.FromWallThickness(input) : null;
            var remesher = new Remesher(mesh);
            // NaN (no value: flat, or no wall) leaves the global target; the smaller of the two otherwise
            remesher.TargetEdgeLengthF = wall == null ? curvature : (p => Min(curvature(p), wall(p)));
            remesher.SetTargetEdgeLength(targetEdgeLength);
            remesher.SetProjectionTarget(MeshProjectionTarget.Auto(input));
            MeshConstraintUtil.PreserveBoundaryAndFeatures(remesher, 30);
            remesher.ApplySafePreset();
            for (int pass = 0; pass < 10; ++pass)
                remesher.BasicRemeshPass();
        }

        static double Min(double a, double b) => double.IsNaN(a) ? b : double.IsNaN(b) ? a : Math.Min(a, b);
    }
}
