using System;
using System.Collections.Generic;
using System.Diagnostics;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1797, the internals of the guard (QuadRemesher.ClosedOutputGuard, RefinementSplits, RefinedCopy): without it the coarse inputs of
    /// QuadRemesherCoarseInputTests have holes (the behaviour of master), an input that needs no refinement is the same bits with and without
    /// it, the refined result is invariant, reusable and deterministic, and the refined copy keeps its bound, its budget and its degenerate
    /// edges. (Apart from QuadRemesherCoarseInputTests, which uses the public API only and so runs against the library of master.)
    /// </summary>
    public class QuadRemesherCoarseInputGuardTests
    {
        const double T = 0.1;

        static DMesh3 UnitBox(int edgeVertices) => QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, edgeVertices);

        static DMesh3 Input(string name, out double target)
        {
            target = T;
            switch (name) {
                case "box-ev11": return UnitBox(11);
                case "sphere-ev12": return QuadBooleanScenarioShapes.Sphere(Vector3d.Zero, 0.6, 12);
            }
            target = QuadBooleanScenarioShapes.TargetOf(name);
            return QuadBooleanScenarioShapes.Shape(name);
        }

        [Theory]
        [InlineData("box-ev11")]
        [InlineData("sphere-ev12")]
        [InlineData("tee")]
        [InlineData("box-cyl")]
        public void CoarseClosedInput_ResultComesFromTheRefinedCopy(string name)
        {
            double t;
            var qr = new QuadRemesher(Input(name, out t)) { TargetEdgeLength = t };
            Assert.Equal(QuadRemeshStatus.Success, qr.Compute());
            Assert.True(qr.RefinementSplits > 0);
        }

        // with a given Field there is no refinement (the field belongs to the mesh): the backstop reports the open result of master, the same bits
        [Fact]
        public void GivenField_IsNotRefined_AndTheBackstopKeepsTheOpenResult()
        {
            DMesh3 m = UnitBox(11);
            var cf = new CrossField(m);
            Assert.Equal(CrossFieldStatus.Success, cf.Compute());
            var qr = new QuadRemesher(m) { Field = cf, TargetEdgeLength = T };
            Assert.Equal(QuadRemeshStatus.NoFaces, qr.Compute());
            Assert.Equal(0, qr.RefinementSplits);
            var old = new QuadRemesher(m) { Field = cf, TargetEdgeLength = T, ClosedOutputGuard = false };
            Assert.Equal(QuadRemeshStatus.Success, old.Compute());
            Assert.Equal(QuadBooleanScenarioShapes.Hash(old.Result), QuadBooleanScenarioShapes.Hash(qr.Result));
        }

        // the guard off (the hook of the comparison tests) is the behaviour of master: the coarse inputs give Success with a hole there, which
        // shows that the inputs above are the defect (and not only a different result)
        [Theory]
        [InlineData("box-ev11")]
        [InlineData("sphere-ev12")]
        [InlineData("tee")]
        public void WithoutTheGuard_TheCoarseInputsHaveAHole(string name)
        {
            double t;
            DMesh3 m = Input(name, out t);
            var qr = new QuadRemesher(m) { TargetEdgeLength = t, ClosedOutputGuard = false };
            Assert.Equal(QuadRemeshStatus.Success, qr.Compute());
            Assert.True(qr.DroppedFaces > 0);
            Assert.True(PolyMeshMetrics.Compute(qr.Result).BoundaryVertices > 0);
        }

        // an input whose first run is closed is not refined: the same bits as without the guard (default and PreserveCreases, PureQuads), and so
        // as on master; an open input is never refined either
        [Theory]
        [InlineData("box-ev21", "default")]
        [InlineData("box-ev21", "creases")]
        [InlineData("box-ev11", "creases")]       // closed at the first run already (#1797 lists it as closed with PreserveCreases)
        [InlineData("torus", "default")]
        [InlineData("torus", "pure")]
        [InlineData("open-patch", "default")]
        public void InputThatNeedsNoRefinement_IsBitIdenticalToTheRunWithoutTheGuard(string name, string mode)
        {
            DMesh3 m = name == "box-ev21" ? UnitBox(21) : name == "box-ev11" ? UnitBox(11) : name == "torus" ? CrossFieldShapes.TorusMesh() : CrossFieldShapes.OpenPatch(12);
            double t = name == "torus" ? 0.2 : name == "open-patch" ? 0.12 : T;
            Func<bool, QuadRemesher> run = guard => {
                var q = new QuadRemesher(new DMesh3(m)) { TargetEdgeLength = t, PreserveCreases = mode == "creases", PureQuads = mode == "pure", ClosedOutputGuard = guard };
                Assert.Equal(QuadRemeshStatus.Success, q.Compute());
                return q;
            };
            QuadRemesher with = run(true), without = run(false);
            Assert.Equal(0, with.RefinementSplits);
            Assert.Equal(QuadBooleanScenarioShapes.Hash(without.Result), QuadBooleanScenarioShapes.Hash(with.Result));
            if (name == "open-patch") Assert.True(PolyMeshMetrics.Compute(with.Result).BoundaryVertices > 0);       // (open: the guard does not apply)
        }

        // invariance over Similarity.All() of a refined result (the tee: one triangle face on master): closed in every frame, the same polygon mesh
        // bit for bit, scaled, under 2^k
        public static IEnumerable<object[]> Frames() => Similarity.Names();

        [Theory, MemberData(nameof(Frames))]
        public void RefinedResult_IsInvariantUnderSimilarities(string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            DMesh3 m = QuadBooleanScenarioShapes.Shape("tee");
            var baseQr = new QuadRemesher(new DMesh3(m)) { TargetEdgeLength = T };
            baseQr.Compute();
            PolyMeshMetrics a = QuadBooleanScenarioShapes.AssertClosed(baseQr, 2, "identity");
            var qr = new QuadRemesher(Invariance.Transformed(m, sim)) { TargetEdgeLength = sim.Scale * T };
            qr.Compute();
            PolyMeshMetrics b = QuadBooleanScenarioShapes.AssertClosed(qr, 2, frame);
            Assert.True(qr.RefinementSplits > 0);
            if (sim.IsExact) {
                Assert.Equal(baseQr.RefinementSplits, qr.RefinementSplits);
                Assert.Equal(QuadBooleanScenarioShapes.Hash(baseQr.Result), QuadBooleanScenarioShapes.Hash(qr.Result, sim.Scale));
            } else {
                Assert.InRange(b.Faces, 0.9 * a.Faces, 1.1 * a.Faces);
                Assert.True(b.QuadFraction >= 0.8, frame + ": quads " + b.QuadFraction);
            }
        }

        // reuse (Compute twice on one instance) and determinism (repeated runs, serial equals parallel) of a refined result
        [Fact]
        public void RefinedResult_IsReusableDeterministicAndSerialEqualsParallel()
        {
            DMesh3 m = QuadBooleanScenarioShapes.Shape("box-cyl");
            var qr = new QuadRemesher(m) { TargetEdgeLength = T };
            qr.Compute();
            QuadBooleanScenarioShapes.AssertClosed(qr, 0, "first");
            ulong h = QuadBooleanScenarioShapes.Hash(qr.Result);
            int splits = qr.RefinementSplits;
            Assert.True(splits > 0);
            qr.Compute();
            QuadBooleanScenarioShapes.AssertClosed(qr, 0, "second Compute");
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(qr.Result));
            Assert.Equal(splits, qr.RefinementSplits);
            var again = new QuadRemesher(QuadBooleanScenarioShapes.Shape("box-cyl")) { TargetEdgeLength = T };
            again.Compute();
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(again.Result));
            var serial = new QuadRemesher(QuadBooleanScenarioShapes.Shape("box-cyl")) { TargetEdgeLength = T, Parallel = false };
            serial.Compute();
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(serial.Result));
            // a Compute on the instance with the guard off: the counter of the refinement is reset
            qr.ClosedOutputGuard = false;
            qr.Compute();
            Assert.Equal(0, qr.RefinementSplits);
        }

        // the refined copy: edges of at most the bound, midpoints only (every new vertex is the midpoint of two others), the input's vertices kept
        // with their ids, deterministic; null if nothing is longer, and null above the size budget (a target far below the mesh size)
        [Fact]
        public void RefinedCopy_SplitsToTheBound_AndRespectsTheBudget()
        {
            DMesh3 m = UnitBox(3);
            int splits;
            Assert.Null(QuadRemesher.RefinedCopy(m, 1.0, out splits));       // the longest edge is 0.707
            Assert.Equal(0, splits);
            DMesh3 r = QuadRemesher.RefinedCopy(m, 0.05, out splits);
            Assert.NotNull(r);
            Assert.True(r.CheckValidity(eFailMode: FailMode.ReturnOnly));
            Assert.True(r.IsClosed());
            Assert.Equal(m.VertexCount + splits, r.VertexCount);
            foreach (int v in m.VertexIndices()) Assert.Equal(m.GetVertex(v), r.GetVertex(v));
            foreach (int e in r.EdgeIndices()) {
                Index2i ev = r.GetEdgeV(e);
                Assert.True(r.GetVertex(ev.a).Distance(r.GetVertex(ev.b)) <= 0.05);
            }
            int splits2;
            Assert.Equal(PortableMath.Hash(r), PortableMath.Hash(QuadRemesher.RefinedCopy(m, 0.05, out splits2)));
            Assert.Equal(splits, splits2);
            // the budget: 4 times the input's triangles plus 250000, estimated before the splits (8 per bound^2 of area): a unit box at 1e-4 would
            // need some 10^9 and is refused at once
            var sw = Stopwatch.StartNew();
            Assert.Null(QuadRemesher.RefinedCopy(m, 1e-4, out splits));
            Assert.True(sw.Elapsed.TotalSeconds < 5);         // (an O(n) estimate on 12 triangles)
            // and during the splits: a strip of 1 x 1e-9 (two triangles, an estimate of 8002) at a bound of 1e-6 needs some 2 10^6 triangles along
            // its long edges, more than the 250008 of its budget
            var strip = new DMesh3();
            int s0 = strip.AppendVertex(new Vector3d(0, 0, 0)), s1 = strip.AppendVertex(new Vector3d(1, 0, 0));
            int s2 = strip.AppendVertex(new Vector3d(1, 1e-9, 0)), s3 = strip.AppendVertex(new Vector3d(0, 1e-9, 0));
            strip.AppendTriangle(s0, s1, s2); strip.AppendTriangle(s0, s2, s3);
            sw.Restart();
            Assert.Null(QuadRemesher.RefinedCopy(strip, 1e-6, out splits));
            Assert.Equal(0, splits);
            Assert.True(sw.Elapsed.TotalSeconds < 10);        // (about 0.3 s alone; a generous bound for the load of a full run)
            Assert.NotNull(QuadRemesher.RefinedCopy(strip, 0.01, out splits));     // (within the budget at a coarser bound)
            // and the remesher: the first run gives no face, the copy is over budget, the status stays NoFaces (fast, no blow-up)
            var qr = new QuadRemesher(m) { TargetEdgeLength = 2e-4 };
            Assert.Equal(QuadRemeshStatus.NoFaces, qr.Compute());
            Assert.Equal(0, qr.RefinementSplits);
            // a target in the middle (the review of #1812: 0.02 on this box refined to 393k triangles and took 10 s): over the budget, the fast NoFaces
            sw.Restart();
            var mid = new QuadRemesher(m) { TargetEdgeLength = 0.02 };
            Assert.Equal(QuadRemeshStatus.NoFaces, mid.Compute());
            Assert.Equal(0, mid.RefinementSplits);
            Assert.True(sw.Elapsed.TotalSeconds < 5, "0.02: " + sw.Elapsed.TotalSeconds + " s");     // (milliseconds alone, against 10 s alone before)
            // and one that the budget admits: a closed result
            var fine = new QuadRemesher(m) { TargetEdgeLength = 0.05 };
            Assert.Equal(QuadRemeshStatus.Success, fine.Compute());
            Assert.True(fine.RefinementSplits > 0);
            Assert.True(fine.RefinementSeconds > 0);
            Assert.Equal(0, PolyMeshMetrics.Compute(fine.Result).BoundaryVertices);
        }

        // an edge whose triangles are all degenerate (the cross field's test) is not split: its midpoint would be a vertex with only degenerate
        // triangles, which the cross field refuses (InvalidMesh)
        [Fact]
        public void RefinedCopy_DoesNotSplitAnEdgeOfDegenerateTrianglesOnly()
        {
            // the edge a-b (length 2) between two zero-area triangles a-b-c and b-a-q (c and q on the segment), with good triangles on their
            // other edges
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(2, 0, 0));
            int c = m.AppendVertex(new Vector3d(0.5, 0, 0)), q = m.AppendVertex(new Vector3d(1.5, 0, 0));
            int d1 = m.AppendVertex(new Vector3d(1.25, 1, 0)), d2 = m.AppendVertex(new Vector3d(0.25, 1, 0));
            int e1 = m.AppendVertex(new Vector3d(0.75, -1, 0)), e2 = m.AppendVertex(new Vector3d(1.75, -1, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(b, a, q);
            m.AppendTriangle(c, b, d1); m.AppendTriangle(a, c, d2);
            m.AppendTriangle(q, a, e1); m.AppendTriangle(b, q, e2);
            int splits;
            DMesh3 r = QuadRemesher.RefinedCopy(m, 0.4, out splits);
            Assert.NotNull(r);
            Assert.True(splits > 0);
            Assert.NotEqual(DMesh3.InvalidID, r.FindEdge(a, b));         // not split
            foreach (int v in r.VertexIndices()) {
                if (v < m.MaxVertexID) continue;
                bool any = false;
                foreach (int t in r.VtxTrianglesItr(v)) {
                    Index3i tv = r.GetTriangle(t);
                    if (!new TriangleFrame(r.GetVertex(tv.a), r.GetVertex(tv.b), r.GetVertex(tv.c)).Degenerate) any = true;
                }
                Assert.True(any, "new vertex " + v + " has only degenerate triangles");
            }
        }
    }
}
