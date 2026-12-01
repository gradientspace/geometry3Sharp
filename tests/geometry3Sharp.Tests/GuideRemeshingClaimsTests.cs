using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The claims of docs/guides/remeshing-and-deformation.md that the contract audit (#1786 section 3) found without a test, or only
    /// partly pinned; each test names its claim. The claims that were tested already keep their tests (the mapping is in
    /// docs/qa/guide-claims.md).
    /// </summary>
    public class GuideRemeshingClaimsTests
    {
        static DMesh3 Sphere(int n = 6) => new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = n }.Generate().MakeDMesh();

        // the guide, found from the test's directory upwards
        static string GuidePath()
        {
            for (var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent) {
                string f = System.IO.Path.Combine(dir.FullName, "docs", "guides", "remeshing-and-deformation.md");
                if (System.IO.File.Exists(f)) return f;
            }
            throw new System.IO.FileNotFoundException("docs/guides/remeshing-and-deformation.md above " + AppContext.BaseDirectory);
        }

        // a flat open grid of n x n quads in the unit square (z = 0)
        static DMesh3 Grid(int n)
        {
            var m = new DMesh3();
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) m.AppendVertex(new Vector3d((double)i / n, (double)j / n, 0));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    int a = j * (n + 1) + i;
                    m.AppendTriangle(a, a + 1, a + n + 2);
                    m.AppendTriangle(a, a + n + 2, a + n + 1);
                }
            return m;
        }

        // Guide claim: remeshing-and-deformation#remesher (upstream defaults do not guard against flipped normals, slivers or
        // self-intersections; the safeguards are opt-in; RejectInvertingPasses is on by default; MaxDeviation default 0 = off)
        [Fact]
        public void Guide_Remesher_Defaults_OnlyTheInversionGuardIsOn()
        {
            var r = new Remesher(Sphere());
            Assert.True(r.RejectInvertingPasses);
            Assert.False(r.PreventNormalFlips);
            Assert.Equal(0.0, r.MinTriangleQuality);
            Assert.False(r.PreventSelfIntersections);
            Assert.Equal(0.0, r.MaxDeviation);
            Assert.False(r.EnableSmoothInPlace);
            Assert.Equal(0, r.InvertingPassesRejected);
        }

        // Guide claim: remeshing-and-deformation#safeguards (PreserveBoundaryAndFeatures also pins bowtie vertices: the shared apex of two
        // cones keeps its position and stays a bowtie through a remesh)
        [Fact]
        public void Guide_PreserveBoundaryAndFeatures_PinsABowtieVertex()
        {
            DMesh3 m = ReducerIssueCasesTests.DoubleCone(16, 3);
            Assert.True(m.IsBowtieVertex(0));
            var r = new Remesher(m);
            r.SetTargetEdgeLength(0.15);
            MeshConstraintUtil.PreserveBoundaryAndFeatures(r, creaseAngle: 40);
            Assert.True(r.Constraints.GetVertexConstraint(0).Fixed);
            for (int i = 0; i < 5; ++i) r.BasicRemeshPass();
            Assert.True(m.IsVertex(0));
            Assert.Equal(Vector3d.Zero, m.GetVertex(0));
            Assert.True(m.IsBowtieVertex(0));
        }

        // Guide claim: remeshing-and-deformation#quality-pass (TargetMinAngleDegrees 30; PinCreaseCorners default true, MergeCreases
        // default false; PreventSelfIntersections default on; TwoSided opt-in)
        [Fact]
        public void Guide_RemeshQualityPass_Defaults()
        {
            DMesh3 m = Sphere();
            var p = new RemeshQualityPass(new DMesh3(m), m);
            Assert.Equal(30.0, p.TargetMinAngleDegrees);
            Assert.True(p.PinCreaseCorners);
            Assert.False(p.MergeCreases);
            Assert.True(p.PreventSelfIntersections);
            Assert.False(p.TwoSided);
            Assert.Equal(0.0, p.MaxDeviation);
        }

        // Guide claim: remeshing-and-deformation#quality-pass (refusals: TargetMinAngleDegrees or CreaseAngleDegrees outside [0, 180], a NaN
        // or negative MaxTriangleGrowth, or a negative MaxPasses are InvalidInput, nothing done, Error names the cause)
        [Fact]
        public void Guide_RemeshQualityPass_OptionsOutOfRange_AreInvalidInput_NothingDone_TheErrorNamesTheOption()
        {
            DMesh3 reference = Sphere();
            var cases = new List<(string option, Action<RemeshQualityPass> set)>();
            foreach (double bad in new[] { -1, 180.5, double.NaN }) {
                cases.Add(("TargetMinAngleDegrees", p => p.TargetMinAngleDegrees = bad));
                cases.Add(("CreaseAngleDegrees", p => p.CreaseAngleDegrees = bad));
            }
            foreach (double bad in new[] { -0.01, double.NaN }) cases.Add(("MaxTriangleGrowth", p => p.MaxTriangleGrowth = bad));
            cases.Add(("MaxPasses", p => p.MaxPasses = -1));
            foreach (var (option, set) in cases) {
                DMesh3 m = new DMesh3(reference);
                var pass = new RemeshQualityPass(m, reference) { MaxDeviation = 0.01 };
                set(pass);
                RemeshQualityResult r = pass.Compute();
                Assert.Equal(RemeshQualityStatus.InvalidInput, r.Status);
                Assert.Contains(option, r.Error);
                Assert.Equal("", Invariance.Difference(reference, m));
            }
            // the bounds themselves are allowed
            foreach (double ok in new[] { 0.0, 180.0 }) {
                var pass = new RemeshQualityPass(new DMesh3(reference), reference) { MaxDeviation = 0.01, TargetMinAngleDegrees = ok, CreaseAngleDegrees = ok };
                Assert.NotEqual(RemeshQualityStatus.InvalidInput, pass.Compute().Status);
            }
        }

        // Guide claim: remeshing-and-deformation#reducer (PreserveBoundaryShape and PreventFoldOver on by default; the bounds and
        // guards are opt-in)
        [Fact]
        public void Guide_Reducer_Defaults()
        {
            var r = new Reducer(Sphere());
            Assert.True(r.PreserveBoundaryShape);
            Assert.True(r.PreventFoldOver);
            Assert.False(r.MaxDeviationTwoSided);
            Assert.False(r.FastCollapseEndpointFallback);
            Assert.False(r.PreventSelfIntersections);
        }

        // Guide claim: remeshing-and-deformation#reducer (bowtie vertices are pinned automatically: the shared apex of two cones
        // keeps its position and stays a bowtie, also when the reduction goes as far as it can)
        [Fact]
        public void Guide_Reducer_ABowtieVertex_KeepsItsPosition()
        {
            DMesh3 input = ReducerIssueCasesTests.DoubleCone(32, 4);
            Assert.True(input.IsBowtieVertex(0));
            foreach (int target in new[] { 64, 4 }) {
                DMesh3 m = new DMesh3(input);
                new Reducer(m).ReduceToTriangleCount(target);
                Assert.True(m.TriangleCount < input.TriangleCount);
                Assert.True(m.IsVertex(0));
                Assert.Equal(Vector3d.Zero, m.GetVertex(0));
                Assert.True(m.IsBowtieVertex(0));
            }
        }

        // Guide claim: remeshing-and-deformation#reducer (PartitionedReducer: 8 fixed slabs; returns a new mesh without attributes;
        // the input is not changed)
        [Fact]
        public void Guide_PartitionedReducer_EightSlabs_ANewMeshWithoutAttributes_TheInputUnchanged()
        {
            Assert.Equal(8, PartitionedReducer.Slabs);
            DMesh3 input = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 16 }.Generate().MakeDMesh();
            input.EnableVertexColors(new Vector3f(1, 0, 0));
            input.EnableTriangleGroups(3);
            Assert.True(input.HasVertexNormals);
            DMesh3 before = new DMesh3(input);
            DMesh3 result = new PartitionedReducer().Reduce(input, MathUtil.SqrtTwo * 1e-4);
            Assert.NotNull(result);
            Assert.NotSame(input, result);
            Assert.True(result.TriangleCount < input.TriangleCount, $"{result.TriangleCount} of {input.TriangleCount}");
            Assert.False(result.HasVertexNormals); Assert.False(result.HasVertexColors); Assert.False(result.HasVertexUVs); Assert.False(result.HasTriangleGroups);
            Assert.Equal("", Invariance.Difference(before, input));
        }

        // Guide claim: remeshing-and-deformation#quad (an explicit TargetEdgeLength is required; SizeAdaptation Off by default with
        // SizeAdaptationMinGain 20 %; CornerAngleDegrees and CreaseAngleDegrees 30; PreserveCreases, PureQuads and SizeFunction opt-in;
        // IntegrableFrames.BoundarySpacingWeight 0.05, SizeWeight 1, MaxSpacingRatio 2.5)
        [Fact]
        public void Guide_QuadRemesher_Defaults_AndTheTargetEdgeLengthIsRequired()
        {
            DMesh3 m = Sphere();
            var q = new QuadRemesher(m);
            Assert.Equal(SizeAdaptationMode.Off, q.SizeAdaptation);
            Assert.Equal(0.2, q.SizeAdaptationMinGain);
            Assert.Equal(30.0, q.CornerAngleDegrees);
            Assert.Equal(30.0, q.CreaseAngleDegrees);
            Assert.False(q.PreserveCreases); Assert.False(q.PureQuads); Assert.Null(q.SizeFunction);
            var f = new IntegrableFrames(m, null);
            Assert.Equal(0.05, f.BoundarySpacingWeight);
            Assert.Equal(1.0, f.SizeWeight);
            Assert.Equal(2.5, f.MaxSpacingRatio);
            // no TargetEdgeLength: InvalidInput, naming it
            Assert.Equal(QuadRemeshStatus.InvalidInput, q.Compute());
            Assert.Contains("TargetEdgeLength", q.Error);
        }

        // Guide claim: remeshing-and-deformation#safeguards (RemeshSizing.FromCurvature: the lengths are at least minEdgeLength, default 1e-3
        // of the diagonal)
        [Fact]
        public void Guide_FromCurvature_TheDefaultFloor_IsAThousandthOfTheDiagonal()
        {
            DMesh3 s = Sphere(12);
            double diag = s.CachedBounds.DiagonalLength;
            // eps so small that the formula's length (sqrt(6 eps / k), k about 1) is far below the floor
            double eps = 1e-12;
            Func<Vector3d, double> byDefault = RemeshSizing.FromCurvature(s, eps), noFloor = RemeshSizing.FromCurvature(s, eps, 0);
            Vector3d p = s.GetVertex(0);
            Assert.True(noFloor(p) < 1e-5, $"{noFloor(p)}");
            Assert.Equal(1e-3 * diag, byDefault(p), 1e-9 * diag);
        }

        // Guide claim: remeshing-and-deformation#deform (mutability: ArapMeshDeformer and BiharmonicMeshDeformer return a new
        // mesh and leave theirs unchanged; LaplacianMeshDeformer.SolveAndUpdateMesh changes the mesh in place)
        [Fact]
        public void Guide_Deformers_ArapAndBiharmonicReturnANewMesh_LaplacianSolveAndUpdateMeshIsInPlace()
        {
            DMesh3 grid = Grid(6);
            var handles = new Dictionary<int, Vector3d>();
            foreach (int v in grid.VertexIndices()) {
                Vector3d p = grid.GetVertex(v);
                if (p.x == 0) handles[v] = p;
                else if (p.x == 1) handles[v] = p + new Vector3d(0, 0, 0.2);
            }
            foreach (Func<DMesh3, (bool ok, DMesh3 result)> run in new Func<DMesh3, (bool, DMesh3)>[] {
                g => { var r = new ArapMeshDeformer(g).Compute(handles); return (r.Status == ArapMeshDeformer.Status.Success, r.Mesh); },
                g => { var r = new BiharmonicMeshDeformer(g).Compute(handles); return (r.Status == BiharmonicMeshDeformer.Status.Success, r.Mesh); } }) {
                DMesh3 input = new DMesh3(grid);
                var (ok, result) = run(input);
                Assert.True(ok);
                Assert.NotSame(input, result);
                Assert.Equal("", Invariance.Difference(grid, input));
                int moved = handles.Keys.First(v => grid.GetVertex(v).x == 1);
                Assert.Equal(handles[moved], result.GetVertex(moved));
            }
            DMesh3 lm = new DMesh3(grid);
            var lap = new LaplacianMeshDeformer(lm);
            foreach (var h in handles) lap.SetConstraint(h.Key, h.Value, 100, true);
            Assert.True(lap.SolveAndUpdateMesh());
            int mv = handles.Keys.First(v => grid.GetVertex(v).x == 1);
            Assert.Equal(handles[mv], lm.GetVertex(mv));
        }

        // Guide claim: remeshing-and-deformation#plane-cut (Cut removes the positive half-space, the planeNormal side, in place; FillHoles
        // caps the closed CutLoops with SimpleHoleFiller, one triangle for a 3-vertex loop, else a fan around a new centroid vertex; open CutSpans are not filled)
        [Fact]
        public void Guide_PlaneCut_RemovesThePositiveSide_FillHolesCapsTheLoops_NotTheSpans()
        {
            DMesh3 s = Sphere(8);
            var cut = new MeshPlaneCut(s, new Vector3d(0, 0, 0.1), Vector3d.AxisZ);
            Assert.True(cut.Cut());
            Assert.All(s.VertexIndices(), v => Assert.True(s.GetVertex(v).z <= 0.1 + 1e-12));
            Assert.Single(cut.CutLoops);
            int loopVerts = cut.CutLoops[0].VertexCount, vertsBefore = s.VertexCount;
            Assert.True(cut.FillHoles());
            Assert.Equal(vertsBefore + 1, s.VertexCount);                 // one centroid vertex
            Assert.Equal(loopVerts, cut.LoopFillTriangles[0].Length);       // a fan: one triangle per loop edge
            Assert.True(s.IsClosed());
            // an open grid cut across: one open span, nothing to fill
            DMesh3 g = Grid(4);
            var gc = new MeshPlaneCut(g, new Vector3d(0.6, 0, 0), Vector3d.AxisX);
            Assert.True(gc.Cut());
            Assert.True(gc.FoundOpenSpans);
            Assert.Empty(gc.CutLoops);
            Assert.Single(gc.CutSpans);
            int t = g.TriangleCount;
            Assert.True(gc.FillHoles());
            Assert.Equal(t, g.TriangleCount);
        }
        // Guide claim: remeshing-and-deformation#overview (the C# snippets of the guide, verbatim but for the mesh and the variable names they need:
        // they compile and run; the envelope snippet named MeshEnvelope.EnvelopeStatus, which does not exist: the enum is gs.EnvelopeStatus)
        [Fact]
        public void Guide_Snippets_CompileAndRun()
        {
            // the lines copied below are the guide's (a change of a snippet in the guide fails here until the copy follows it)
            string guide = System.IO.File.ReadAllText(GuidePath());
            foreach (string line in new[] {
                "remesher.SetProjectionTarget(MeshProjectionTarget.Auto(mesh));",
                "MeshConstraintUtil.PreserveBoundaryAndFeatures(remesher, creaseAngle: 40);",
                "MeshConstraintUtil.PinSharpVertices(remesher, minAngleDeficit: 75);",
                "if (remesher.ModifiedEdgesLastPass < 0.15 * mesh.EdgeCount)",
                "var pass = new RemeshQualityPass(remeshed, input) { MaxDeviation = 0.005 * input.CachedBounds.DiagonalLength };",
                "RemeshQualityResult r = pass.Compute();",
                "var remesher = new CertifiedRemesher { MaxBallRadius = 0.1 };",
                "DMesh3 result = remesher.Status == CertifiedRemesher.ResultStatus.Certified ? remesher.Result : null;",
                "reducer.ReduceToTriangleCount(1000);",
                "var envelope = new MeshEnvelope(reference, 0.01);",
                "bool inside = envelope.Status == EnvelopeStatus.Ready",
                "&& envelope.ContainsTriangle(a, b, c);" })
                Assert.Contains(line, guide);
            {   // isotropic remeshing
                DMesh3 mesh = Sphere(8);
                var remesher = new Remesher(mesh);
                remesher.SetTargetEdgeLength(0.5);
                remesher.SetProjectionTarget(MeshProjectionTarget.Auto(mesh));
                MeshConstraintUtil.PreserveBoundaryAndFeatures(remesher, creaseAngle: 40);
                MeshConstraintUtil.PinSharpVertices(remesher, minAngleDeficit: 75);
                remesher.PreventNormalFlips = true;
                remesher.MinTriangleQuality = 0.2;
                for (int i = 0; i < 50; ++i) {
                    remesher.BasicRemeshPass();
                    if (remesher.ModifiedEdgesLastPass < 0.15 * mesh.EdgeCount)
                        break;
                }
                Assert.True(mesh.IsClosed());
            }
            {   // the quality pass
                DMesh3 input = Sphere(8);
                DMesh3 remeshed = new DMesh3(input);
                var pass = new RemeshQualityPass(remeshed, input) { MaxDeviation = 0.005 * input.CachedBounds.DiagonalLength };
                RemeshQualityResult r = pass.Compute();
                Assert.True(r.MinAngleAfter >= r.MinAngleBefore);
            }
            {   // certified remeshing (compiled, not run here: CertifiedRemesherTests run it)
                Func<DMesh3, DMesh3> certified = mesh => {
                    var remesher = new CertifiedRemesher { MaxBallRadius = 0.1 };
                    remesher.Compute(mesh);
                    DMesh3 result = remesher.Status == CertifiedRemesher.ResultStatus.Certified ? remesher.Result : null;
                    return result;
                };
                Assert.NotNull(certified);
            }
            {   // simplification
                DMesh3 mesh = Sphere(16);
                var reducer = new Reducer(mesh) {
                    MaxDeviation = 0.01,
                    PreventSelfIntersections = true
                };
                reducer.ReduceToTriangleCount(1000);
                Assert.True(mesh.TriangleCount <= 1000);
            }
            {   // the envelope
                DMesh3 reference = Sphere(8);
                Vector3d a = reference.GetVertex(reference.GetTriangle(0).a), b = reference.GetVertex(reference.GetTriangle(0).b), c = reference.GetVertex(reference.GetTriangle(0).c);
                var envelope = new MeshEnvelope(reference, 0.01);
                bool inside = envelope.Status == EnvelopeStatus.Ready
                    && envelope.ContainsTriangle(a, b, c);
                Assert.True(inside);
            }
        }
    }
}
