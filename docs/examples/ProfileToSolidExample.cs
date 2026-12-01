using System;
using System.Linq;
using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// A 2D profile to a solid (stabilisation scenario S3): a quality 2D mesh of a profile with a hole and a notch
    /// (QualityMesh2), extruded to a closed solid (MeshExtrudeMesh), cut and joined with a box through a side wall
    /// (ExactMeshBoolean), and improved by the crease-keeping quality pass (RemeshQualityPass). Each step's result is a
    /// clean solid (MeshRobustRepair.NotCleanReason empty); check it the same way after a step of your own.
    /// </summary>
    public static class ProfileToSolidExample
    {
        /// <summary>
        /// The profile, 10 x 6 units: an outer ring with a 2 x 3 notch in its top edge (a concave part) and a hole, a 24-gon
        /// of radius 1 around (2, 3).
        /// </summary>
        public static ConstrainedMesh2Input Profile()
        {
            var input = new ConstrainedMesh2Input();
            Vector2d[] outer = {
                new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 6), new Vector2d(6, 6),
                new Vector2d(6, 3), new Vector2d(4, 3), new Vector2d(4, 6), new Vector2d(0, 6) };
            input.Points.AddRange(outer);
            input.Rings.Add(new Mesh2Ring(Enumerable.Range(0, outer.Length).ToArray()));
            int first = input.Points.Count, n = 24;
            for (int i = 0; i < n; ++i) {
                double a = 2 * Math.PI * i / n;
                input.Points.Add(new Vector2d(2 + Math.Cos(a), 3 + Math.Sin(a)));
            }
            input.Rings.Add(new Mesh2Ring(Enumerable.Range(first, n).ToArray(), hole: true));
            return input;
        }

        /// <summary> the quality mesh of a profile: angles of at least 25 degrees, triangles of at most maxArea </summary>
        public static ConstrainedTriangulation2Result MeshProfile(ConstrainedMesh2Input profile, double maxArea = 0.5)
        {
            return new QualityMesh2 { MinAngle = 25, MaxArea = maxArea }.Compute(profile);
        }

        /// <summary>
        /// The 2D mesh extruded to a closed solid from z = baseZ to baseZ + height (height &gt; 0): the mesh's triangles
        /// become the bottom (turned to face down), an offset copy the top, and the boundary loops are stitched into the walls.
        /// </summary>
        public static DMesh3 Extrude(ConstrainedMesh2 mesh2, double height, double baseZ = 0)
        {
            DMesh3 m = mesh2.ToDMesh3(labelsAsGroups: false);
            foreach (int v in m.VertexIndices().ToList()) {
                Vector3d p = m.GetVertex(v);
                m.SetVertex(v, new Vector3d(p.x, p.y, baseZ));
            }
            var extrude = new MeshExtrudeMesh(m) { ExtrudedPositionF = (p, normal, i) => new Vector3d(p.x, p.y, baseZ + height) };
            if (extrude.Extrude() == false) throw new InvalidOperationException("a boundary loop could not be stitched");
            return m;
        }

        /// <summary> a box through the right wall: x 8.5 to 11.5, y 1 to 3, z 0.5 to 3 (the profile solid is 2 high) </summary>
        public static DMesh3 Cutter()
        {
            return new TrivialBox3Generator { Box = new Box3d(new Vector3d(10, 2, 1.75), new Vector3d(1.5, 1, 1.25)) }.Generate().MakeDMesh();
        }

        /// <summary> an exact Boolean; null if it fails (then see Status and Error of the ExactMeshBoolean) </summary>
        public static DMesh3 Boolean(DMesh3 solid, DMesh3 cutter, ExactMeshBoolean.Operations op)
        {
            var b = new ExactMeshBoolean(solid, cutter, op);
            return b.Compute() ? b.Result : null;
        }

        /// <summary>
        /// The crease-keeping quality pass on a copy of the solid, within a band of relativeDeviation times its diagonal; the
        /// solid itself is the reference and stays unchanged.
        /// </summary>
        public static RemeshQualityResult Improve(DMesh3 solid, out DMesh3 improved, double relativeDeviation = 1e-3)
        {
            improved = new DMesh3(solid);
            var pass = new RemeshQualityPass(improved, solid) { MaxDeviation = relativeDeviation * solid.CachedBounds.DiagonalLength };
            return pass.Compute();
        }

        /// <summary> the whole chain: the profile with the box cut out of its side wall, improved </summary>
        public static DMesh3 Run()
        {
            ConstrainedTriangulation2Result mesh2 = MeshProfile(Profile());
            if (mesh2.Status != Triangulation2Status.Success) return null;
            DMesh3 solid = Extrude(mesh2.Mesh, 2);
            DMesh3 cut = Boolean(solid, Cutter(), ExactMeshBoolean.Operations.Difference);
            if (cut == null) return null;
            Improve(cut, out DMesh3 improved);
            return MeshRobustRepair.NotCleanReason(improved) == "" ? improved : null;
        }
    }
}
