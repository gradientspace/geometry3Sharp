using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Remesher.RejectInvertingPasses: with a target edge length far above the wall thickness, the remeshers fold the
    /// walls through each other and the signed volume can drift through zero, so a closed mesh ends inside out
    /// (Thingi10K 135363: walls 0.75, target 11.6), with and without MinTriangleQuality. The guard rolls back every
    /// pass after which a closed component is inside out and counts it in InvertingPassesRejected.
    /// </summary>
    public class RemesherInversionGuardTests
    {
        // closed thin-walled tube (outer radius R, wall w): outer and inner wall joined by annular rims at both ends
        static DMesh3 Tube(int slices, int rings, double R, double w, double H)
        {
            var m = new DMesh3();
            int[,] o = new int[rings + 1, slices], i = new int[rings + 1, slices];
            for (int r = 0; r <= rings; ++r)
                for (int s = 0; s < slices; ++s) {
                    double a = 2 * Math.PI * s / slices, z = H * r / rings;
                    o[r, s] = m.AppendVertex(new Vector3d(R * Math.Cos(a), R * Math.Sin(a), z));
                    i[r, s] = m.AppendVertex(new Vector3d((R - w) * Math.Cos(a), (R - w) * Math.Sin(a), z));
                }
            for (int s = 0; s < slices; ++s) {
                int s1 = (s + 1) % slices;
                for (int r = 0; r < rings; ++r) {
                    m.AppendTriangle(o[r, s], o[r, s1], o[r + 1, s1]); m.AppendTriangle(o[r, s], o[r + 1, s1], o[r + 1, s]);
                    m.AppendTriangle(i[r, s], i[r + 1, s1], i[r, s1]); m.AppendTriangle(i[r, s], i[r + 1, s], i[r + 1, s1]);
                }
                m.AppendTriangle(o[rings, s], o[rings, s1], i[rings, s1]); m.AppendTriangle(o[rings, s], i[rings, s1], i[rings, s]);
                m.AppendTriangle(o[0, s], i[0, s1], o[0, s1]); m.AppendTriangle(o[0, s], i[0, s], i[0, s1]);
            }
            return m;
        }

        // the tube of Thingi10K 135363 (radius 6.9, walls 0.75, height 33) at its target edge length 11.6
        static DMesh3 Tube135363() => Tube(48, 1, 6.9, 0.75, 33);
        const double Target135363 = 11.6;

        // with MinTriangleQuality the rim fold check (#621) keeps the 135363 tube from turning inside out (the flips it
        // rejects at the rims were part of the inversion), so the guard is tested with MinTriangleQuality on a tube with
        // fewer slices that still turns inside out without it, with both remeshers
        // (20 slices at 11 since the ring check of issue #1441, which keeps the tube of 24 slices at 10 from turning
        // inside out too)
        static DMesh3 QualityTube() => Tube(20, 1, 6.9, 0.75, 33);
        const double QualityTarget = 11;
        // (the cavity likewise: a tube of 24 slices and one ring at 11, which turns inside out with RemesherPro and MinTriangleQuality)
        const double CavityQualityTarget = 11;

        // as g3cli remesh (20 passes, smoothing 0.5, projection onto the input, 30 degree creases)
        static Remesher Remesh(DMesh3 mesh, DMesh3 input, double edge, double minQuality, bool guard, bool pro,
            int passes = 20, bool parallel = true)
        {
            Remesher r = pro ? new RemesherPro(mesh) : new Remesher(mesh);
            r.SmoothSpeedT = 0.5;
            r.MinTriangleQuality = minQuality;
            r.RejectInvertingPasses = guard;
            r.EnableParallelSmooth = r.EnableParallelProjection = parallel;
            r.SetProjectionTarget(MeshProjectionTarget.Auto(input));
            MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 30);
            r.SetTargetEdgeLength(edge);
            for (int k = 0; k < passes; ++k) {
                if (pro)
                    ((RemesherPro)r).RemeshIteration();
                else
                    r.BasicRemeshPass();
            }
            return r;
        }

        static bool InsideOut(DMesh3 mesh) => MeshPostRepairCleanup.FindInvertedComponents(mesh).Count > 0;

        // Guide claim: remeshing-and-deformation#remesher
        [Fact]
        public void Default_IsOn()
        {
            var r = new Remesher(new DMesh3());
            Assert.True(r.RejectInvertingPasses);
            Assert.Equal(0, r.InvertingPassesRejected);
            Assert.True(new RemesherPro(new DMesh3()).RejectInvertingPasses);
            // its loop lists would not be rolled back
            DMesh3 cyl = new OpenCylinderGenerator() { Slices = 8, NoSharedVertices = false }.Generate().MakeDMesh();
            Assert.False(new EdgeLoopRemesher(cyl, new MeshBoundaryLoops(cyl).Loops[0]).RejectInvertingPasses);
        }

        [Fact]
        public void ClosedComponentSigns_CountsBySign()
        {
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 6 }.Generate().MakeDMesh();
            Assert.Equal(new Index2i(1, 0), Remesher.ClosedComponentSigns(sphere));

            DMesh3 reversed = new DMesh3(sphere);
            reversed.ReverseOrientation();
            Assert.Equal(new Index2i(0, 1), Remesher.ClosedComponentSigns(reversed));

            // a sphere with a cavity: the inner, reversed sphere counts as negative
            DMesh3 cavity = new DMesh3(sphere);
            DMesh3 inner = new DMesh3(reversed);
            MeshTransforms.Scale(inner, 0.5, 0.5, 0.5);
            new MeshEditor(cavity).AppendMesh(inner);
            Assert.Equal(new Index2i(1, 1), Remesher.ClosedComponentSigns(cavity));

            // open: no closed component
            DMesh3 open = new DMesh3(sphere);
            open.RemoveTriangle(open.TriangleIndices().First());
            Assert.Equal(new Index2i(0, 0), Remesher.ClosedComponentSigns(open));

            // closed, but without a volume (a double-sided triangle)
            var flat = new DMesh3();
            int a = flat.AppendVertex(Vector3d.Zero), b = flat.AppendVertex(Vector3d.AxisX), c = flat.AppendVertex(Vector3d.AxisY);
            flat.AppendTriangle(a, b, c);
            flat.AppendTriangle(a, c, b);
            Assert.Equal(new Index2i(0, 0), Remesher.ClosedComponentSigns(flat));

            // a flat tetrahedron in a tilted plane: its volume is a rounding error (not 0), within the tolerance
            Vector3d P(double x, double y) => new Vector3d(x, y, 0.3 * x + 0.7 * y);
            var tet = new DMesh3();
            int v0 = tet.AppendVertex(P(0.1, 0.2)), v1 = tet.AppendVertex(P(1.3, 0.1)), v2 = tet.AppendVertex(P(0.4, 1.7)), v3 = tet.AppendVertex(P(0.6, 0.7));
            tet.AppendTriangle(v0, v1, v2); tet.AppendTriangle(v0, v3, v1); tet.AppendTriangle(v1, v3, v2); tet.AppendTriangle(v2, v3, v0);
            Assert.True(tet.IsClosed());
            Assert.NotEqual(0, MeshMeasurements.VolumeArea(tet, tet.TriangleIndices(), tet.GetVertex).x);
            Assert.Equal(new Index2i(0, 0), Remesher.ClosedComponentSigns(tet));
        }

        // every thin-walled tube of benchmarks/RemeshQualityBenchmark: without the guard some end inside out, with
        // it none, and every case that inverted without it reports rolled-back passes. The sweep runs serial: its 96 remeshes
        // of 20 passes each start thousands of tiny parallel loops, which starve for pool threads while the rest of the
        // suite runs (75 s instead of 2 s in the full run); the parallel path is checked against the serial one in
        // ParallelEqualsSerial_RepeatedRuns and RemesherDeterminismTests; serial and parallel gave the same outcome on every case of this sweep when it was made
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ThinWalledTubes_NoInsideOutResult(bool pro)
        {
            int invertedWithout = 0;
            foreach (int slices in new[] { 16, 32, 64 })
                foreach (double w in new[] { 0.05, 0.1 }) {
                    DMesh3 input = Tube(slices, 4, 1, w, 3);
                    Assert.False(InsideOut(input));
                    foreach (double target in new[] { 0.5, 0.8, 1.2, 1.6 })
                        foreach (double q in new[] { 0, 0.2 }) {
                            string name = $"tube{slices}_w{w}_t{target}_q{q}";
                            DMesh3 without = new DMesh3(input), with = new DMesh3(input);
                            Remesh(without, input, target, q, false, pro, parallel: false);
                            Remesher r = Remesh(with, input, target, q, true, pro, parallel: false);
                            Assert.False(InsideOut(with), name);
                            Assert.True(with.IsClosed(), name);
                            if (InsideOut(without)) {
                                invertedWithout++;
                                Assert.True(r.InvertingPassesRejected > 0, name);
                            }
                        }
                }
            Assert.True(invertedWithout > 0);
        }

        [Theory]
        [InlineData(false, 0.0)]
        [InlineData(false, 0.2)]
        [InlineData(true, 0.0)]
        [InlineData(true, 0.2)]
        public void Tube135363_NotInsideOut(bool pro, double minQuality)
        {
            DMesh3 input = (minQuality > 0) ? QualityTube() : Tube135363();
            double target = (minQuality > 0) ? QualityTarget : Target135363;
            DMesh3 without = new DMesh3(input), with = new DMesh3(input);
            Remesh(without, input, target, minQuality, false, pro);
            Assert.True(InsideOut(without));
            Remesher r = Remesh(with, input, target, minQuality, true, pro);
            Assert.False(InsideOut(with));
            Assert.InRange(r.InvertingPassesRejected, 1, 20);
        }

        // the reason the guard tests with MinTriangleQuality use other tubes: the rim fold check (#621) keeps the 135363
        // tube from turning inside out even without the guard
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Tube135363_WithMinTriangleQuality_NotInsideOutWithoutTheGuard(bool pro)
        {
            DMesh3 input = Tube135363();
            DMesh3 mesh = new DMesh3(input);
            Remesh(mesh, input, Target135363, 0.2, false, pro);
            Assert.False(InsideOut(mesh));
        }

        // a cavity (the reversed 135363 tube inside a box) that the remeshers turn inside out: one more positive and
        // one fewer negative component
        [Theory]
        [InlineData(false, 0.0)]
        [InlineData(true, 0.0)]
        [InlineData(true, 0.2)]
        public void Cavity_NotTurnedInsideOut(bool pro, double minQuality)
        {
            DMesh3 input = new GridBox3Generator() { Box = new Box3d(new Vector3d(0, 0, 16.5), new Vector3d(30, 30, 40)), EdgeVertices = 3, NoSharedVertices = false }.Generate().MakeDMesh();
            DMesh3 cavity = (minQuality > 0) ? Tube(24, 1, 6.9, 0.75, 33) : Tube(24, 4, 6.9, 0.75, 33);
            double target = (minQuality > 0) ? CavityQualityTarget : Target135363;
            cavity.ReverseOrientation();
            new MeshEditor(input).AppendMesh(cavity);
            Assert.Equal(new Index2i(1, 1), Remesher.ClosedComponentSigns(input));
            Assert.False(InsideOut(input));

            DMesh3 without = new DMesh3(input), with = new DMesh3(input);
            Remesh(without, input, target, minQuality, false, pro);
            Assert.Equal(new Index2i(2, 0), Remesher.ClosedComponentSigns(without));
            Assert.True(InsideOut(without));
            Remesher r = Remesh(with, input, target, minQuality, true, pro);
            Assert.Equal(new Index2i(1, 1), Remesher.ClosedComponentSigns(with));
            Assert.False(InsideOut(with));
            Assert.True(r.InvertingPassesRejected > 0);
        }

        // a part and a cavity that change sign in the same pass (one + to -, one - to +) leave the counts of positive
        // and negative components unchanged: the components are compared one by one
        [Fact]
        public void PartAndCavityInvertedInOnePass_RolledBack()
        {
            DMesh3 input = new GridBox3Generator() { Box = new Box3d(new Vector3d(0, 0, 16.5), new Vector3d(30, 30, 40)), EdgeVertices = 3, NoSharedVertices = false }.Generate().MakeDMesh();
            DMesh3 cavity = Tube(24, 4, 6.9, 0.75, 33);
            cavity.ReverseOrientation();
            new MeshEditor(input).AppendMesh(cavity);
            DMesh3 part = Tube(24, 4, 6.9, 0.75, 33);
            MeshTransforms.Translate(part, new Vector3d(200, 0, 0));
            new MeshEditor(input).AppendMesh(part);
            Assert.Equal(new Index2i(2, 1), Remesher.ClosedComponentSigns(input));

            // the pass (without the guard) after which both are inside out, the counts unchanged
            int passes = 1;
            for (; passes <= 20; ++passes) {
                DMesh3 probe = new DMesh3(input);
                Remesh(probe, input, Target135363, 0, false, false, passes);
                if (MeshPostRepairCleanup.FindInvertedComponents(probe).Count == 2 && Remesher.ClosedComponentSigns(probe) == new Index2i(2, 1))
                    break;
            }
            Assert.True(passes <= 20);
            DMesh3 mesh = new DMesh3(input);
            Remesher r = Remesh(mesh, input, Target135363, 0, false, false, passes - 1);
            Assert.False(InsideOut(mesh));
            r.RejectInvertingPasses = true;
            r.BasicRemeshPass();
            Assert.Equal(1, r.InvertingPassesRejected);
            Assert.False(InsideOut(mesh));
        }

        // a coarse remesh flattens a 12-slice cone into a double layer of zero volume (pass 17); as an outer surface
        // (one fewer positive component; RemesherPro keeps this one) and as a cavity in a box (one fewer negative
        // component)
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void FlattenedComponent_RolledBack(bool asCavity, bool pro)
        {
            DMesh3 cone = new ConeGenerator() { BaseRadius = 1f, Height = 2f, Slices = 12, NoSharedVertices = false }.Generate().MakeDMesh();
            double edge = 0.6 * cone.EdgeIndices().Average(e => { Index2i ev = cone.GetEdgeV(e); return cone.GetVertex(ev.a).Distance(cone.GetVertex(ev.b)); });
            DMesh3 input = cone;
            if (asCavity) {
                input = new GridBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(4, 4, 4)), EdgeVertices = 2, NoSharedVertices = false }.Generate().MakeDMesh();
                DMesh3 cavity = new DMesh3(cone);
                cavity.ReverseOrientation();
                new MeshEditor(input).AppendMesh(cavity);
            }
            Index2i signs = Remesher.ClosedComponentSigns(input);
            Assert.Equal(asCavity ? new Index2i(1, 1) : new Index2i(1, 0), signs);

            DMesh3 without = new DMesh3(input), with = new DMesh3(input);
            Remesh(without, input, edge, 0, false, pro);
            Assert.Equal(asCavity ? new Index2i(1, 0) : new Index2i(0, 0), Remesher.ClosedComponentSigns(without));
            Remesher r = Remesh(with, input, edge, 0, true, pro);
            Assert.Equal(signs, Remesher.ClosedComponentSigns(with));
            Assert.True(r.InvertingPassesRejected > 0);
        }

        // a pass rolled back leaves the mesh (ids, coordinates, edges) and the constraints as they were before it
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RolledBackPass_RestoresMeshAndConstraints(bool pro)
        {
            DMesh3 input = Tube135363();
            // the first pass that turns the mesh inside out (without the guard)
            int passes = 1;
            for (; passes <= 20; ++passes) {
                DMesh3 probe = new DMesh3(input);
                Remesh(probe, input, Target135363, 0, false, pro, passes);
                if (InsideOut(probe))
                    break;
            }
            Assert.True(passes <= 20);
            DMesh3 mesh = new DMesh3(input);
            Remesher r = Remesh(mesh, input, Target135363, 0, true, pro, passes - 1);
            Assert.Equal(0, r.InvertingPassesRejected);
            DMesh3 before = new DMesh3(mesh);
            var vc = Enumerable.Range(0, mesh.MaxVertexID).Select(v => r.Constraints.GetVertexConstraint(v)).ToList();
            var ec = Enumerable.Range(0, mesh.MaxEdgeID).Select(e => r.Constraints.GetEdgeConstraint(e)).ToList();

            for (int k = 1; k <= 2; ++k) {      // the pass after a rollback is rolled back again (same state)
                if (pro)
                    ((RemesherPro)r).RemeshIteration();
                else
                    r.BasicRemeshPass();
                Assert.Equal(k, r.InvertingPassesRejected);
                Assert.Equal(0, r.ModifiedEdgesLastPass);      // the mesh did not change
                Assert.Equal("", Invariance.Difference(before, mesh));
                Assert.Equal(before.MaxEdgeID, mesh.MaxEdgeID);
                for (int e = 0; e < mesh.MaxEdgeID; ++e) {
                    Assert.Equal(before.IsEdge(e), mesh.IsEdge(e));
                    if (mesh.IsEdge(e))
                        Assert.Equal(before.GetEdge(e), mesh.GetEdge(e));
                }
                // (the ids the pass created have no constraint either)
                for (int v = 0; v < mesh.MaxVertexID + 64; ++v)
                    Assert.True(r.Constraints.GetVertexConstraint(v).Equals(v < vc.Count ? vc[v] : VertexConstraint.Unconstrained), $"vertex {v}");
                for (int e = 0; e < mesh.MaxEdgeID + 64; ++e)
                    Assert.True(r.Constraints.GetEdgeConstraint(e).Equals(e < ec.Count ? ec[e] : EdgeConstraint.Unconstrained), $"edge {e}");
            }
        }

        // without an inversion the guard changes nothing (closed and open meshes, with and without MinTriangleQuality)
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NoInversion_SameResultAsWithoutTheGuard(bool pro)
        {
            DMesh3 cylinder = new CappedCylinderGenerator() { BaseRadius = 1f, TopRadius = 1f, Height = 2f, Slices = 12, NoSharedVertices = false }.Generate().MakeDMesh();
            DMesh3 open = new DMesh3(cylinder);
            foreach (int t in open.TriangleIndices().Where(t => open.GetTriCentroid(t).y > 0.99).ToList())
                open.RemoveTriangle(t);         // without the top cap
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 6 }.Generate().MakeDMesh();
            foreach (DMesh3 input in new[] { cylinder, new DMesh3(open, true), sphere })
                foreach (double q in new[] { 0, 0.2 })
                    foreach (double edge in new[] { 0.15, 0.6 }) {
                        DMesh3 without = new DMesh3(input), with = new DMesh3(input);
                        Remesh(without, input, edge, q, false, pro);
                        Remesher r = Remesh(with, input, edge, q, true, pro);
                        Assert.Equal(0, r.InvertingPassesRejected);
                        Assert.Equal("", Invariance.Difference(without, with));
                    }
        }

        // Guide claim: remeshing-and-deformation#remesher
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void SameResultUnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 input = Tube135363();
            DMesh3 m0 = new DMesh3(input);
            Remesher r0 = Remesh(m0, input, Target135363, 0, true, false, parallel: false);
            DMesh3 transformed = Invariance.Transformed(input, s), m1 = new DMesh3(transformed);
            Remesher r1 = Remesh(m1, transformed, s.ApplyLength(Target135363), 0, true, false, parallel: false);
            Assert.False(InsideOut(m1), s.Name);
            if (s.IsExact) {
                Assert.Equal(r0.InvertingPassesRejected, r1.InvertingPassesRejected);
                Assert.Equal("", Invariance.Difference(m0, Invariance.MappedBack(m1, s)));
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ParallelEqualsSerial_RepeatedRuns(bool pro)
        {
            DMesh3 input = QualityTube();
            DMesh3 serial = new DMesh3(input);
            Remesher rs = Remesh(serial, input, QualityTarget, 0.2, true, pro, parallel: false);
            Assert.True(rs.InvertingPassesRejected > 0);
            for (int k = 0; k < 2; ++k) {
                DMesh3 parallel = new DMesh3(input);
                Remesher rp = Remesh(parallel, input, QualityTarget, 0.2, true, pro);
                Assert.Equal(rs.InvertingPassesRejected, rp.InvertingPassesRejected);
                Assert.Equal("", Invariance.Difference(serial, parallel));
            }
        }

        // #1801: a coarse outer box (12 triangles: the pass splits it) around a dense cavity (a reversed grid box: the pass
        // collapses it). The mesh reuses the ids that the collapses free for the vertices of the splits, so before the fix
        // most vertices of the outer box voted with the cavity's sign and every pass was rolled back: the remesh did nothing
        static DMesh3 CoarseBoxWithDenseCavity(int cavityEdgeVertices)
        {
            DMesh3 m = new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(Vector3d.Zero, new Vector3d(10, 10, 10))) }.Generate().MakeDMesh();
            DMesh3 cavity = new GridBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(new Vector3d(3, 3, 3), new Vector3d(7, 7, 7))), EdgeVertices = cavityEdgeVertices }.Generate().MakeDMesh();
            cavity.ReverseOrientation();
            new MeshEditor(m).AppendMesh(cavity);
            return m;
        }

        static Remesher RemeshPlain(DMesh3 mesh, DMesh3 input, double edge, bool pro, bool guard = true, int passes = 3, bool parallel = true)
        {
            Remesher r = pro ? new RemesherPro(mesh) : new Remesher(mesh);
            r.RejectInvertingPasses = guard;
            r.MinTriangleQuality = 0.2;
            r.PreventSelfIntersections = true;     // so that the result can be checked with NotCleanReason
            r.EnableParallelSmooth = r.EnableParallelProjection = parallel;
            r.SetProjectionTarget(MeshProjectionTarget.Auto(input));
            r.SetTargetEdgeLength(edge);
            for (int k = 0; k < passes; ++k) {
                if (pro)
                    ((RemesherPro)r).RemeshIteration();
                else
                    r.BasicRemeshPass();
            }
            return r;
        }

        [Theory]
        [InlineData(false, 20)]
        [InlineData(true, 20)]
        public void DenseCavityInCoarseBox_PassesAreNotRolledBack(bool pro, int cavityEdgeVertices) => DenseCavityInCoarseBox(pro, cavityEdgeVertices);

        // Slow: the cavity of 40 edge vertices, remeshed with the guard and without it, 3.7 s alone (#1928)
        [Trait("Category", "Slow")]
        [Fact]
        public void DenseCavityInCoarseBox_PassesAreNotRolledBack_Dense40() => DenseCavityInCoarseBox(false, 40);

        static void DenseCavityInCoarseBox(bool pro, int cavityEdgeVertices)
        {
            DMesh3 input = CoarseBoxWithDenseCavity(cavityEdgeVertices), mesh = new DMesh3(input);
            Assert.Equal(new Index2i(1, 1), Remesher.ClosedComponentSigns(input));
            Remesher r = RemeshPlain(mesh, input, 1.0, pro);
            Assert.Equal(0, r.InvertingPassesRejected);
            Assert.Equal(new Index2i(1, 1), Remesher.ClosedComponentSigns(mesh));
            Assert.NotEqual("", Invariance.Difference(input, mesh));      // the remesh did something
            Assert.True(mesh.TriangleCount < input.TriangleCount, $"{mesh.TriangleCount} vs {input.TriangleCount}");   // the cavity was coarsened
            Assert.Equal("", MeshRobustRepair.NotCleanReason(mesh));
            // the same as without the guard: no pass inverted anything
            DMesh3 without = new DMesh3(input);
            RemeshPlain(without, input, 1.0, pro, guard: false);
            Assert.Equal("", Invariance.Difference(without, mesh));
        }

        // the cavity of the same density as the box: no id of one component goes to the other, the guard never rolled back
        // here, and the result is the one without the guard (unchanged by the fix)
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EvenCavity_SameResultAsWithoutTheGuard(bool pro)
        {
            DMesh3 input = CoarseBoxWithDenseCavity(6);
            DMesh3 with = new DMesh3(input), without = new DMesh3(input);
            Remesher r = RemeshPlain(with, input, 1.0, pro);
            RemeshPlain(without, input, 1.0, pro, guard: false);
            Assert.Equal(0, r.InvertingPassesRejected);
            Assert.Equal("", Invariance.Difference(without, with));
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void DenseCavityInCoarseBox_SameResultUnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 input = CoarseBoxWithDenseCavity(20), m0 = new DMesh3(input);
            RemeshPlain(m0, input, 1.0, false, parallel: false);
            DMesh3 transformed = Invariance.Transformed(input, s), m1 = new DMesh3(transformed);
            Remesher r1 = RemeshPlain(m1, transformed, s.ApplyLength(1.0), false, parallel: false);
            Assert.Equal(0, r1.InvertingPassesRejected);
            Assert.Equal(new Index2i(1, 1), Remesher.ClosedComponentSigns(m1));
            Assert.True(Invariance.AllFinite(m1), s.Name);
            Assert.True(m1.TriangleCount < transformed.TriangleCount, s.Name);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(m0, Invariance.MappedBack(m1, s)));
        }

        [Fact]
        public void DenseCavityInCoarseBox_ParallelEqualsSerial_RepeatedRuns_AndPassesOnOneInstance()
        {
            DMesh3 input = CoarseBoxWithDenseCavity(20), serial = new DMesh3(input);
            RemeshPlain(serial, input, 1.0, false, parallel: false);
            for (int k = 0; k < 2; ++k) {
                DMesh3 parallel = new DMesh3(input);
                RemeshPlain(parallel, input, 1.0, false);
                Assert.Equal("", Invariance.Difference(serial, parallel));
            }
            // further passes on the same instance: the guard state of one pass does not leak into the next
            DMesh3 mesh = new DMesh3(input);
            Remesher r = RemeshPlain(mesh, input, 1.0, false, passes: 3);
            DMesh3 afterThree = new DMesh3(mesh);
            for (int k = 0; k < 3; ++k)
                r.BasicRemeshPass();
            Assert.Equal(0, r.InvertingPassesRejected);
            DMesh3 six = new DMesh3(input);
            RemeshPlain(six, input, 1.0, false, passes: 6);
            Assert.Equal("", Invariance.Difference(six, mesh));
            Assert.NotEqual("", Invariance.Difference(afterThree, mesh));
        }

        // a real inversion in a pass that also reuses ids across components: the dense cavity in a coarse box (its collapses
        // free ids, the box's splits take them) next to the thin-walled tube of 135363, which a pass at its target turns
        // inside out. With the ids of removed vertices left out of the vote the inverting pass must still be rolled back
        [Fact]
        public void InvertingPassWithReusedIds_StillRolledBack()
        {
            DMesh3 input = new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(Vector3d.Zero, new Vector3d(100, 100, 100))) }.Generate().MakeDMesh();
            DMesh3 cavity = new GridBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(new Vector3d(30, 30, 30), new Vector3d(70, 70, 70))), EdgeVertices = 40 }.Generate().MakeDMesh();
            cavity.ReverseOrientation();
            new MeshEditor(input).AppendMesh(cavity);
            int cavityFirst = input.MaxVertexID - cavity.VertexCount;
            DMesh3 tube = Tube135363();
            MeshTransforms.Translate(tube, new Vector3d(300, 0, 0));
            new MeshEditor(input).AppendMesh(tube);
            Assert.Equal(new Index2i(2, 1), Remesher.ClosedComponentSigns(input));

            // the first pass (without the guard) after which the tube is inside out, and in it a cavity id taken by a box vertex
            int passes = 1;
            for (; passes <= 20; ++passes) {
                DMesh3 probe = new DMesh3(input);
                Remesh(probe, input, Target135363, 0, false, false, passes);
                if (InsideOut(probe))
                    break;
            }
            Assert.True(passes <= 20);
            DMesh3 before = new DMesh3(input);
            Remesh(before, input, Target135363, 0, false, false, passes - 1);
            DMesh3 after = new DMesh3(input);
            Remesher unguarded = Remesh(after, input, Target135363, 0, false, false, passes - 1);
            unguarded.BasicRemeshPass();
            Assert.True(InsideOut(after));
            bool reusedOnBox = after.VertexIndices().Any(v => v >= cavityFirst && v < before.MaxVertexID && before.IsVertex(v)
                && before.GetVertex(v).x >= 30 && before.GetVertex(v).x <= 70 && after.GetVertex(v).x < 25);
            Assert.True(reusedOnBox, "the inverting pass reuses an id of the cavity on the box");

            DMesh3 mesh = new DMesh3(input);
            Remesher r = Remesh(mesh, input, Target135363, 0, false, false, passes - 1);
            Assert.False(InsideOut(mesh));
            DMesh3 restored = new DMesh3(mesh);
            r.RejectInvertingPasses = true;
            r.BasicRemeshPass();
            Assert.Equal(1, r.InvertingPassesRejected);
            Assert.False(InsideOut(mesh));
            Assert.Equal("", Invariance.Difference(restored, mesh));
        }
    }
}
