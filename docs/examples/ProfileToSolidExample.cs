using System;
using System.Linq;
using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// A 2D profile to a solid (stabilisation scenario S3): a quality 2D mesh of a profile with a hole and a notch
    /// (QualityMesh2), extruded to a closed solid (MeshExtrudeMesh), cut and joined with a box through a side wall
    /// (ExactMeshBoolean), and improved by the crease-keeping quality pass (RemeshQualityPass); CertifiedRemesh gives a certified
    /// remesh of such a solid (CertifiedRemesher, stabilisation scenario S8). Each 3D step's result is a
    /// clean solid (MeshRobustRepair.NotCleanReason empty); check it the same way after a step of your own.
    /// The sizes are absolute (a profile of 10 x 6 units, triangles of at most 0.5): scale maxArea and the cutters with the
    /// profile. The profile lies in the plane z = baseZ; for another plane, transform the solid afterwards.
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
        /// The 2D mesh extruded to a closed solid from z = baseZ to baseZ + height: the mesh's triangles become the bottom
        /// (turned to face down), an offset copy the top, and the boundary loops are stitched into the walls. Null if a loop
        /// could not be stitched. The 2D triangles must be counter-clockwise (QualityMesh2's are) and height positive, else the
        /// solid is inside out. Isolated vertices (duplicate or stray input points, ConstrainedMesh2.ToDMesh3) are removed first.
        /// </summary>
        public static DMesh3 Extrude(ConstrainedMesh2 mesh2, double height, double baseZ = 0)
        {
            if (!(height > 0) || double.IsInfinity(height)) throw new ArgumentOutOfRangeException(nameof(height), "must be positive and finite");
            DMesh3 m = mesh2.ToDMesh3(labelsAsGroups: false);
            MeshEditor.RemoveUnusedVertices(m);
            foreach (int v in m.VertexIndices().ToList()) {
                Vector3d p = m.GetVertex(v);
                m.SetVertex(v, new Vector3d(p.x, p.y, baseZ));
            }
            var extrude = new MeshExtrudeMesh(m) { ExtrudedPositionF = (p, normal, i) => new Vector3d(p.x, p.y, baseZ + height) };
            return extrude.Extrude() ? m : null;
        }

        /// <summary> a box through the right wall: x 8.5 to 11.5, y 1 to 3, z 0.5 to 3 (the profile solid is 2 high) </summary>
        public static DMesh3 Cutter()
        {
            return new TrivialBox3Generator { Box = new Box3d(new Vector3d(10, 2, 1.75), new Vector3d(1.5, 1, 1.25)) }.Generate().MakeDMesh();
        }

        /// <summary> a box flush with the solid's front wall (y = 0) and top (z = 2): x 7 to 9, y 0 to 2, z 1 to 2 </summary>
        public static DMesh3 FlushCutter()
        {
            return new TrivialBox3Generator { Box = new Box3d(new Vector3d(8, 1, 1.5), new Vector3d(1, 1, 0.5)) }.Generate().MakeDMesh();
        }

        /// <summary> an exact Boolean; on failure the result is null and error says why (the ExactMeshBoolean's Status and Error) </summary>
        public static DMesh3 Boolean(DMesh3 solid, DMesh3 cutter, ExactMeshBoolean.Operations op, out string error)
        {
            var b = new ExactMeshBoolean(solid, cutter, op);
            bool ok = b.Compute();
            error = ok ? null : b.Status + ": " + b.Error;
            return ok ? b.Result : null;
        }

        /// <summary>
        /// The crease-keeping quality pass on a copy of the solid, within a band of relativeDeviation times its diagonal; the
        /// solid itself is the reference and stays unchanged. Check the result's Status (InvalidInput: nothing done, see Error).
        /// </summary>
        public static RemeshQualityResult Improve(DMesh3 solid, out DMesh3 improved, double relativeDeviation = 1e-3)
        {
            improved = new DMesh3(solid);
            var pass = new RemeshQualityPass(improved, solid) { MaxDeviation = relativeDeviation * solid.CachedBounds.DiagonalLength };
            return pass.Compute();
        }

        /// <summary>
        /// A certified remesh of a solid (stabilisation scenario S8): samples on its surface with a largest Delaunay ball radius of
        /// relativeRadius times its diagonal, which is also the distance bound both ways. Only a Certified result is guaranteed
        /// (homeomorphic to the input, within the radius both ways, closed, manifold, oriented like it); null otherwise, with the
        /// status and the reason (the remesher's Error, or the violations left) in error. The input is not changed.
        /// </summary>
        public static DMesh3 CertifiedRemesh(DMesh3 solid, out string error, double relativeRadius = 1.0 / 24)
        {
            if (solid == null) throw new ArgumentNullException(nameof(solid));
            var remesher = new CertifiedRemesher { MaxBallRadius = relativeRadius * solid.CachedBounds.DiagonalLength };
            remesher.Compute(solid);
            if (remesher.Status == CertifiedRemesher.ResultStatus.Certified) { error = null; return remesher.Result; }
            error = remesher.Status + ": " + (remesher.Error ?? (remesher.Violations.Total + " violations left"));
            return null;
        }

        /// <summary> the whole chain: the profile with the box cut out of its side wall, improved; null and the reason on a failure </summary>
        public static DMesh3 Run(out string error)
        {
            ConstrainedTriangulation2Result mesh2 = MeshProfile(Profile());
            if (mesh2.Status != Triangulation2Status.Success) { error = "2D mesh: " + mesh2.Status; return null; }
            DMesh3 solid = Extrude(mesh2.Mesh, 2);
            if (solid == null) { error = "extrusion: a boundary loop could not be stitched"; return null; }
            DMesh3 cut = Boolean(solid, Cutter(), ExactMeshBoolean.Operations.Difference, out error);
            if (cut == null) return null;
            RemeshQualityResult q = Improve(cut, out DMesh3 improved);
            if (q.Status != RemeshQualityStatus.Improved && q.Status != RemeshQualityStatus.Unchanged) { error = "quality pass: " + q.Status + " " + q.Error; return null; }
            error = MeshRobustRepair.NotCleanReason(improved);
            return error == "" ? improved : null;
        }
    }
}
