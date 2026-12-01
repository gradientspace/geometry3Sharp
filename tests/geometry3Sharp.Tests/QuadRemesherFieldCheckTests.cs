using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786 (API pass): a CrossField and a QuadRemesher reported Success before they had run, so QuadRemesher took a Field whose
    /// Compute() was never called and failed a stage later as PositionFieldFailed ("no vertex has a field") with FieldStatus Success;
    /// a Field of another mesh was not refused; options that drop a constraint or a filter silently (CrossField.ConstraintWeight 0 or
    /// NaN, QuadRemesher.MismatchLimit NaN, ...) gave a result instead of a refusal; MeshPrincipalCurvature reported a vertex whose
    /// normals cancel as valid with zero directions. Uses only members that exist before the fix (the new status values are tested in
    /// QuadRemesherNotComputedTests).
    /// </summary>
    public class QuadRemesherFieldCheckTests
    {
        [Fact]
        public void FreshInstances_AreNotSuccess()
        {
            DMesh3 m = CrossFieldShapes.UnitSphere();
            Assert.False(new CrossField(m).Success);
            Assert.False(new QuadRemesher(m).Success);
        }

        // Guide claim: remeshing-and-deformation#quad
        [Fact]
        public void AFieldThatWasNotComputed_IsFieldFailed()
        {
            DMesh3 m = CrossFieldShapes.UnitSphere();
            var qr = new QuadRemesher(m) { Field = new CrossField(m), TargetEdgeLength = 0.25 };
            Assert.Equal(QuadRemeshStatus.FieldFailed, qr.Compute());
            Assert.Contains("not computed", qr.Error);
            Assert.NotEqual(CrossFieldStatus.Success, qr.FieldStatus);
            Assert.Null(qr.Result);
        }

        [Fact]
        public void AFieldOfAnotherMesh_IsInvalidInput()
        {
            // a field of a mesh with other vertex ids: indexing it by the ids of Mesh read the wrong vertices (or past its arrays)
            DMesh3 m = CrossFieldShapes.UnitSphere();
            var other = new CrossField(CrossFieldShapes.SphereCap());
            Assert.Equal(CrossFieldStatus.Success, other.Compute());
            var qr = new QuadRemesher(m) { Field = other, TargetEdgeLength = 0.25 };
            Assert.Equal(QuadRemeshStatus.InvalidInput, qr.Compute());
            Assert.Contains("another mesh", qr.Error);
            Assert.Null(qr.Result);
            // its own field, and the field of a copy (the same ids and triangles), are taken and give the same quads
            var own = new CrossField(m);
            Assert.Equal(CrossFieldStatus.Success, own.Compute());
            qr.Field = own;
            Assert.Equal(QuadRemeshStatus.Success, qr.Compute());
            var copy = new CrossField(new DMesh3(m));
            Assert.Equal(CrossFieldStatus.Success, copy.Compute());
            var qc = new QuadRemesher(m) { Field = copy, TargetEdgeLength = 0.25 };
            Assert.Equal(QuadRemeshStatus.Success, qc.Compute());
            Assert.Equal(qr.Result.VertexCount, qc.Result.VertexCount);
            Assert.Equal(qr.Result.FaceCount, qc.Result.FaceCount);
            // the same vertex ids but a triangle less
            DMesh3 holed = new DMesh3(m);
            holed.RemoveTriangle(holed.TriangleIndices().First(), false, false);
            var fh = new CrossField(holed);
            Assert.Equal(CrossFieldStatus.Success, fh.Compute());
            Assert.Equal(QuadRemeshStatus.InvalidInput, new QuadRemesher(m) { Field = fh, TargetEdgeLength = 0.25 }.Compute());
            // the same counts and ids but one edge flipped (two triangles rewired): other topology
            DMesh3 flipped = new DMesh3(m);
            int e = flipped.EdgeIndices().First(eid => !flipped.IsBoundaryEdge(eid));
            Assert.Equal(MeshResult.Ok, flipped.FlipEdge(e, out DMesh3.EdgeFlipInfo _));
            Assert.Equal(m.TriangleCount, flipped.TriangleCount); Assert.Equal(m.MaxVertexID, flipped.MaxVertexID);
            var ff = new CrossField(flipped);
            Assert.Equal(CrossFieldStatus.Success, ff.Compute());
            var qf = new QuadRemesher(m) { Field = ff, TargetEdgeLength = 0.25 };
            Assert.Equal(QuadRemeshStatus.InvalidInput, qf.Compute());
            Assert.Contains("another mesh", qf.Error);
            // a copy with moved vertices (the same topology) carries the field
            DMesh3 moved = new DMesh3(m);
            foreach (int v in moved.VertexIndices()) moved.SetVertex(v, 1.01 * moved.GetVertex(v));
            var fm = new CrossField(moved);
            Assert.Equal(CrossFieldStatus.Success, fm.Compute());
            Assert.Equal(QuadRemeshStatus.Success, new QuadRemesher(m) { Field = fm, TargetEdgeLength = 0.25 }.Compute());
        }

        // the bounds of the option checks are valid values: MiddleRegularization 1e-6, MismatchLimit +infinity (no filter), CollapseLength 0,
        // a negative SizeAdaptationMinGain (the size field may raise the curl), MaxFaceSides 3, Sweeps 0
        [Fact]
        public void QuadRemesher_BoundaryValues_AreAccepted()
        {
            var qr = new QuadRemesher(CrossFieldShapes.UnitSphere()) { TargetEdgeLength = 0.25, MiddleRegularization = 1e-6, MismatchLimit = double.PositiveInfinity,
                CollapseLength = 0, SizeAdaptationMinGain = -0.5, MaxFaceSides = 3, Sweeps = 0 };
            QuadRemeshStatus status = qr.Compute();
            Assert.NotEqual(QuadRemeshStatus.InvalidInput, status);
            Assert.Equal(status, qr.Status);
        }

        // Guide claim: remeshing-and-deformation#quad
        [Theory]
        [InlineData("MaxFaceSides", 2)]
        [InlineData("Sweeps", -1)]
        [InlineData("MiddleRegularization", double.NaN)]
        [InlineData("MiddleRegularization", 1e-7)]
        [InlineData("MismatchLimit", double.NaN)]
        [InlineData("MismatchLimit", -0.1)]
        [InlineData("CollapseLength", double.NaN)]
        [InlineData("CollapseLength", -0.1)]
        [InlineData("SizeAdaptationMinGain", double.NaN)]
        public void QuadRemesher_InvalidOption_IsInvalidInputNamingIt(string option, double value)
        {
            var qr = new QuadRemesher(CrossFieldShapes.UnitSphere()) { TargetEdgeLength = 0.25 };
            switch (option) {
                case "MaxFaceSides": qr.MaxFaceSides = (int)value; break;
                case "Sweeps": qr.Sweeps = (int)value; break;
                case "MiddleRegularization": qr.MiddleRegularization = value; break;
                case "MismatchLimit": qr.MismatchLimit = value; break;
                case "CollapseLength": qr.CollapseLength = value; break;
                case "SizeAdaptationMinGain": qr.SizeAdaptationMinGain = value; break;
            }
            Assert.Equal(QuadRemeshStatus.InvalidInput, qr.Compute());
            Assert.Contains(option, qr.Error);
            Assert.Null(qr.Result);
        }

        [Theory]
        [InlineData("ConstraintWeight", 0.0)]
        [InlineData("ConstraintWeight", -1.0)]
        [InlineData("ConstraintWeight", double.NaN)]
        [InlineData("ConstraintWeight", double.PositiveInfinity)]
        [InlineData("CurvatureAlignment", -0.5)]
        [InlineData("CurvatureAlignment", double.NaN)]
        [InlineData("CurvatureAlignment", double.PositiveInfinity)]
        [InlineData("Tolerance", double.NaN)]
        [InlineData("Tolerance", -1e-4)]
        [InlineData("CreaseAngleDegrees", double.NaN)]
        [InlineData("CreaseAngleDegrees", 181.0)]
        public void CrossField_InvalidOption_IsRefusedNamingIt(string option, double value)
        {
            // an open patch: with AlignBoundary the boundary term is used, so a weight of 0 or NaN dropped it (a Success without alignment)
            var cf = new CrossField(CrossFieldShapes.OpenPatch());
            switch (option) {
                case "ConstraintWeight": cf.ConstraintWeight = value; break;
                case "CurvatureAlignment": cf.CurvatureAlignment = value; break;
                case "Tolerance": cf.Tolerance = value; break;
                case "CreaseAngleDegrees": cf.CreaseAngleDegrees = value; break;
            }
            cf.Compute();
            Assert.False(cf.Success);
            Assert.Contains(option, cf.Error);
            Assert.False(cf.Converged);
            // the instance computes again once the option is valid, as a fresh one
            var fresh = new CrossField(CrossFieldShapes.OpenPatch());
            Assert.Equal(CrossFieldStatus.Success, fresh.Compute());
            cf.ConstraintWeight = fresh.ConstraintWeight; cf.CurvatureAlignment = fresh.CurvatureAlignment;
            cf.Tolerance = fresh.Tolerance; cf.CreaseAngleDegrees = fresh.CreaseAngleDegrees;
            Assert.Equal(CrossFieldStatus.Success, cf.Compute());
            foreach (int v in cf.Mesh.VertexIndices())
                for (int k = 0; k < 4; ++k)
                    Assert.Equal(fresh.VertexDirection(v, k), cf.VertexDirection(v, k));
        }

        // two triangles back to back at vertex 0 (a corner of 90 degrees each, normals +z and -z): the angle weighted normal of
        // vertex 0 is exactly zero. It was Valid with K1 = K2 = 0 and zero directions (the doc promises unit directions), and the
        // other corners used the zero normal in their normal differences
        [Fact]
        public void PrincipalCurvature_AVertexWhoseNormalsCancel_IsNotValid()
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(Vector3d.Zero);
            int a = m.AppendVertex(new Vector3d(1, 0, 0)), b = m.AppendVertex(new Vector3d(0, 1, 0));
            int c = m.AppendVertex(new Vector3d(-1, 0, 0)), d = m.AppendVertex(new Vector3d(0, -1, 0));
            m.AppendTriangle(v0, a, b);      // normal +z
            m.AppendTriangle(d, c, v0);      // normal -z (vertex 0 as the last corner)
            var pc = MeshPrincipalCurvature.Compute(m);
            Assert.Equal(Vector3d.Zero, pc.Normal[v0]);
            Assert.False(pc.Valid[v0]);
            foreach (int v in m.VertexIndices()) {
                if (!pc.Valid[v]) { Assert.Equal(0, pc.K1[v]); Assert.Equal(Vector3d.Zero, pc.Dir1[v]); continue; }
                Assert.Equal(1, pc.Dir1[v].Length, 12);
                Assert.Equal(1, pc.Dir2[v].Length, 12);
            }
            // with the smoothing too
            var ps = MeshPrincipalCurvature.Compute(m, 2);
            Assert.False(ps.Valid[v0]);
        }
    }
}
