using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Scenario S4 of #1786: a quad remesh of a Boolean result. The inputs are ExactMeshBoolean results of simple solids (QuadBooleanScenarioShapes:
    /// a box with a through hole, two offset spheres, a plate with two holes, a T-junction of two cylinders). Two chains, each in every frame of
    /// Similarity.All():
    ///   - the raw Boolean result straight into QuadRemesher (default and PreserveCreases): long cap fans and slivers, refined by the remesher (#1797);
    ///   - Remesher with ApplySafePreset to half the target first (the defaults of Remesher do not guard against slivers and self-intersections, so
    ///     the safe preset is what keeps the solid clean: NotCleanReason "" after the step), then QuadRemesher.
    /// The contract after each step: the expected status, a closed manifold result with the Euler characteristic of the solid, finite coordinates,
    /// the same bits (scaled) under 2^k, and a step time well below the time rule.
    /// </summary>
    public class QuadRemeshBooleanScenarioTests
    {
        public static IEnumerable<object[]> Cases()
        {
            foreach (string name in QuadBooleanScenarioShapes.Names)
                foreach (Similarity s in Similarity.All())
                    yield return new object[] { name, s.Name };
        }

        // the remesh step: Remesher with the safe preset (MinTriangleQuality, PreventSelfIntersections), creases kept, projected onto the input
        internal static DMesh3 SafeRemesh(DMesh3 input, double h)
        {
            var m = new DMesh3(input);
            var r = new Remesher(m);
            r.ApplySafePreset();
            r.SetProjectionTarget(MeshProjectionTarget.Auto(input));
            r.SetTargetEdgeLength(h);
            MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 30);
            for (int k = 0; k < 8; ++k) r.BasicRemeshPass();
            return new DMesh3(m, true);
        }

        static QuadRemesher Quad(DMesh3 m, double t, bool creases)
        {
            var qr = new QuadRemesher(m) { TargetEdgeLength = t, PreserveCreases = creases };
            qr.Compute();
            return qr;
        }

        public static IEnumerable<object[]> RawCases()
        {
            foreach (object[] c in Cases()) {
                yield return new object[] { c[0], c[1], false };
                yield return new object[] { c[0], c[1], true };
            }
        }

        [Theory, MemberData(nameof(RawCases))]
        public void RawBooleanResult_QuadRemeshesToAClosedMesh(string name, string frame, bool creases)
        {
            Similarity sim = Similarity.ByName(frame);
            DMesh3 input = QuadBooleanScenarioShapes.Shape(name);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(input));
            double t = QuadBooleanScenarioShapes.TargetOf(name);
            int euler = QuadBooleanScenarioShapes.EulerOf(name);
            DMesh3 m = Invariance.Transformed(input, sim);
            Assert.True(Invariance.AllFinite(m));
            {
                var sw = Stopwatch.StartNew();
                QuadRemesher qr = Quad(m, sim.Scale * t, creases);
                double seconds = sw.Elapsed.TotalSeconds;
                string what = name + "/" + frame + (creases ? "/creases" : "");
                PolyMeshMetrics pm = QuadBooleanScenarioShapes.AssertClosed(qr, euler, what);
                Assert.True(pm.QuadFraction >= 0.75, what + ": quads " + pm.QuadFraction);
                Assert.True(seconds < 2.5, what + ": " + seconds + " s");
                if (sim.IsExact && sim != Similarity.Identity) {
                    QuadRemesher identity = Quad(QuadBooleanScenarioShapes.Shape(name), t, creases);
                    Assert.Equal(QuadBooleanScenarioShapes.Hash(identity.Result), QuadBooleanScenarioShapes.Hash(qr.Result, sim.Scale));
                }
            }
        }

        [Theory, MemberData(nameof(Cases))]
        public void SafeRemeshedBooleanResult_StaysCleanAndQuadRemeshesToAClosedMesh(string name, string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            double t = QuadBooleanScenarioShapes.TargetOf(name);
            int euler = QuadBooleanScenarioShapes.EulerOf(name);
            DMesh3 m = Invariance.Transformed(QuadBooleanScenarioShapes.Shape(name), sim);
            var sw = Stopwatch.StartNew();
            DMesh3 remeshed = SafeRemesh(m, 0.5 * sim.Scale * t);
            Assert.True(sw.Elapsed.TotalSeconds < 2.5, name + "/" + frame + ": remesh " + sw.Elapsed.TotalSeconds + " s");
            Assert.Equal("", MeshRobustRepair.NotCleanReason(remeshed));
            Assert.True(Invariance.AllFinite(remeshed));
            sw.Restart();
            QuadRemesher qr = Quad(remeshed, sim.Scale * t, true);
            Assert.True(sw.Elapsed.TotalSeconds < 2.5, name + "/" + frame + ": quad " + sw.Elapsed.TotalSeconds + " s");
            PolyMeshMetrics pm = QuadBooleanScenarioShapes.AssertClosed(qr, euler, name + "/" + frame);
            Assert.True(pm.QuadFraction >= 0.75, name + "/" + frame + ": quads " + pm.QuadFraction);
        }

        // determinism of the chain: repeated runs, serial equals parallel in the quad step, and reuse of the remesher instance
        [Theory]
        [InlineData("tee")]
        [InlineData("plate")]
        public void Chain_IsDeterministic(string name)
        {
            double t = QuadBooleanScenarioShapes.TargetOf(name);
            DMesh3 r1 = SafeRemesh(QuadBooleanScenarioShapes.Shape(name), 0.5 * t), r2 = SafeRemesh(QuadBooleanScenarioShapes.Shape(name), 0.5 * t);
            Assert.Equal(PortableMath.Hash(r1), PortableMath.Hash(r2));
            var par = new QuadRemesher(r1) { TargetEdgeLength = t, PreserveCreases = true };
            var ser = new QuadRemesher(r2) { TargetEdgeLength = t, PreserveCreases = true, Parallel = false };
            par.Compute(); ser.Compute();
            ulong h = QuadBooleanScenarioShapes.Hash(par.Result);
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(ser.Result));
            par.Compute();
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(par.Result));
        }
    }
}
