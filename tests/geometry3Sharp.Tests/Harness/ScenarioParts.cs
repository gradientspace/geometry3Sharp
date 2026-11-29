using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Procedural parts and the step contract of the dogfood scenarios (#1786): every step of a chain is checked for the
    /// expected status, finite coordinates and, where the step promises a solid, MeshRobustRepair.NotCleanReason == "".
    /// </summary>
    public static class ScenarioParts
    {
        public static DMesh3 Box(Vector3d lo, Vector3d hi) =>
            new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(lo, hi)) }.Generate().MakeDMesh();

        /// <summary> closed cylinder along z with centre (cx, cy), z in [z0, z1], built in doubles (CappedCylinderGenerator takes floats) </summary>
        public static DMesh3 Cylinder(double cx, double cy, double z0, double z1, double r, int slices)
        {
            var m = new DMesh3();
            int bc = m.AppendVertex(new Vector3d(cx, cy, z0)), tc = m.AppendVertex(new Vector3d(cx, cy, z1));
            var lo = new int[slices];
            var hi = new int[slices];
            for (int i = 0; i < slices; ++i) {
                double a = 2 * Math.PI * i / slices;
                lo[i] = m.AppendVertex(new Vector3d(cx + r * Math.Cos(a), cy + r * Math.Sin(a), z0));
                hi[i] = m.AppendVertex(new Vector3d(cx + r * Math.Cos(a), cy + r * Math.Sin(a), z1));
            }
            for (int i = 0; i < slices; ++i) {
                int j = (i + 1) % slices;
                m.AppendTriangle(bc, lo[j], lo[i]);
                m.AppendTriangle(tc, hi[i], hi[j]);
                m.AppendTriangle(lo[i], lo[j], hi[j]);
                m.AppendTriangle(lo[i], hi[j], hi[i]);
            }
            return m;
        }

        public static DMesh3 Sphere(Vector3d c, double r, int edgeVertices)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = r, EdgeVertices = edgeVertices }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, c);
            return m;
        }

        /// <summary> a copy of m rotated by deg degrees about the axis through c </summary>
        public static DMesh3 Rotated(DMesh3 m, Vector3d c, Vector3d axis, double deg)
        {
            Matrix3d R = Matrix3d.AxisAngleD(axis.Normalized, deg);
            var o = new DMesh3(m);
            foreach (int v in o.VertexIndices())
                o.SetVertex(v, R * (o.GetVertex(v) - c) + c);
            return o;
        }

        public static DMesh3 Translated(DMesh3 m, Vector3d t)
        {
            var o = new DMesh3(m);
            MeshTransforms.Translate(o, t);
            return o;
        }

        /// <summary> the step contract: a result, finite, and (solid) clean </summary>
        public static void AssertStep(string step, DMesh3 result, bool solid = true)
        {
            Assert.True(result != null, step + ": no result");
            Assert.True(result.TriangleCount > 0, step + ": empty");
            Assert.True(Invariance.AllFinite(result), step + ": non-finite coordinates");
            if (solid)
                Assert.True(MeshRobustRepair.NotCleanReason(result) == "", step + ": " + MeshRobustRepair.NotCleanReason(result));
        }

        /// <summary> the names of Similarity.All() without the ones in except (members blocked by an open issue) </summary>
        public static IEnumerable<object[]> NamesExcept(params string[] except) =>
            Similarity.All().Where(s => except.Contains(s.Name) == false).Select(s => new object[] { s.Name });

        /// <summary> runs f with the library's parallel loops serial on this thread (parallel == serial checks) </summary>
        public static T Serial<T>(Func<T> f)
        {
            bool before = gParallel.SerialOnThisThread;
            gParallel.SerialOnThisThread = true;
            try {
                return f();
            } finally {
                gParallel.SerialOnThisThread = before;
            }
        }
    }
}
