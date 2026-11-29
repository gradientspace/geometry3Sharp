using System;
using System.Linq;
using g3;
using gs;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Procedural inputs and pipeline steps shared by the stabilisation scenarios (#1786): chains of real operations, where
    /// each step's output is the next step's input. No mesh files.
    /// </summary>
    public static class ScenarioInputs
    {
        /// <summary> an n x n grid on [0, size]^2, two triangles per cell, lifted to z = h(x, y) </summary>
        public static DMesh3 HeightGridMesh(int n, double size, Func<double, double, double> h)
        {
            var m = new DMesh3();
            int[,] id = new int[n + 1, n + 1];
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) {
                    double x = size * i / n, y = size * j / n;
                    id[i, j] = m.AppendVertex(new Vector3d(x, y, h(x, y)));
                }
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        /// <summary> a unit sphere (normalized cube) with a radial bump of amplitude amp: closed, genus 0, not umbilic </summary>
        public static DMesh3 BumpySphere(int edgeVertices, double amp)
        {
            var m = new Sphere3Generator_NormalizedCube { Radius = 1, EdgeVertices = edgeVertices }.Generate().MakeDMesh();
            foreach (int v in m.VertexIndices().ToList()) {
                Vector3d d = m.GetVertex(v).Normalized;
                double th = Math.Atan2(d.y, d.x), ph = Math.Acos(MathUtil.Clamp(d.z, -1, 1));
                m.SetVertex(v, d * (1 + amp * Math.Sin(3 * th) * Math.Sin(2 * ph)));
            }
            return m;
        }

        /// <summary> the plain Remesher of RemeshExample, projected onto a copy of the input; boundary edges fixed if asked </summary>
        public static void Remesh(DMesh3 m, double edgeLength, int passes, bool fixBoundary)
        {
            var r = new Remesher(m);
            r.SetTargetEdgeLength(edgeLength);
            r.SetProjectionTarget(MeshProjectionTarget.Auto(m));
            if (fixBoundary) MeshConstraintUtil.FixAllBoundaryEdges(r);
            for (int i = 0; i < passes; ++i) r.BasicRemeshPass();
        }

        /// <summary> Reducer to a triangle count without self-intersections (SimplificationExample), boundary fixed if asked; compacted copy </summary>
        public static DMesh3 Reduce(DMesh3 m, int triangles, bool fixBoundary)
        {
            var copy = new DMesh3(m);
            var r = new Reducer(copy) { PreventSelfIntersections = true };
            if (fixBoundary) {
                var c = new MeshConstraints();
                MeshConstraintUtil.FixAllBoundaryEdges(c, copy);
                r.SetExternalConstraints(c);
            }
            r.ReduceToTriangleCount(triangles);
            return new DMesh3(copy, true);
        }

        /// <summary> a torus about z: R the radius of the centre circle, r of the tube </summary>
        public sealed class TorusImplicit : BoundedImplicitFunction3d
        {
            public double R = 1, r = 0.4;
            public AxisAlignedBox3d Bounds() => new AxisAlignedBox3d(new Vector3d(-R - r - 0.3, -R - r - 0.3, -r - 0.3), new Vector3d(R + r + 0.3, R + r + 0.3, r + 0.3));
            public double Value(ref Vector3d p) { double q = Math.Sqrt(p.x * p.x + p.y * p.y) - R; return Math.Sqrt(q * q + p.z * p.z) - r; }
        }

        /// <summary> the principal curvatures of the torus at a point of it (the tube's 1 / r and cos / (R + r cos)) </summary>
        public static (double k1, double k2) TorusCurvatures(TorusImplicit t, Vector3d p)
        {
            double rho = Math.Sqrt(p.x * p.x + p.y * p.y), c = (rho - t.R) / t.r;
            double a = 1 / t.r, b = c / (t.R + t.r * c);
            return (Math.Max(a, b), Math.Min(a, b));
        }

        /// <summary> MarchingCubes of the torus (closed, manifold) </summary>
        public static DMesh3 ContouredTorus(TorusImplicit t, double cubeSize)
        {
            var mc = new MarchingCubes { Implicit = t, Bounds = t.Bounds(), CubeSize = cubeSize };
            mc.Generate();
            return mc.Mesh;
        }

        public static bool Finite(DMesh3 m) => m.VertexIndices().All(v => { Vector3d p = m.GetVertex(v); return IsFinite(p.x) && IsFinite(p.y) && IsFinite(p.z); });
        public static bool IsFinite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
    }
}
