using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using g3;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1805, the part of RoundingNotCleanMessageTests that needs members that master does not have (RemainingDefectLocated,
    /// DescribeBlocker) or the internal SafeRoundingBoundTests.UtmCases: where a location is known, where none is, and the text
    /// of a defect that remains (unchanged by the head)
    /// </summary>
    public class RoundingNotCleanMessageInternalTests
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static DMesh3 Box(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            var m = new DMesh3();
            var x = new[] { x0, x1 }; var y = new[] { y0, y1 }; var z = new[] { z0, z1 };
            for (int i = 0; i < 8; i++) m.AppendVertex(new Vector3d(x[i & 1], y[(i >> 1) & 1], z[(i >> 2) & 1]));
            int[] f = { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 };
            for (int i = 0; i < f.Length; i += 3) m.AppendTriangle(f[i], f[i + 1], f[i + 2]);
            return m;
        }

        // the text that master printed for a defect left: the counts, the place, the rest
        static string OldText(MeshRoundingRepair r)
        {
            return string.Format(Inv,
                "rounding not clean within the bound {0:G3}: {1} intersecting pairs, {2} degenerate triangles, {7} contacts made by the rounding left, eg at {3:R} {4:R} {5:R}; the smallest edit rejected by the bound needed {6:G3}; {8} components kept that the bound took as thin (scale disparity); {10} components removed that their coordinates resolve (still defective, or changed by the repair){9}",
                new object[] { r.MaxLength, r.RemainingIntersections, r.RemainingDegenerate, r.RemainingDefectAt.x, r.RemainingDefectAt.y, r.RemainingDefectAt.z, r.SmallestRejectedDrift, r.RemainingFalseContacts, r.ScaleDisparity,
                    (r.ScaleNotFinite ? "; the scale is not finite (a diagonal overflows), every edit rejected" : "") + (r.OutsideRange ? "; the coordinates are outside the supported range (2^-200 .. 2^200), the rounding did not run" : "") + (r.EvaluationLimitReached ? "; the repair stopped at its effort limit: the smallest rejected edit is the smallest of those proposed before it" : ""), r.RemovedResolvable });
        }

        /// <summary>
        /// a defect that remains (a UTM case that the bound cannot repair, SafeRoundingBoundTests): the text is the one of before, with
        /// the same place, and no head
        /// </summary>
        [Fact]
        public void RemainingDefect_TextIsAsBefore()
        {
            var (name, mesh) = SafeRoundingBoundTests.UtmCases().First(c => c.name == "Cluster k30 count 4 seed 0");
            var op = new ExactMeshBoolean(new DMesh3(mesh), new DMesh3(), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute(), name);
            MeshRoundingRepair r = op.Rounding;
            Assert.True(r.RemainingIntersections + r.RemainingDegenerate > 0, op.Error);
            Assert.Equal(0, r.RemovedResolvable);
            Assert.Equal(OldText(r), op.Error);
            Assert.DoesNotContain("resolvable component", op.Error);
            Assert.True(r.RemainingDefectLocated);
            Assert.NotEqual(Vector3d.Zero, r.RemainingDefectAt);
        }

        /// <summary> a removed component is a located defect: the flag, and the two parts of the text from DescribeBlocker </summary>
        [Fact]
        public void RemovedResolvable_IsLocated_AndDescribed()
        {
            double e = Math.Pow(2, -10);
            var op = new ExactMeshBoolean(Box(0, 0, 0, 1024, 1024, 1024), Box(1100, 0, 0, 1100 + e, e, e), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute());
            MeshRoundingRepair r = op.Rounding;
            Assert.True(r.RemainingDefectLocated);
            r.DescribeBlocker(out string head, out string at);
            Vector3d c = r.RemainingDefectAt;
            Assert.StartsWith("1 resolvable component removed (VolumeChanged, ", head);
            Assert.Equal(string.Format(Inv, ", eg at {0:R} {1:R} {2:R}", c.x, c.y, c.z), at);
            // (a defect of triangles hides the head: the removed component is only counted)
        }

        /// <summary>
        /// where nothing is located (coordinates outside the supported range: the rounding did not run), the text claims no place
        /// (before: "eg at 0 0 0")
        /// </summary>
        [Fact]
        public void NoLocation_ClaimsNone()
        {
            var op = new ExactMeshBoolean(Box(0, 0, 0, 1e80, 1e80, 1e80), Box(5e79, 5e79, 5e79, 2e80, 2e80, 2e80), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.RoundingNotClean, op.Status);
            Assert.True(op.Rounding.OutsideRange);
            Assert.False(op.Rounding.RemainingDefectLocated);
            Assert.Equal(Vector3d.Zero, op.Rounding.RemainingDefectAt);
            Assert.DoesNotContain("eg at", op.Error);
            Assert.Contains("0 contacts made by the rounding left; the smallest edit", op.Error);
            Assert.DoesNotContain("resolvable component", op.Error);
        }
    }
}
