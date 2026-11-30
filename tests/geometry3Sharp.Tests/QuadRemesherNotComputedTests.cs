using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> #1786 (API pass): the new status values NotComputed (CrossField, QuadRemesher) and CrossFieldStatus.InvalidInput. </summary>
    public class QuadRemesherNotComputedTests
    {
        [Fact]
        public void InitialStatus_IsNotComputed()
        {
            DMesh3 m = CrossFieldShapes.UnitSphere();
            Assert.Equal(CrossFieldStatus.NotComputed, new CrossField(m).Status);
            var qr = new QuadRemesher(m);
            Assert.Equal(QuadRemeshStatus.NotComputed, qr.Status);
            Assert.Equal(CrossFieldStatus.NotComputed, qr.FieldStatus);
        }

        [Fact]
        public void AnUncomputedField_ReportsNotComputed()
        {
            DMesh3 m = CrossFieldShapes.UnitSphere();
            var qr = new QuadRemesher(m) { Field = new CrossField(m), TargetEdgeLength = 0.25 };
            Assert.Equal(QuadRemeshStatus.FieldFailed, qr.Compute());
            Assert.Equal(CrossFieldStatus.NotComputed, qr.FieldStatus);
        }

        // a Compute() that throws leaves NotComputed, not the Success of the run before
        [Fact]
        public void ACompute_ThatThrows_LeavesNotComputed()
        {
            DMesh3 m = CrossFieldShapes.UnitSphere();
            var qr = new QuadRemesher(m) { TargetEdgeLength = 0.25 };
            Assert.Equal(QuadRemeshStatus.Success, qr.Compute());
            Assert.Equal(CrossFieldStatus.Success, qr.FieldStatus);
            qr.SizeFunction = p => throw new InvalidOperationException("size");
            Assert.Throws<InvalidOperationException>(() => qr.Compute());
            Assert.Equal(QuadRemeshStatus.NotComputed, qr.Status);
            Assert.Null(qr.Result);
        }

        [Fact]
        public void RefusedBeforeTheField_FieldStatusIsNotComputed()
        {
            var qr = new QuadRemesher(CrossFieldShapes.UnitSphere()) { TargetEdgeLength = 0.25, MaxFaceSides = 2 };
            Assert.Equal(QuadRemeshStatus.InvalidInput, qr.Compute());
            Assert.Equal(CrossFieldStatus.NotComputed, qr.FieldStatus);
        }

        [Fact]
        public void CrossField_InvalidOptionAndNoMesh_AreInvalidInput()
        {
            Assert.Equal(CrossFieldStatus.InvalidInput, new CrossField(CrossFieldShapes.UnitSphere()) { ConstraintWeight = 0 }.Compute());
            var none = new CrossField(null);
            Assert.Equal(CrossFieldStatus.InvalidInput, none.Compute());
            Assert.Contains("no mesh", none.Error);
            // the field of a QuadRemesher passes it on as FieldFailed with that status
            var qr = new QuadRemesher(CrossFieldShapes.UnitSphere()) { TargetEdgeLength = 0.25, Field = new CrossField(CrossFieldShapes.UnitSphere()) };
            qr.Field.Mesh = qr.Mesh; qr.Field.Tolerance = double.NaN; qr.Field.Compute();
            Assert.Equal(QuadRemeshStatus.FieldFailed, qr.Compute());
            Assert.Equal(CrossFieldStatus.InvalidInput, qr.FieldStatus);
        }

        // the appended values keep the numbers of the old ones (append only)
        [Fact]
        public void EnumValues_AreAppended()
        {
            Assert.Equal(0, (int)CrossFieldStatus.Success); Assert.Equal(3, (int)CrossFieldStatus.SolverFailed);
            Assert.Equal(4, (int)CrossFieldStatus.NotComputed); Assert.Equal(5, (int)CrossFieldStatus.InvalidInput);
            Assert.Equal(0, (int)QuadRemeshStatus.Success); Assert.Equal(4, (int)QuadRemeshStatus.NoFaces);
            Assert.Equal(5, (int)QuadRemeshStatus.NotComputed);
        }
    }
}
