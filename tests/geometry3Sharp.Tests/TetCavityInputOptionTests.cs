using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2081, the new members: MeshTetrahedralization.Error and FillEnclosedCavities, TetStatus.CavityInput, and the detector
    /// MeshPostRepairCleanup.FindEnclosedCavities (the nesting test of FindInvertedComponents)
    /// </summary>
    public class TetCavityInputOptionTests
    {
        [Fact]
        public void Error_NamesTheCavityAndItsEncloser()
        {
            var tm = new MeshTetrahedralization(TetCavityInputTests.Input("hollow cube")) { RelativeAlpha = TetCavityInputTests.Alpha };
            Assert.False(tm.Compute());
            Assert.Equal(MeshTetrahedralization.TetStatus.CavityInput, tm.Status);
            Assert.Equal(1, tm.Counts["enclosed_cavities"]);
            Assert.Null(tm.Wrap);
            Assert.Contains("1 enclosed cavity", tm.Error);
            Assert.Contains("box [0.5, 0.5, 0.5] to [1.5, 1.5, 1.5]) is a cavity of the one of 12 triangles", tm.Error);
            Assert.Contains("box [0, 0, 0] to [2, 2, 2]", tm.Error);
            Assert.Contains("FillEnclosedCavities", tm.Error);
        }

        // FillEnclosedCavities: the run as before, the cavity filled (the solid of the outer shell: 8 and the offset, where the hollow solid is 7)
        [Fact]
        public void FillEnclosedCavities_MeshesTheOuterSolid_AsBefore()
        {
            var tm = new MeshTetrahedralization(TetCavityInputTests.Input("hollow cube")) { RelativeAlpha = TetCavityInputTests.Alpha, FillEnclosedCavities = true };
            Assert.True(tm.Compute());
            TetCavityInputTests.AssertResult(tm, 1, 8.0, 8.2, "filled");
            Assert.Null(tm.Error);
            Assert.False(tm.Counts.ContainsKey("enclosed_cavities"));
            // and Error does not stay from a refusal
            tm.FillEnclosedCavities = false;
            Assert.False(tm.Compute());
            Assert.NotNull(tm.Error);
            tm.FillEnclosedCavities = true;
            Assert.True(tm.Compute());
            Assert.Null(tm.Error);
        }

        [Theory]
        [InlineData("hollow cube", 1)]
        [InlineData("hollow sphere", 1)]
        [InlineData("hollow cube inside out", 1)]
        [InlineData("two boxes", 0)]
        [InlineData("box in box", 0)]
        public void FindEnclosedCavities_CountsTheCavities(string name, int count)
        {
            Assert.Equal(count, MeshPostRepairCleanup.FindEnclosedCavities(TetCavityInputTests.Input(name)).Count);
        }

        // nesting by parity: a solid island inside the cavity (inside two shells) is not a cavity, the cavity around it is; crossing boxes of
        // opposite orientation have no nesting (the inner one mostly inside the outer, so its samples vote nested and the surfaces decide)
        [Fact]
        public void FindEnclosedCavities_IslandInACavity_AndCrossingShells()
        {
            DMesh3 island = TetCavityInputTests.With(TetCavityInputTests.Input("hollow cube"),
                ScenarioParts.Box(new Vector3d(0.8, 0.8, 0.8), new Vector3d(1.2, 1.2, 1.2)));
            var found = MeshPostRepairCleanup.FindEnclosedCavities(island);
            Assert.Single(found);
            Assert.Equal(12, found[0].Cavity.Length);
            Assert.Contains(12, found[0].Cavity);       // (the inner box's triangles are 12 to 23)
            DMesh3 crossing = TetCavityInputTests.With(ScenarioParts.Box(Vector3d.Zero, new Vector3d(2, 2, 2)),
                TetCavityInputTests.Reversed(ScenarioParts.Box(new Vector3d(0.3, 0.5, 0.5), new Vector3d(2.2, 1.5, 1.5))));
            Assert.Empty(MeshPostRepairCleanup.FindEnclosedCavities(crossing));
            // (a box whose corners poke out of a sphere, inside the sphere's box: its samples lie inside, the surfaces cross)
            DMesh3 poking = TetCavityInputTests.With(ScenarioParts.Sphere(Vector3d.Zero, 1, 12),
                TetCavityInputTests.Reversed(ScenarioParts.Box(new Vector3d(-0.75, -0.75, -0.75), new Vector3d(0.75, 0.75, 0.75))));
            Assert.Empty(MeshPostRepairCleanup.FindEnclosedCavities(poking));
            // and the same box inside: a cavity
            DMesh3 inside = TetCavityInputTests.With(ScenarioParts.Sphere(Vector3d.Zero, 1, 12),
                TetCavityInputTests.Reversed(ScenarioParts.Box(new Vector3d(-0.5, -0.5, -0.5), new Vector3d(0.5, 0.5, 0.5))));
            Assert.Single(MeshPostRepairCleanup.FindEnclosedCavities(inside));
            // an open component is not a shell: the hollow cube with a face of the inner box removed is not refused for it
            DMesh3 open = TetCavityInputTests.Input("hollow cube");
            open.RemoveTriangle(12); open.RemoveTriangle(13);
            Assert.Empty(MeshPostRepairCleanup.FindEnclosedCavities(open));
        }
    }
}
