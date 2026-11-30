using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786 (API pass): MeshTetrahedralization switched its work bound off for any MaxCircumradius that is not "&lt;= 0", so NaN and
    /// +infinity (no size bound for the refiner) let a non-terminating radius-edge bound run to MaxSteinerPoints; and a run whose wrap
    /// failed kept UsedAlpha / UsedOffset / UsedFloor of the run before. Uses only members that exist before the fix.
    /// </summary>
    public class TetWorkBoundWithoutSizeBoundTests
    {
        // radius-edge 1.0 does not terminate on the sphere (TET_MESHING.md 17.10): the work bound stops it (V + 2000 trials)
        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void NoSizeBound_KeepsTheWorkBound(double maxCircumradius)
        {
            MeshTetrahedralization tm = TetRefinementWorkBoundTests.Make("sphere", 12, 1.0);
            tm.MaxTrialInsertionsPerWrapVertex = 1; tm.MaxSteinerPoints = 6000;
            tm.MaxCircumradius = maxCircumradius;
            TetRefinementWorkBoundTests.Go(tm);
            Assert.Equal(MeshTetrahedralization.TetStatus.PointLimitReached, tm.Status);
            Assert.Equal(1, tm.Counts["work_limit_reached"]);
            Assert.True(tm.Counts["tet_splits"] < 6000, "tet_splits " + tm.Counts["tet_splits"]);
            // the same run as with the default (0 = no size bound)
            MeshTetrahedralization zero = TetRefinementWorkBoundTests.Make("sphere", 12, 1.0);
            zero.MaxTrialInsertionsPerWrapVertex = 1; zero.MaxSteinerPoints = 6000;
            TetRefinementWorkBoundTests.Go(zero);
            Assert.Equal(zero.Result.Vertices, tm.Result.Vertices);
            Assert.Equal(zero.Result.Tets, tm.Result.Tets);
        }

        [Fact]
        public void AFailedWrap_KeepsNoUsedValuesOfTheRunBefore()
        {
            MeshTetrahedralization tm = TetRefinementWorkBoundTests.Make("sphere", 6, 2);
            Assert.True(TetRefinementWorkBoundTests.Go(tm));
            Assert.True(tm.UsedAlpha > 0 && tm.UsedOffset > 0 && tm.UsedFloor > 0);
            tm.Mesh = new DMesh3();
            Assert.False(tm.Compute());
            Assert.Equal(MeshTetrahedralization.TetStatus.WrapFailed, tm.Status);
            Assert.Null(tm.Result);
            Assert.Equal(0, tm.UsedAlpha);
            Assert.Equal(0, tm.UsedOffset);
            Assert.Equal(0, tm.UsedFloor);
        }
    }
}
