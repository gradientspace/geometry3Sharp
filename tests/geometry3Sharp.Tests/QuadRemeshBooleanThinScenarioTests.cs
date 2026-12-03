using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Scenario S4 of #1786, the second half: a quad remesh of a Boolean result with small dihedral angles and thin strips (QuadBooleanScenarioShapes.ThinNames: two boxes turned by
    /// 3 degrees, a box cut by a box turned by 10 degrees, a plate with a slot that leaves a strip of 0.01), through the cross field step as well:
    ///   Boolean -> CrossField -> QuadRemesher (the field supplied), and Boolean -> Remesher (safe preset) -> CrossField -> QuadRemesher.
    /// The contract after every step: the Boolean result is clean (NotCleanReason "") and finite; the field is Success with finite directions and the same bits when repeated; the
    /// quad step gives a closed manifold result of the Euler characteristic of the solid or a non-Success status (#1797: a closed input never gives a silent hole); the same bits (scaled)
    /// under 2^k, serial and parallel, repeated. The coarse Boolean result is also quad remeshed with the field supplied: there the remesher cannot refine a copy (the field belongs to
    /// the mesh), and reports NoFaces where the run with its own field refines the copy and succeeds; documented below.
    /// </summary>
    public class QuadRemeshBooleanThinScenarioTests
    {
        public static IEnumerable<object[]> Cases()
        {
            foreach (string name in QuadBooleanScenarioShapes.ThinNames)
                foreach (Similarity s in Similarity.All())
                    yield return new object[] { name, s.Name };
        }

        static CrossField Field(DMesh3 m, bool creases)
        {
            var cf = new CrossField(m) { AlignCreases = creases, CreaseAngleDegrees = 30 };
            cf.Compute();
            return cf;
        }

        // closed manifold result of the Euler characteristic, or a status that is not Success (never an open result under Success)
        static bool AssertClosedOrRefused(QuadRemesher qr, int euler, string what)
        {
            if (qr.Status != QuadRemeshStatus.Success) {
                Assert.True(qr.Status == QuadRemeshStatus.NoFaces, what + ": " + qr.Status + " " + qr.Error);
                Assert.False(string.IsNullOrEmpty(qr.Error), what);
                return false;
            }
            QuadBooleanScenarioShapes.AssertClosed(qr, euler, what);
            return true;
        }

        [Theory, MemberData(nameof(Cases))]
        public void BooleanResult_IsCleanAndFinite_AndTheFieldIsSuccessWithTheSameBits(string name, string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            DMesh3 input = QuadBooleanScenarioShapes.Shape(name);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(input));
            Assert.True(Invariance.AllFinite(input));
            Assert.True(input.IsClosed());
            Assert.Equal(QuadBooleanScenarioShapes.EulerOf(name), input.VertexCount - input.EdgeCount + input.TriangleCount);
            DMesh3 m = Invariance.Transformed(input, sim);
            foreach (bool creases in new[] { false, true }) {
                CrossField cf = Field(m, creases);
                Assert.Equal(CrossFieldStatus.Success, cf.Status);
                Assert.True(cf.Converged, name + "/" + frame);
                int withField = 0;
                foreach (int v in m.VertexIndices()) {
                    if (!cf.HasField(v)) continue;
                    ++withField;
                    for (int k = 0; k < 4; ++k) Assert.True(cf.VertexDirection(v, k).IsFinite, name + "/" + frame);
                }
                Assert.Equal(m.VertexCount, withField);
                // repeated: the same bits; 2^k scalings: the same angles
                CrossField again = Field(m, creases);
                for (int v = 0; v < m.MaxVertexID; ++v)
                    if (m.IsVertex(v)) { Assert.Equal(cf.HasField(v), again.HasField(v)); if (cf.HasField(v)) Assert.Equal(BitConverter.DoubleToInt64Bits(cf.VertexAngle(v)), BitConverter.DoubleToInt64Bits(again.VertexAngle(v))); }
                if (sim.IsExact && sim != Similarity.Identity) {
                    CrossField identity = Field(input, creases);
                    for (int v = 0; v < input.MaxVertexID; ++v)
                        if (input.IsVertex(v) && identity.HasField(v)) Assert.Equal(BitConverter.DoubleToInt64Bits(identity.VertexAngle(v)), BitConverter.DoubleToInt64Bits(cf.VertexAngle(v)));
                }
            }
        }

        [Theory, MemberData(nameof(Cases))]
        public void RemeshedBooleanResult_FieldThenQuads_IsClosedOrRefused_AndTheSameBitsUnderPow2(string name, string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            double t = QuadBooleanScenarioShapes.TargetOf(name);
            int euler = QuadBooleanScenarioShapes.EulerOf(name);
            DMesh3 m = Invariance.Transformed(QuadBooleanScenarioShapes.Shape(name), sim);
            DMesh3 remeshed = QuadRemeshBooleanScenarioTests.SafeRemesh(m, 0.5 * sim.Scale * t);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(remeshed));
            Assert.True(Invariance.AllFinite(remeshed));
            // the field computed on its own, then supplied: the same result as the remesher's own field (same parameters) bit for bit
            CrossField cf = Field(remeshed, true);
            Assert.Equal(CrossFieldStatus.Success, cf.Status);
            var supplied = new QuadRemesher(remeshed) { TargetEdgeLength = sim.Scale * t, PreserveCreases = true, Field = cf };
            supplied.Compute();
            var own = new QuadRemesher(remeshed) { TargetEdgeLength = sim.Scale * t, PreserveCreases = true };
            own.Compute();
            string what = name + "/" + frame;
            bool ok = AssertClosedOrRefused(supplied, euler, what);
            // the supplied field equals the remesher's own bit for bit where the own run did not need the second run on a refined copy (RefinementSplits 0: the field belongs to the mesh,
            // so a supplied field cannot take that second run; then the supplied run may report NoFaces where the own one succeeds, see the doc of QuadRemesher: a hole is never silent)
            // (in the identity frame the remeshed meshes need no second run: the comparison is made there, not skipped)
            if (frame == Similarity.Identity.Name) Assert.Equal(0, own.RefinementSplits);
            if (own.RefinementSplits == 0) {
                Assert.Equal(own.Status, supplied.Status);
                if (ok) Assert.Equal(QuadBooleanScenarioShapes.Hash(own.Result), QuadBooleanScenarioShapes.Hash(supplied.Result));
            }
            if (sim.IsExact && sim != Similarity.Identity) {
                // the status is invariant under the 2^k scalings as well (the quads of the identity frame are the quads of this one, or both refuse)
                DMesh3 idMesh = QuadRemeshBooleanScenarioTests.SafeRemesh(QuadBooleanScenarioShapes.Shape(name), 0.5 * t);
                var idSupplied = new QuadRemesher(idMesh) { TargetEdgeLength = t, PreserveCreases = true, Field = Field(idMesh, true) };
                idSupplied.Compute();
                Assert.Equal(idSupplied.Status, supplied.Status);
            }
            if (ok) {
                if (sim.IsExact && sim != Similarity.Identity) {
                    DMesh3 idRemeshed = QuadRemeshBooleanScenarioTests.SafeRemesh(QuadBooleanScenarioShapes.Shape(name), 0.5 * t);
                    var identity = new QuadRemesher(idRemeshed) { TargetEdgeLength = t, PreserveCreases = true, Field = Field(idRemeshed, true) };
                    identity.Compute();
                    Assert.Equal(QuadRemeshStatus.Success, identity.Status);
                    Assert.Equal(QuadBooleanScenarioShapes.Hash(identity.Result), QuadBooleanScenarioShapes.Hash(supplied.Result, sim.Scale));
                }
            }
        }

        [Fact]
        public void CoarseTwinBoxes_GivenFieldExplainsNoFaces()
        {
            const string name = "twin-box";
            DMesh3 mesh = QuadBooleanScenarioShapes.Shape(name);
            double target = QuadBooleanScenarioShapes.TargetOf(name);
            Assert.True(mesh.IsClosed());

            CrossField field = Field(mesh, false);
            Assert.Equal(CrossFieldStatus.Success, field.Status);
            var supplied = new QuadRemesher(mesh) { TargetEdgeLength = target, Field = field };
            Assert.Equal(QuadRemeshStatus.NoFaces, supplied.Compute());
            Assert.Equal(0, supplied.RefinementSplits);

            var own = new QuadRemesher(mesh) { TargetEdgeLength = target, Field = null };
            Assert.Equal(QuadRemeshStatus.Success, own.Compute());
            Assert.True(own.RefinementSplits > 0);
            QuadBooleanScenarioShapes.AssertClosed(own, QuadBooleanScenarioShapes.EulerOf(name), name);

            Assert.Contains("a supplied Field or Frames prevents refinement", supplied.Error);
            Assert.Contains("Use a finer mesh, or set Field and Frames to null", supplied.Error);
        }

        [Fact]
        public void CoarseTwinBoxes_ClosedOutputGuardOff_OmitsRefinementHint()
        {
            const string name = "twin-box";
            DMesh3 mesh = QuadBooleanScenarioShapes.Shape(name);
            Assert.True(mesh.IsClosed());
            CrossField field = Field(mesh, false);
            Assert.Equal(CrossFieldStatus.Success, field.Status);

            var supplied = new QuadRemesher(mesh) {
                TargetEdgeLength = QuadBooleanScenarioShapes.TargetOf(name),
                Field = field,
                ClosedOutputGuard = false
            };
            Assert.Equal(QuadRemeshStatus.NoFaces, supplied.Compute());
            Assert.Equal(0, supplied.RefinementSplits);
            Assert.Equal("no face was extracted", supplied.Error);
        }

        [Theory, MemberData(nameof(Cases))]
        public void RawBooleanResult_QuadsAreClosedOrRefused_AndTheFieldSuppliedGivesNoSilentHole(string name, string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            double t = QuadBooleanScenarioShapes.TargetOf(name);
            int euler = QuadBooleanScenarioShapes.EulerOf(name);
            DMesh3 m = Invariance.Transformed(QuadBooleanScenarioShapes.Shape(name), sim);
            string what = name + "/" + frame;
            foreach (bool creases in new[] { false, true }) {
                var own = new QuadRemesher(m) { TargetEdgeLength = sim.Scale * t, PreserveCreases = creases };
                own.Compute();
                bool ownOk = AssertClosedOrRefused(own, euler, what + (creases ? "/creases" : ""));
                // the field supplied on the coarse Boolean result: no second run on a refined copy (the field belongs to the mesh), so a result with a hole is reported as NoFaces
                var supplied = new QuadRemesher(m) { TargetEdgeLength = sim.Scale * t, PreserveCreases = creases, Field = Field(m, creases) };
                supplied.Compute();
                bool suppliedOk = AssertClosedOrRefused(supplied, euler, what + (creases ? "/creases/field" : "/field"));
                if (sim.IsExact) {
                    // pinned (the claims of the guide and of #2094, measured): twin-box and wedge, the field given on the coarse Boolean result: NoFaces at once (no second run on a refined
                    // copy); the remesher's own field: twin-box succeeds, wedge succeeds without PreserveCreases and reports NoFaces with it (the open mesh)
                    if (name == "twin-box" || name == "wedge") {
                        Assert.Equal(QuadRemeshStatus.NoFaces, supplied.Status);
                        Assert.Equal(name == "twin-box" || !creases ? QuadRemeshStatus.Success : QuadRemeshStatus.NoFaces, own.Status);
                    }
                    // the 2^k frames: the status of both runs and the bits of the own run are those of the identity frame
                    var identity = new QuadRemesher(QuadBooleanScenarioShapes.Shape(name)) { TargetEdgeLength = t, PreserveCreases = creases };
                    identity.Compute();
                    Assert.Equal(identity.Status, own.Status);
                    var idSupplied = new QuadRemesher(QuadBooleanScenarioShapes.Shape(name)) { TargetEdgeLength = t, PreserveCreases = creases, Field = Field(QuadBooleanScenarioShapes.Shape(name), creases) };
                    idSupplied.Compute();
                    Assert.Equal(idSupplied.Status, supplied.Status);
                    if (identity.Status == QuadRemeshStatus.Success)
                        Assert.Equal(QuadBooleanScenarioShapes.Hash(identity.Result), QuadBooleanScenarioShapes.Hash(own.Result, sim.Scale));
                    if (idSupplied.Status == QuadRemeshStatus.Success)
                        Assert.Equal(QuadBooleanScenarioShapes.Hash(idSupplied.Result), QuadBooleanScenarioShapes.Hash(supplied.Result, sim.Scale));
                }
            }
        }

        // determinism of the chain: repeated runs, serial equals parallel in the field-supplied quad step, reuse of the remesher
        [Theory]
        [InlineData("twin-box")]
        [InlineData("wedge")]
        public void Chain_IsDeterministic(string name)
        {
            double t = QuadBooleanScenarioShapes.TargetOf(name);
            DMesh3 r1 = QuadRemeshBooleanScenarioTests.SafeRemesh(QuadBooleanScenarioShapes.Shape(name), 0.5 * t);
            DMesh3 r2 = QuadRemeshBooleanScenarioTests.SafeRemesh(QuadBooleanScenarioShapes.Shape(name), 0.5 * t);
            Assert.Equal(PortableMath.Hash(r1), PortableMath.Hash(r2));
            var par = new QuadRemesher(r1) { TargetEdgeLength = t, PreserveCreases = true, Field = Field(r1, true) };
            var ser = new QuadRemesher(r2) { TargetEdgeLength = t, PreserveCreases = true, Field = Field(r2, true), Parallel = false };
            par.Compute(); ser.Compute();
            Assert.Equal(par.Status, ser.Status);
            Assert.True(par.Status == QuadRemeshStatus.Success || par.Status == QuadRemeshStatus.NoFaces, par.Status + " " + par.Error);
            if (par.Result == null) { Assert.Null(ser.Result); return; }
            ulong h = QuadBooleanScenarioShapes.Hash(par.Result);
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(ser.Result));
            Assert.Equal(par.Status, par.Compute());
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(par.Result));
        }
    }
}
