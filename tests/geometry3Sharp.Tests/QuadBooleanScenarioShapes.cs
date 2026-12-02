using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The procedural inputs of scenario S4 of #1786 (a quad remesh of a Boolean result): ExactMeshBoolean results of simple solids, built with
    /// correctly rounded sine and cosine (PortableMath) so that the inputs are the same bits on every platform. The Boolean is only the input
    /// generator. Cached: each shape is computed once per test run, callers get a copy.
    /// </summary>
    internal static class QuadBooleanScenarioShapes
    {
        internal static readonly string[] Names = { "box-cyl", "spheres", "plate", "tee" };

        /// <summary>
        /// the shapes of the second half of S4: Boolean results with small dihedral angles and thin strips (quad remeshing them is the hard case): "twin-box" is the union of a unit box
        /// and a copy of it turned by 3 degrees about z (3 degree creases and slivers along the overlapping faces), "wedge" the unit box minus a box turned by 10 degrees (a 10 degree
        /// dihedral and a wedge of small angle at its edge), "strip" a plate with a through slot that leaves a strip of 0.01 along one side
        /// </summary>
        internal static readonly string[] ThinNames = { "twin-box", "wedge", "strip" };

        static readonly Dictionary<string, DMesh3> cache = new Dictionary<string, DMesh3>();

        /// <summary> the quad target edge length of a shape (the shapes are of size about 1) </summary>
        internal static double TargetOf(string name) { return name == "plate" ? 0.08 : 0.1; }

        /// <summary> the Euler characteristic of a closed shape: 2 for the genus 0 ones, 0 for the box with a through hole, -2 for the plate with two </summary>
        internal static int EulerOf(string name) { return name == "box-cyl" || name == "strip" ? 0 : name == "plate" ? -2 : 2; }

        internal static DMesh3 Shape(string name)
        {
            lock (cache) {
                DMesh3 m;
                if (!cache.TryGetValue(name, out m)) { m = Build(name); cache[name] = m; }
                return new DMesh3(m);
            }
        }

        static DMesh3 Build(string name)
        {
            switch (name) {
                case "box-cyl":     // a unit box with a through hole along z
                    return Boolean(Box(Vector3d.Zero, Vector3d.One, 6), Cylinder(new Vector3d(0.5, 0.5, -0.25), new Vector3d(0.5, 0.5, 1.25), 0.25, 32, 4), ExactMeshBoolean.Operations.Difference);
                case "spheres":     // the union of two offset spheres
                    return Boolean(Sphere(Vector3d.Zero, 0.6, 12), Sphere(new Vector3d(0.7, 0.2, 0.1), 0.5, 12), ExactMeshBoolean.Operations.Union);
                case "plate": {     // a plate with two holes of different radii
                    DMesh3 p = Box(Vector3d.Zero, new Vector3d(2, 1, 0.25), 9);
                    p = Boolean(p, Cylinder(new Vector3d(0.5, 0.5, -0.2), new Vector3d(0.5, 0.5, 0.45), 0.2, 24, 2), ExactMeshBoolean.Operations.Difference);
                    return Boolean(p, Cylinder(new Vector3d(1.4, 0.5, -0.2), new Vector3d(1.4, 0.5, 0.45), 0.25, 24, 2), ExactMeshBoolean.Operations.Difference);
                }
                case "twin-box": {  // a unit box united with its copy turned by 3 degrees about z (about its centre)
                    DMesh3 a = Box(new Vector3d(-0.5, -0.5, -0.5), new Vector3d(0.5, 0.5, 0.5), 5);
                    return Boolean(a, TurnedAboutZ(a, 3, Vector3d.Zero), ExactMeshBoolean.Operations.Union);
                }
                case "wedge": {     // a unit box minus a box turned by 10 degrees about z at x = 0.2: a 10 degree dihedral and its small-angle wedge at the edges
                    DMesh3 a = Box(new Vector3d(-0.5, -0.5, -0.5), new Vector3d(0.5, 0.5, 0.5), 5);
                    DMesh3 b = TurnedAboutZ(Box(new Vector3d(0.2, -1, -1), new Vector3d(2, 1, 1), 3), 10, new Vector3d(0.2, 0, 0));
                    return Boolean(a, b, ExactMeshBoolean.Operations.Difference);
                }
                case "strip": {     // a plate with a through slot that leaves a strip of 0.01 along one side
                    DMesh3 a = Box(new Vector3d(-1, -0.5, -0.15), new Vector3d(1, 0.5, 0.15), 9);
                    return Boolean(a, Box(new Vector3d(-0.5, -0.49, -1), new Vector3d(0.5, 0.49, 1), 3), ExactMeshBoolean.Operations.Difference);
                }
                case "tee":         // a T-junction of two cylinders
                    return Boolean(Cylinder(new Vector3d(-1, 0, 0), new Vector3d(1, 0, 0), 0.3, 32, 8), Cylinder(Vector3d.Zero, new Vector3d(0, 0, 1), 0.2, 24, 4), ExactMeshBoolean.Operations.Union);
            }
            throw new ArgumentException(name);
        }

        /// <summary> a copy turned by degrees about the axis z through center (PortableMath sine and cosine: the same bits on every platform) </summary>
        static DMesh3 TurnedAboutZ(DMesh3 m, double degrees, Vector3d center)
        {
            double a = degrees * Math.PI / 180, c = PortableMath.Cos(a), s = PortableMath.Sin(a);
            var r = new DMesh3(m);
            foreach (int v in r.VertexIndices().ToList()) {
                Vector3d p = r.GetVertex(v) - center;
                r.SetVertex(v, center + new Vector3d(c * p.x - s * p.y, s * p.x + c * p.y, p.z));
            }
            return r;
        }

        static DMesh3 Boolean(DMesh3 a, DMesh3 b, ExactMeshBoolean.Operations op)
        {
            var eb = new ExactMeshBoolean(a, b, op);
            Assert.True(eb.Compute(), "the Boolean of the input: " + eb.Status);
            return eb.Result;
        }

        internal static DMesh3 Box(Vector3d lo, Vector3d hi, int edgeVertices)
        {
            return new GridBox3Generator { Box = new Box3d(new AxisAlignedBox3d(lo, hi)), EdgeVertices = edgeVertices }.Generate().MakeDMesh();
        }

        internal static DMesh3 Sphere(Vector3d c, double r, int edgeVertices)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube { Radius = r, EdgeVertices = edgeVertices }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, c);
            return m;
        }

        /// <summary> a closed capped cylinder of radius r from a to b: n slices, rings + 1 rings along the axis, a fan of n triangles on each cap </summary>
        internal static DMesh3 Cylinder(Vector3d a, Vector3d b, double r, int n, int rings)
        {
            Vector3d ax = (b - a).Normalized;
            Vector3d u = Math.Abs(ax.x) < 0.9 ? Vector3d.AxisX : Vector3d.AxisY;
            u = (u - u.Dot(ax) * ax).Normalized;
            Vector3d w = ax.Cross(u);
            var m = new DMesh3();
            var ring = new int[rings + 1, n];
            for (int j = 0; j <= rings; ++j) {
                Vector3d c = a + (b - a) * ((double)j / rings);
                for (int i = 0; i < n; ++i) {
                    double t = 2 * Math.PI * i / n;
                    ring[j, i] = m.AppendVertex(c + r * (PortableMath.Cos(t) * u + PortableMath.Sin(t) * w));
                }
            }
            for (int j = 0; j < rings; ++j)
                for (int i = 0; i < n; ++i) {
                    int i1 = (i + 1) % n;
                    m.AppendTriangle(ring[j, i], ring[j, i1], ring[j + 1, i1]);
                    m.AppendTriangle(ring[j, i], ring[j + 1, i1], ring[j + 1, i]);
                }
            int ca = m.AppendVertex(a), cb = m.AppendVertex(b);
            for (int i = 0; i < n; ++i) {
                int i1 = (i + 1) % n;
                m.AppendTriangle(ca, ring[0, i1], ring[0, i]);
                m.AppendTriangle(cb, ring[rings, i], ring[rings, i1]);
            }
            return m;
        }

        /// <summary> a hash of the polygon mesh: counts, faces and the vertex bits (divided by an exact scale) </summary>
        internal static ulong Hash(DPolyMesh r, double scale = 1)
        {
            ulong h = 14695981039346656037UL;
            Action<ulong> add = x => { h ^= x; h *= 1099511628211UL; };
            add((ulong)r.VertexCount); add((ulong)r.FaceCount);
            foreach (int o in r.FaceOffsets) add((ulong)o);
            foreach (int i in r.FaceIndices) add((ulong)i);
            for (int v = 0; v < r.VertexCount; ++v) {
                Vector3d p = r.GetVertex(v) / scale;
                add((ulong)BitConverter.DoubleToInt64Bits(p.x)); add((ulong)BitConverter.DoubleToInt64Bits(p.y)); add((ulong)BitConverter.DoubleToInt64Bits(p.z));
            }
            return h;
        }

        /// <summary> the contract of a closed result: valid, finite, manifold, no boundary, the expected Euler characteristic, at most hexagons </summary>
        internal static PolyMeshMetrics AssertClosed(QuadRemesher qr, int euler, string what)
        {
            Assert.True(qr.Status == QuadRemeshStatus.Success, what + ": " + qr.Status + " " + qr.Error);
            DPolyMesh r = qr.Result;
            Assert.True(r != null && r.FaceCount > 0, what);
            Assert.True(r.Validate().IsValid, what + " " + r.Validate());
            for (int v = 0; v < r.VertexCount; ++v) Assert.True(r.GetVertex(v).IsFinite, what + ": a vertex is not finite");
            PolyMeshMetrics pm = PolyMeshMetrics.Compute(r);
            Assert.True(pm.IsManifold, what + ": not manifold");
            Assert.True(pm.BoundaryVertices == 0, what + ": " + pm.BoundaryVertices + " boundary vertices");
            Assert.True(pm.EulerCharacteristic == euler, what + ": Euler characteristic " + pm.EulerCharacteristic);
            Assert.True(pm.MaxSides <= 6, what + ": " + pm.MaxSides + " sides");
            return pm;
        }
    }
}
