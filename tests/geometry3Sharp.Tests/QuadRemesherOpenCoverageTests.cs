using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2063: a coarse open input whose edges exceed the target edge length gave Success with a few faces (the 8 x 8 height grid at 0.085: one
    /// face, 0.4 % of its area). Now such an input is run once more on a refined copy, and Success on an open input covers at least half of
    /// it. Public API only, so these tests run against the library of master too (where they fail); the internals are in
    /// QuadRemesherOpenCoverageGuardTests.
    /// </summary>
    public class QuadRemesherOpenCoverageTests
    {
        // the input of #2063 (found by the pipeline fuzzer, chain "patch 8 3 | QuadRemesh 3"): edges 0.125, z = 0.15 sin(3x + 3) cos(2y)
        internal static DMesh3 Grid(int n) => ScenarioInputs.HeightGridMesh(n, 1, (x, y) => 0.15 * Math.Sin(3 * x + 3) * Math.Cos(2 * y));

        // the area of the result's faces (triangulated) over the input's: a ratio, the same at every scale
        internal static double Coverage(QuadRemesher q, DMesh3 input) =>
            q.Result == null ? 0 : Invariance.Area(q.Result.ToDMesh3(out int[] _)) / Invariance.Area(input);

        internal static void AssertCovers(QuadRemesher q, DMesh3 input, double least, string what)
        {
            Assert.True(q.Status == QuadRemeshStatus.Success, what + ": " + q.Status + " " + q.Error);
            DMesh3 t = q.Result.ToDMesh3(out int[] _);
            Assert.True(Invariance.AllFinite(t), what + ": non-finite vertices");
            Assert.Equal(0, PolyMeshMetrics.Compute(q.Result).NonManifoldEdges);
            double c = Coverage(q, input);
            Assert.True(c >= least, what + ": the faces cover " + c.ToString("F3") + " of the input (" + q.Result.FaceCount + " faces)");
        }

        // master: Success with 1, 6 and 7 faces (0.4 %, 2.4 %, 2.8 % of the area)
        [Theory]
        [InlineData(0.085)]
        [InlineData(0.087)]
        [InlineData(0.09)]
        public void CoarseOpenGrid_IsCovered(double target)
        {
            DMesh3 m = Grid(8);
            var q = new QuadRemesher(m) { TargetEdgeLength = target };
            q.Compute();
            // (the refined run covers 0.999 of it; about one face per target^2)
            AssertCovers(q, m, 0.95, "8 x 8 at " + target);
            Assert.InRange(q.Result.FaceCount, 0.6 / (target * target), 1.6 / (target * target));
        }

        // a coarse run that covers more than half but not the input (the flat 8 x 8 grid at 0.12: 0.68 on master, 52 faces) is retried on the
        // refined copy and the better run kept
        [Fact]
        public void CoarseOpenGrid_PartlyCovered_IsRetriedAndCovered()
        {
            DMesh3 m = ScenarioInputs.HeightGridMesh(8, 1, (x, y) => 0);
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.12 };
            q.Compute();
            AssertCovers(q, m, 0.95, "flat 8 x 8 at 0.12");
        }

        // two components: the coarse grid of #2063 next to a fine grid 12 times its area. Summed over the mesh, the faces of the fine one
        // cover 0.92 of it on master, and the coarse one is all but lost (0.007): the retry is triggered per component
        [Fact]
        public void TwoComponents_TheCoarseOneIsNotHiddenByTheCoveredOne()
        {
            DMesh3 m = Grid(8);
            DMesh3 fine = ScenarioInputs.HeightGridMesh(56, 3.5, (x, y) => 0);
            MeshTransforms.Translate(fine, new Vector3d(2, 0, 0));
            new MeshEditor(m).AppendMesh(fine);
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.085 };
            q.Compute();
            AssertCovers(q, m, 0.95, "both");
            DMesh3 t = q.Result.ToDMesh3(out int[] _);
            double coarse = t.TriangleIndices().Where(i => t.GetTriCentroid(i).x < 1.5).Sum(i => t.GetTriArea(i));
            Assert.True(coarse >= 0.95 * Invariance.Area(Grid(8)), "the coarse component is covered " + coarse / Invariance.Area(Grid(8)));
        }

        // an nx x ny grid of flat cells over [x0, x0 + w] x [y0, y0 + h], z = 0
        internal static DMesh3 Rect(int nx, int ny, double x0, double y0, double w, double h)
        {
            var m = new DMesh3();
            int[,] id = new int[nx + 1, ny + 1];
            for (int j = 0; j <= ny; ++j)
                for (int i = 0; i <= nx; ++i) id[i, j] = m.AppendVertex(new Vector3d(x0 + w * i / nx, y0 + h * j / ny, 0));
            for (int j = 0; j < ny; ++j)
                for (int i = 0; i < nx; ++i) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        internal static DMesh3 WithPart(DMesh3 m, DMesh3 part) { var r = new DMesh3(m); new MeshEditor(r).AppendMesh(part); return r; }

        // a small separate component below the lattice size (a scan's debris island: a 0.04 x 0.04 patch of 4 x 4 cells) or a narrow one (a
        // 1 x 0.03 strip) next to a fine grid: the small part may stay uncovered, the remesh is a Success that covers the rest (the status
        // judges the total, area-weighted)
        [Theory]
        [InlineData("debris")]
        [InlineData("strip")]
        public void SmallOrNarrowComponent_DoesNotFailTheRemesh(string part)
        {
            DMesh3 m = WithPart(Rect(40, 40, 0, 0, 1, 1), part == "debris" ? Rect(4, 4, 1.5, 0.5, 0.04, 0.04) : Rect(40, 2, 0, 1.2, 1, 0.03));
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.05 };
            q.Compute();
            AssertCovers(q, m, 0.9, part);
        }

        // fail closed: a strip alone, 1 x 0.1 in cells of 0.01, at a target of 0.1 (one lattice cell across), and the refined copy adds nothing
        // (its edges are below half the target already): not a Success. On linux net10 the extraction finds 2 faces (19 % of it, Success on
        // master), which NoFaces keeps in Result with the coverage in Error; on windows net48 it finds none (NoFaces without a Result). The
        // extraction of this borderline strip is not the same across runtimes (QuadRemesher is not in the cross-target scope of
        // DeterministicApis.txt), and NoFaces covers both: the faces, if any, cover less than half. The fail-closed path with faces in Result is
        // also tested by GivenField_CoarseOpenGrid_IsNoFaces_WithTheFacesForDiagnosis (the same on both runtimes)
        [Fact]
        public void NarrowStripAlone_IsNoFaces()
        {
            DMesh3 m = Rect(100, 10, 0, 0, 1, 0.1);
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.1 };
            QuadRemeshStatus s = q.Compute();
            string diag = s + ", " + (q.Result == null ? "no Result" : q.Result.FaceCount + " faces") + ", field " + q.FieldStatus + ": " + q.Error;
            Assert.True(s == QuadRemeshStatus.NoFaces, diag);
            Assert.True(Coverage(q, m) < 0.5, "covers " + Coverage(q, m) + " (" + diag + ")");
            if (q.Result != null && q.Result.FaceCount > 0)
                Assert.True(q.Error != null && q.Error.Contains("cover"), diag);
        }

        // the control: the same surface on a 16 x 16 grid (edges 0.0625, below the targets) was covered before and is covered now
        [Theory]
        [InlineData(0.085)]
        [InlineData(0.087)]
        [InlineData(0.09)]
        public void FinerGrid_IsCoveredAsBefore(double target)
        {
            DMesh3 m = Grid(16);
            var q = new QuadRemesher(m) { TargetEdgeLength = target };
            q.Compute();
            AssertCovers(q, m, 0.95, "16 x 16 at " + target);
        }

        // invariance over Similarity.All(): covered in every frame, and at a power of two the same polygon mesh bit for bit, scaled
        public static IEnumerable<object[]> Frames() => Similarity.Names();

        [Theory, MemberData(nameof(Frames))]
        public void CoarseOpenGrid_IsInvariantUnderSimilarities(string frame)
        {
            const double T = 0.085;
            Similarity sim = Similarity.ByName(frame);
            DMesh3 m = Grid(8);
            var baseQ = new QuadRemesher(new DMesh3(m)) { TargetEdgeLength = T };
            baseQ.Compute();
            AssertCovers(baseQ, m, 0.95, "identity");
            DMesh3 moved = Invariance.Transformed(m, sim);
            var q = new QuadRemesher(moved) { TargetEdgeLength = sim.Scale * T };
            q.Compute();
            AssertCovers(q, moved, 0.95, frame);
            if (sim.IsExact)
                Assert.Equal(QuadBooleanScenarioShapes.Hash(baseQ.Result), QuadBooleanScenarioShapes.Hash(q.Result, sim.Scale));
            else
                Assert.InRange(q.Result.FaceCount, 0.9 * baseQ.Result.FaceCount, 1.1 * baseQ.Result.FaceCount);
        }

        // reuse (Compute twice on one instance) and determinism (a new instance, and the loops serial)
        [Fact]
        public void CoarseOpenGrid_IsReusableDeterministicAndSerialEqualsParallel()
        {
            const double T = 0.087;
            DMesh3 m = Grid(8);
            var q = new QuadRemesher(m) { TargetEdgeLength = T };
            q.Compute();
            AssertCovers(q, m, 0.95, "first");
            ulong h = QuadBooleanScenarioShapes.Hash(q.Result);
            q.Compute();
            AssertCovers(q, m, 0.95, "second Compute");
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(q.Result));
            var again = new QuadRemesher(Grid(8)) { TargetEdgeLength = T };
            again.Compute();
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(again.Result));
            var serial = new QuadRemesher(Grid(8)) { TargetEdgeLength = T, Parallel = false };
            serial.Compute();
            Assert.Equal(h, QuadBooleanScenarioShapes.Hash(serial.Result));
        }

        // fail closed: with a given Field there is no refined run (the field belongs to the input); the faces that cover 0.4 % of it are not a
        // Success but NoFaces, with those faces in Result and the reason in Error
        [Fact]
        public void GivenField_CoarseOpenGrid_IsNoFaces_WithTheFacesForDiagnosis()
        {
            DMesh3 m = Grid(8);
            var cf = new CrossField(m);
            Assert.Equal(CrossFieldStatus.Success, cf.Compute());
            var q = new QuadRemesher(m) { Field = cf, TargetEdgeLength = 0.085 };
            Assert.Equal(QuadRemeshStatus.NoFaces, q.Compute());
            Assert.NotNull(q.Result);
            Assert.True(q.Result.FaceCount > 0);
            Assert.Contains("cover", q.Error);
            Assert.True(Coverage(q, m) < 0.5);
        }
    }
}
