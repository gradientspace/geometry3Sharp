using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> #1786 (API pass): the new status values NotComputed (CrossField, QuadRemesher) and CrossFieldStatus.InvalidInput. </summary>
    public class QuadRemesherNotComputedTests
    {
        // Guide claim: remeshing-and-deformation#quad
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

        // a closed input whose first run is not closed is run again on a refined copy (ClosedOutputGuard): a throw there left the first
        // run's status (eg Success with an open Result, and the backstop never ran). The size function throws only at points that are
        // not vertices of the input, ie at the midpoints of the refined copy
        [Fact]
        public void AThrowInTheSecondRunOfTheClosedOutputGuard_LeavesNotComputed()
        {
            DMesh3 box = QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 11);
            const double t = 0.1;        // (QuadRemesherCoarseInputGuardTests: the 11-vertex box at 0.1 takes the second run)
            var input = new System.Collections.Generic.HashSet<Vector3d>(box.Vertices());
            var plain = new QuadRemesher(new DMesh3(box)) { TargetEdgeLength = t, SizeFunction = p => t };
            Assert.Equal(QuadRemeshStatus.Success, plain.Compute());
            Assert.True(plain.RefinementSplits > 0, "the guard's second run must be taken for this input");
            var qr = new QuadRemesher(box) { TargetEdgeLength = t, SizeFunction = p => input.Contains(p) ? t : throw new InvalidOperationException("refined") };
            var e = Assert.Throws<InvalidOperationException>(() => qr.Compute());
            Assert.Equal("refined", e.Message);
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
