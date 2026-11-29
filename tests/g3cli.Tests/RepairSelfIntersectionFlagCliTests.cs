using System.IO;
using System.Linq;
using Xunit;
using g3;
using static g3cli.Tests.TestMeshes;

namespace g3cli.Tests
{
    /// <summary> repair --self-intersections=false only skips the metrics count, not the repair's own handling (#1834). </summary>
    public class RepairSelfIntersectionFlagCliTests : IClassFixture<TestMeshes>
    {
        readonly TestMeshes m;
        public RepairSelfIntersectionFlagCliTests(TestMeshes meshes) { m = meshes; }

        [Fact]
        public void Repair_WithoutTheMetricsCount_StillResolvesTheOverlap()
        {
            // two overlapping closed cubes (edge 2): the union has volume 13.45 and no self-intersection, the input counts the overlap twice (16)
            var (e1, r1) = Run("repair", m.Overlapping, m.Path_("rep_default.obj"), "--compact");
            var (e2, r2) = Run("repair", m.Overlapping, m.Path_("rep_nocount.obj"), "--self-intersections=false", "--compact");
            Assert.Equal(0, e1);
            Assert.Equal(0, e2);
            Assert.NotEqual("PassThrough", S(r2["result_path"]));
            Assert.True(B(r2["used_exact_resolve"]));
            Assert.Equal(D(r1["mesh"]["volume"]), D(r2["mesh"]["volume"]), 9);
            Assert.True(D(r2["mesh"]["volume"]) < 15);
            // the written file really is clean
            var (e3, back) = Run("measure", m.Path_("rep_nocount.obj"), "--compact");
            Assert.Equal(0, e3);
            Assert.Equal(0, I(back["mesh"]["self_intersections"]));
            Assert.True(B(back["mesh"]["clean"]));
            Assert.Empty(r2["warnings"].AsArray());
        }

        [Theory]
        [InlineData("--self-intersections=true")]
        [InlineData("--self-intersections=false")]
        public void Repair_ResultThatIsNotClean_IsWarnedAbout(string flag)
        {
            var (exit, r) = Run("repair", m.Overlapping, m.Path_("rep_nr.obj"), "--method", "auto", flag, "--compact");
            Assert.Equal(0, exit);
            Assert.False(B(r["mesh"]["clean"]));
            Assert.Contains(r["warnings"].AsArray(), w => S(w).StartsWith("the repair result is not clean"));
        }
    }
}
