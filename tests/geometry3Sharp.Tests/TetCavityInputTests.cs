using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2081: MeshTetrahedralization filled an enclosed cavity silently (the hollow cube [0,2]^3 minus [0.5,1.5]^3 gave Success with one boundary
    /// shell and 16 % more volume). An input with a closed inward shell inside an outward one is refused now (status CavityInput). Public API of
    /// master only (the status is compared by its name), so these tests run against the library of master too, where the refusals fail; the
    /// new members are tested in TetCavityInputOptionTests.
    /// </summary>
    public class TetCavityInputTests
    {
        // a coarse wrap keeps the runs short (the default resolution is tested elsewhere)
        internal const double Alpha = 10;

        internal static DMesh3 With(DMesh3 a, DMesh3 b) { var r = new DMesh3(a); new MeshEditor(r).AppendMesh(b); return r; }
        internal static DMesh3 Reversed(DMesh3 a) { var r = new DMesh3(a); r.ReverseOrientation(false); return r; }

        internal static DMesh3 Input(string name)
        {
            DMesh3 outer = ScenarioParts.Box(Vector3d.Zero, new Vector3d(2, 2, 2)), inner = ScenarioParts.Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 1.5));
            switch (name) {
                case "hollow cube": return With(outer, Reversed(inner));
                case "hollow sphere": return With(ScenarioParts.Sphere(Vector3d.Zero, 2, 12), Reversed(ScenarioParts.Sphere(Vector3d.Zero, 1.4, 10)));
                case "hollow cube inside out": return Reversed(With(outer, Reversed(inner)));
                case "two boxes": return With(ScenarioParts.Box(Vector3d.Zero, Vector3d.One), ScenarioParts.Box(new Vector3d(2, 0, 0), new Vector3d(3, 1, 1)));
                case "box in box": return With(outer, inner);
            }
            throw new ArgumentException(name);
        }

        internal static double Volume(TetMesh3 t) => t.Tets.Sum(k => {
            Vector3d a = t.Vertices[k.a];
            return (t.Vertices[k.b] - a).Dot((t.Vertices[k.c] - a).Cross(t.Vertices[k.d] - a)) / 6;
        });

        internal static int Shells(TetMesh3 t)
        {
            var c = new MeshConnectedComponents(t.ToSurfaceMesh());
            c.FindConnectedT();
            return c.Count;
        }

        // the result checks of a Success: every tet positive, the boundary closed, finite, the shells and the volume as expected
        internal static void AssertResult(MeshTetrahedralization tm, int shells, double minVolume, double maxVolume, string what)
        {
            Assert.True(tm.Status == MeshTetrahedralization.TetStatus.Success, what + ": " + tm.Status);
            TetMesh3 t = tm.Result;
            Assert.NotNull(t);
            Assert.True(t.Tets.Count > 0);
            Assert.All(t.Vertices, v => Assert.True(v.IsFinite));
            foreach (Index4i k in t.Tets) {
                Vector3d a = t.Vertices[k.a];
                Assert.True((t.Vertices[k.b] - a).Dot((t.Vertices[k.c] - a).Cross(t.Vertices[k.d] - a)) > 0, what + ": a tet is not positive");
            }
            DMesh3 boundary = t.ToSurfaceMesh();
            Assert.True(boundary.IsClosed(), what + ": the boundary is not closed");
            Assert.Equal(shells, Shells(t));
            Assert.InRange(Volume(t), minVolume, maxVolume);
        }

        [Theory]
        [InlineData("hollow cube")]
        [InlineData("hollow sphere")]
        [InlineData("hollow cube inside out")]
        public void EnclosedCavity_IsRefused(string name)
        {
            var tm = new MeshTetrahedralization(Input(name)) { RelativeAlpha = Alpha };
            Assert.False(tm.Compute());
            Assert.Equal("CavityInput", tm.Status.ToString());
            Assert.Null(tm.Result);
        }

        // two disjoint boxes side by side: not nested, meshed as before (two shells, the volume of the two boxes plus the wrap's offset)
        [Fact]
        public void TwoDisjointBoxes_AreMeshed()
        {
            var tm = new MeshTetrahedralization(Input("two boxes")) { RelativeAlpha = Alpha };
            Assert.True(tm.Compute());
            AssertResult(tm, 2, 2.0, 2.1, "two boxes");
        }

        // a box inside a box with the same orientation is not a cavity (an insert in a housing, overlapping solids): the contract as before,
        // the solid of the outer box (one shell, its volume plus the wrap's offset; the inner box is inside the tets)
        [Fact]
        public void BoxInsideABox_SameOrientation_IsTheOuterSolid()
        {
            var tm = new MeshTetrahedralization(Input("box in box")) { RelativeAlpha = Alpha };
            Assert.True(tm.Compute());
            AssertResult(tm, 1, 8.0, 8.2, "box in box");
        }

        // invariance over Similarity.All(): refused in every frame; the disjoint boxes meshed in every frame, at a power of two bit for bit
        public static IEnumerable<object[]> Frames() => Similarity.Names();

        [Theory, MemberData(nameof(Frames))]
        public void Refusal_AndResult_AreInvariantUnderSimilarities(string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            var hollow = new MeshTetrahedralization(Invariance.Transformed(Input("hollow cube"), sim)) { RelativeAlpha = Alpha };
            Assert.False(hollow.Compute());
            Assert.Equal("CavityInput", hollow.Status.ToString());
            var baseTm = new MeshTetrahedralization(Input("two boxes")) { RelativeAlpha = Alpha };
            baseTm.Compute();
            var tm = new MeshTetrahedralization(Invariance.Transformed(Input("two boxes"), sim)) { RelativeAlpha = Alpha };
            Assert.True(tm.Compute(), frame + ": " + tm.Status);
            double s3 = sim.Scale * sim.Scale * sim.Scale;
            AssertResult(tm, 2, 2.0 * s3, 2.1 * s3, frame);
            if (sim.IsExact) {
                Assert.Equal(baseTm.Result.Tets, tm.Result.Tets);
                Assert.Equal(baseTm.Result.Vertices.Select(v => v * sim.Scale), tm.Result.Vertices);
            }
        }

        // reuse: Compute twice on one instance (the refusal both times), then on another input (a Success, no state of the refusal left)
        [Fact]
        public void Compute_Twice_ThenAnotherInput()
        {
            var tm = new MeshTetrahedralization(Input("hollow cube")) { RelativeAlpha = Alpha };
            Assert.False(tm.Compute());
            Assert.False(tm.Compute());
            Assert.Equal("CavityInput", tm.Status.ToString());
            Assert.Null(tm.Result);
            tm.Mesh = Input("box in box");
            Assert.True(tm.Compute());
            AssertResult(tm, 1, 8.0, 8.2, "after the refusal");
            tm.Mesh = Input("hollow cube");
            Assert.False(tm.Compute());
            Assert.Null(tm.Result);
            Assert.Null(tm.Targets);
        }
    }
}
