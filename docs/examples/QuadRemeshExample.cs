using System.IO;
using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// Quad-dominant remeshing (QuadRemesher) producing a DPolyMesh and round-tripping whole quad faces via PolyMeshIO.
    /// </summary>
    public static class QuadRemeshExample
    {
        /// <summary>
        /// Quad-remeshes a subdivided sphere to a target edge length and round-trips the resulting DPolyMesh through OBJ.
        /// </summary>
        public static QuadRemesher Run(out DPolyMesh roundTripped)
        {
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 10 }.Generate().MakeDMesh();

            var qr = new QuadRemesher(sphere) {
                TargetEdgeLength = 0.45
            };
            if (qr.Compute() != QuadRemeshStatus.Success) {
                roundTripped = null;
                return qr;
            }

            using (var sw = new StringWriter()) {
                IOWriteResult wr = PolyMeshIO.WriteOBJ(sw, qr.Result);
                if (wr.code != IOCode.Ok)
                    throw new IOException($"WriteOBJ failed: {wr.code} {wr.message}");
                using (var sr = new StringReader(sw.ToString())) {
                    IOReadResult rr = PolyMeshIO.ReadOBJ(sr, ReadOptions.Defaults, out roundTripped);
                    if (rr.code != IOCode.Ok)
                        throw new IOException($"ReadOBJ failed: {rr.code} {rr.message}");
                }
            }
            return qr;
        }

        /// <summary>
        /// Quad-remeshes a Boolean result: a box with a through hole (ExactMeshBoolean Difference of a box and a cylinder). The raw result has
        /// long cap fans and slivers, edges well above TargetEdgeLength; the remesher refines a copy of a closed input like this when its first run
        /// leaves a hole, so Success means a closed quad mesh here. A closed input whose result still has a hole reports NoFaces (Result is then
        /// the open mesh, Error the reason): test the status, not only Result.
        /// </summary>
        public static QuadRemesher BooleanResult()
        {
            DMesh3 box = new GridBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(Vector3d.Zero, Vector3d.One)), EdgeVertices = 4 }.Generate().MakeDMesh();
            DMesh3 cylinder = new CappedCylinderGenerator() { BaseRadius = 0.25f, TopRadius = 0.25f, Height = 1.5f, Slices = 24, NoSharedVertices = false }.Generate().MakeDMesh();
            MeshTransforms.Translate(cylinder, new Vector3d(0.5, -0.25, 0.5));      // the generator's axis is y, from 0 to the height

            var boolean = new ExactMeshBoolean(box, cylinder, ExactMeshBoolean.Operations.Difference);
            if (!boolean.Compute())
                return null;

            var qr = new QuadRemesher(boolean.Result) { TargetEdgeLength = 0.1, PreserveCreases = true };
            // if qr.Status is not Success, qr.Error says why: no face at all, or the faces of the closed input do not close up (Result is then the open mesh)
            qr.Compute();
            return qr;
        }

        /// <summary>
        /// The chain of scenario S4 (#1786): a Boolean result with a crease curve (two overlapping spheres, united) whose edges are already well below the quad target has its cross field computed on its own, and the quad remesher gets that field. The field belongs to
        /// the mesh it was computed on, so the remesher cannot run a second time on a refined copy (it does that for its own field): give it a mesh whose edges are well below the
        /// target, as here (this holds for this input; a coarse Boolean result can still end in NoFaces with a given Field, #2094), or leave Field null and let it refine a coarse closed input itself. Success on a closed input means a closed result; NoFaces says why not.
        /// </summary>
        public static QuadRemesher CrossFieldThenQuads(out CrossField field)
        {
            // two overlapping spheres with edges (about 0.06) well below the quad target 0.1: the union has a crease curve along the intersection
            DMesh3 a = new Sphere3Generator_NormalizedCube() { Radius = 0.6, EdgeVertices = 16 }.Generate().MakeDMesh();
            DMesh3 b = new Sphere3Generator_NormalizedCube() { Radius = 0.5, EdgeVertices = 16 }.Generate().MakeDMesh();
            MeshTransforms.Translate(b, new Vector3d(0.7, 0.2, 0.1));
            var union = new ExactMeshBoolean(a, b, ExactMeshBoolean.Operations.Union);
            field = null;
            if (!union.Compute())
                return null;

            DMesh3 mesh = union.Result;
            field = new CrossField(mesh) { AlignCreases = true, CreaseAngleDegrees = 30 };
            field.Compute();
            if (!field.Success)
                return null;
            var qr = new QuadRemesher(mesh) { TargetEdgeLength = 0.1, PreserveCreases = true, Field = field };
            qr.Compute();
            return qr;
        }
    }
}
