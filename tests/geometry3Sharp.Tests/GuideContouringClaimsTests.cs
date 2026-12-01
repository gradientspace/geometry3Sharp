using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Claims of docs/guides/contouring-and-offsets.md that no test pinned (the contract audit of #1786, docs/qa/guide-claims.md):
    /// defaults, thresholds at their edges and the constants the guide names. Each test fails for the mutation named in its comment.
    /// </summary>
    public class GuideContouringClaimsTests
    {
        // ---- MarchingCubes: a crossing within 1e-5 of the field change of a grid corner is pulled 1e-6 of the cell off the corner

        // a sphere of radius 1 on a grid of 0.25 from -1.5: the node (1, 0, 0) is on the sphere. The vertices next to it are 1e-6 of a
        // cell away along the grid edges, not on the node (tolerance 0) nor 1e-5 off (dt 0.99999)
        // Guide claim: contouring-and-offsets#marching-cubes
        [Fact]
        public void MarchingCubes_ACornerOnTheLevel_IsPulledAMillionthOfACellOff()
        {
            var mc = new MarchingCubes {
                Implicit = new ImplicitSphere3d { Origin = Vector3d.Zero, Radius = 1 }, Bounds = new AxisAlignedBox3d(Vector3d.Zero, 1.5),
                CubeSize = 0.25, ParallelCompute = false
            };
            mc.Generate();
            ResultChecks.AssertClosed(mc.Mesh);
            var node = new Vector3d(1, 0, 0);
            double nearest = mc.Mesh.Vertices().Min(v => v.Distance(node));
            Assert.InRange(nearest, 0.5e-6 * 0.25, 2e-6 * 0.25);
        }

        // the threshold of the pull, 1e-5 of the field change along the edge: a sphere of radius 1 - delta, so the node (1, 0, 0) has the value
        // delta and the edge to (0.75, 0, 0) a change of 0.25 (threshold 2.5e-6). delta = 1.25e-6 (half the threshold) is pulled to 1e-6 of the
        // cell from the node (2.5e-7); delta = 5e-6 (twice it) is interpolated, the vertex delta from the node (kills a threshold of 1e-7 or 1e-4)
        [Theory]
        [InlineData(1.25e-6, true)]
        [InlineData(5e-6, false)]
        public void MarchingCubes_PullThreshold_IsAMillionthOfTheFieldChange(double delta, bool pulled)
        {
            var mc = new MarchingCubes {
                Implicit = new ImplicitSphere3d { Origin = Vector3d.Zero, Radius = 1 - delta }, Bounds = new AxisAlignedBox3d(Vector3d.Zero, 1.5),
                CubeSize = 0.25, ParallelCompute = false
            };
            mc.Generate();
            ResultChecks.AssertClosed(mc.Mesh);
            double nearest = mc.Mesh.Vertices().Min(v => v.Distance(new Vector3d(1, 0, 0)));
            if (pulled) Assert.InRange(nearest, 0.9 * 2.5e-7, 1.1 * 2.5e-7);
            else Assert.InRange(nearest, 0.9 * delta, 1.1 * delta);
        }

        // ---- DualContouring: ResolveSelfIntersections is on by default (SelfIntersectionFree is reported only when it is)

        // Guide claim: contouring-and-offsets#dual-contouring
        [Fact]
        public void DualContouring_ResolvesSelfIntersectionsByDefault()
        {
            var dc = new DualContouring {
                Implicit = new ImplicitSphere3d { Origin = Vector3d.Zero, Radius = 1 }, IsoValue = 0, InsideIsLess = true, CellSize = 0.2,
                Bounds = new AxisAlignedBox3d(Vector3d.Zero, 1.3)
            };
            Assert.True(dc.ResolveSelfIntersections);
            dc.Generate();
            Assert.True(dc.SelfIntersectionFree);
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(dc.Mesh));
        }

        // ---- MeshOffset: the refinement budget, MaxCellRefinements, the recentring limit and the attempts

        static DMesh3 Box() => new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.35, 0.25)) }.Generate().MakeDMesh();

        // the defaults the guide names; a refinement runs when 8 times the nodes of the grid before it fit MaxRefinementNodes: at -0.24 the
        // first grid has 5236 nodes (cell 0.06), so a budget of 41888 = 8 x 5236 allows a halving and 41887 does not (kills < for <=, 7 for 8)
        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void MeshOffset_RefinementBudget_IsEightTimesTheNodes_AtItsEdge()
        {
            var defaults = new MeshOffset(Box(), -0.24);
            Assert.Equal(2, defaults.MaxCellRefinements);
            Assert.Equal(4000000L, defaults.MaxRefinementNodes);
            Assert.Equal(0.25, defaults.RelativeCellSize);
            var fits = new MeshOffset(Box(), -0.24) { MaxRefinementNodes = 41888 };
            Assert.True(fits.Compute(), fits.ResultStatus.ToString());      // (the part, 0.02 thick, is found at the halved cell)
            Assert.Equal(0.03, fits.UsedCellSize, 12);
            Assert.True(fits.Result.IsClosed());
            var over = new MeshOffset(Box(), -0.24) { MaxRefinementNodes = 41887 };
            Assert.False(over.Compute());
            Assert.Equal(MeshOffset.Status.NotResolved, over.ResultStatus);
            Assert.Equal(0.06, over.UsedCellSize, 12);
            Assert.True(over.RefinementLimited);
        }

        // "a negative value acts as 0": the first grid only, NotResolved with the suggestion of the run with 0, not a limit
        // (kills a negative count read as unlimited)
        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void MeshOffset_NegativeMaxCellRefinements_ActsAsZero()
        {
            double d = -0.245;
            var zero = new MeshOffset(Box(), d) { MaxCellRefinements = 0 };
            Assert.False(zero.Compute());
            var negative = new MeshOffset(Box(), d) { MaxCellRefinements = -1 };
            Assert.False(negative.Compute());
            Assert.Equal(MeshOffset.Status.NotResolved, negative.ResultStatus);
            Assert.Equal(0.25 * Math.Abs(d), negative.UsedCellSize, 12);
            Assert.False(negative.RefinementLimited);
            Assert.Equal(zero.SuggestedCellSize, negative.SuggestedCellSize);
        }

        // the recentring limit at its edge: the cylinder's extent is 17, so 16 extents are 272. A centre at 270 keeps the path before #1802
        // (MeshOffsetRecentrePathTests); with x and y at 274 the part is recentred and the result differs from that path (kills a limit of 20)
        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void MeshOffset_Recentring_StartsAtSixteenExtents()
        {
            DMesh3 m = MeshOffsetRecentreTests.Translated(MeshOffsetRecentreTests.Cylinder(), new Vector3d(274, 274, -274));
            MeshOffset before;
            try {
                MeshOffset.RecentreExtentsForTests = double.PositiveInfinity;
                before = MeshOffsetRecentreTests.Offset(m, -1.5);
            } finally {
                MeshOffset.RecentreExtentsForTests = 0;
            }
            MeshOffset recentred = MeshOffsetRecentreTests.Offset(m, -1.5);
            Assert.NotEqual("", Invariance.Difference(before.Result, recentred.Result));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(recentred.Result));
        }

        // the extent of the recentring is the larger of the box's side and |Distance|: a cube of side 1 offset by 4 with its centre at 40 in every
        // coordinate (16 sides = 16 < 40 < 64 = 16 |Distance|) is not recentred: the bits of the path without recentring (kills an extent of the
        // box alone)
        [Fact]
        public void MeshOffset_RecentringExtent_IncludesTheDistance()
        {
            DMesh3 cube = new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.5, 0.5)) }.Generate().MakeDMesh();
            DMesh3 m = MeshOffsetRecentreTests.Translated(cube, new Vector3d(40, 40, 40));
            MeshOffset before;
            try {
                MeshOffset.RecentreExtentsForTests = double.PositiveInfinity;
                before = MeshOffsetRecentreTests.Offset(m, 4);
            } finally {
                MeshOffset.RecentreExtentsForTests = 0;
            }
            MeshOffset now = MeshOffsetRecentreTests.Offset(m, 4);
            Assert.True(now.Result != null && now.Result.TriangleCount > 0, now.ResultStatus.ToString());
            Assert.Equal("", Invariance.Difference(before.Result, now.Result));
        }

        // "up to four attempts in all" (the default; kills 3), "the first free result is returned": the far-frame seed needs exactly three (kills a run
        // that does not stop at the first free result; no known input needs the fourth attempt, so a loop bound of one less is not caught here)
        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void MeshOffset_AttemptsAreAtMostFour()
        {
            DMesh3 input = MeshOffsetFrameVerdictTests.FuzzerInput(300245, out double d);
            var o = new MeshOffset(Invariance.Transformed(input, Similarity.Utm), d) { RelativeCellSize = 0.5, UseParallel = false };
            Assert.Equal(4, o.MaxAttempts);
            o.Compute();
            Assert.Equal(3, o.Attempts);
            Assert.True(o.SelfIntersectionFree);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(o.Result));
        }

        // ---- ContourLoft: MaxCells 2^22, the range of the caps

        static List<Vector3d> Regular(int n, double r, double z)
        {
            var c = new List<Vector3d>();
            for (int i = 0; i < n; ++i) {
                double a = 2 * Math.PI * i / n;
                c.Add(new Vector3d(r * Math.Cos(a), r * Math.Sin(a), z));
            }
            return c;
        }

        // the default MaxCells is 2^22: 2049 x 2048 vertices is over it and refused before any work (kills 2^23)
        // Guide claim: contouring-and-offsets#loft
        [Fact]
        public void ContourLoft_DefaultMaxCells_IsTwoToThe22()
        {
            int calls = 0;
            var loft = new ContourLoft { IsAdmissible = t => { calls++; return true; } };
            Assert.Equal(1L << 22, loft.MaxCells);
            var r = loft.Compute(Regular(2049, 1, 0), Regular(2048, 1, 1));
            Assert.Equal(ContourLoftStatus.TooLarge, r.Status);
            Assert.Equal(0, calls);
        }

        // caps: coordinates of 2^236 (about 1e71, above QualityMesh2's 1e70) give CapFailed, the band alone is fine at that scale; a solid
        // 1e6 times taller than wide fails the degenerate-triangle threshold of its caps: CapFailed, not a silent result
        // Guide claim: contouring-and-offsets#loft
        [Fact]
        public void ContourLoft_Caps_OutOfRange_AreCapFailed()
        {
            double s = Math.Pow(2, 236);
            List<Vector3d> P = Regular(6, s, 0), Q = Regular(6, s, s);
            Assert.Equal(ContourLoftStatus.Success, new ContourLoft().Compute(P, Q).Status);
            var capped = new ContourLoft { Caps = true }.Compute(P, Q);
            Assert.Equal(ContourLoftStatus.CapFailed, capped.Status);
            Assert.Null(capped.Mesh);
            Assert.Equal(ContourLoftStatus.Success, new ContourLoft { Caps = true }.Compute(Regular(6, 1, 0), Regular(6, 1, 1)).Status);
            var tall = new ContourLoft { Caps = true }.Compute(Regular(6, 1, 0), Regular(6, 1, 1e6));
            Assert.Equal(ContourLoftStatus.CapFailed, tall.Status);
        }

        // ---- TpmsLattice: the constants of the refusals and the estimate, the node-value cache, the 64-division estimate

        // Guide claim: contouring-and-offsets#tpms
        [Fact]
        public void Tpms_RefusalConstants_AreTheGuidesValues()
        {
            Assert.Equal(0.5, TpmsLattice.SheetRefusalRatio);
            Assert.Equal(0.99, TpmsLattice.EnclosureRefusalFraction);
            Assert.Equal(0.9, TpmsLattice.EnclosureEstimateTarget);
        }

        // "a Gyroid sheet of 30 % at 16 / 32 / 64 divisions fills 1.00 / 0.70 / 0.47" (the estimate, without contouring)
        // Guide claim: contouring-and-offsets#tpms
        [Fact]
        public void Tpms_EnclosureEstimate_OfTheGuidesGyroidSheet()
        {
            var t = new TpmsLattice {
                Type = TpmsType.Gyroid, Style = TpmsStyle.Sheet, CellSize = 1, Divisions = 16, VolumeFraction = 0.3,
                Box = new AxisAlignedBox3d(Vector3d.Zero, 1), Enclosure = true
            };
            Assert.Equal(1.00, t.EnclosureFractionEstimate(16), 2);
            Assert.Equal(0.70, t.EnclosureFractionEstimate(32), 2);
            Assert.Equal(0.49, t.EnclosureFractionEstimate(64), 2);       // (the guide said 0.47: 0.4906, and 0.4907 contoured)
            Assert.Equal(32, t.MinDivisionsForEnclosure());      // (the smallest power of two whose estimate is at most 0.9)
        }

        // a graded lattice keeps its node values up to 2^22 nodes; a larger grid evaluates every node directly, with the same bits. That path
        // runs here with the cache switched off (the test hook), on the graded case of TpmsAxisTableTests
        // Guide claim: contouring-and-offsets#tpms
        [Fact]
        public void Tpms_Graded_WithoutTheNodeValueCache_GivesTheSameBits()
        {
            Func<TpmsLattice> make = () => new TpmsLattice {
                Type = TpmsType.Gyroid, Style = TpmsStyle.Sheet, CellSize = 1, Divisions = 16, Box = new AxisAlignedBox3d(Vector3d.Zero, 1),
                Grade = TpmsLattice.LinearGrade(2, 0, 1, 2, 2, 2.0)
            };
            TpmsLattice cached = make();
            cached.Compute();
            Assert.Equal(TpmsStatus.Ok, cached.Status);
            TpmsLattice direct = make();
            TpmsLattice.DisableNodeValues = true;
            try { direct.Compute(); } finally { TpmsLattice.DisableNodeValues = false; }
            Assert.Equal(TpmsStatus.Ok, direct.Status);
            Assert.Equal("", Invariance.Difference(cached.Mesh, direct.Mesh));
        }

        // ---- TwoLevelMarchingTetrahedra: one evaluation of Field, HalfWidthF and Domain per grid node

        sealed class Counting : ImplicitFunction3d
        {
            internal readonly Func<Vector3d, double> F;
            internal int Calls;
            internal readonly HashSet<Vector3d> Points = new HashSet<Vector3d>();
            internal Counting(Func<Vector3d, double> f) { F = f; }
            public double Value(ref Vector3d p)
            {
                Interlocked.Increment(ref Calls);
                lock (Points) Points.Add(p);
                return F(p);
            }
        }

        // every call is at a new point (no node evaluated twice), serial and parallel, for each of the three functions (kills an evaluation per
        // tetrahedron or per cube)
        // Guide claim: contouring-and-offsets#two-level
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TwoLevel_EvaluatesEachFunctionOncePerNode(bool parallel)
        {
            var field = new Counting(p => p.Length - 1);
            var domain = new Counting(p => p.z - 0.5);
            var widths = new Counting(p => 0.05);
            var t = new TwoLevelMarchingTetrahedra {
                Field = field, Domain = domain, HalfWidthF = p => { var q = p; return widths.Value(ref q); },
                Bounds = new AxisAlignedBox3d(Vector3d.Zero, 1.3), CellSize = 0.1, ParallelCompute = parallel
            };
            t.Generate();
            Assert.True(t.Mesh.TriangleCount > 0);
            Vector3i cells = t.CellDimensions;
            int nodes = (cells.x + 1) * (cells.y + 1) * (cells.z + 1);
            foreach (Counting c in new[] { field, domain, widths }) {
                Assert.Equal(nodes, c.Calls);          // (one per grid node, none elsewhere)
                Assert.Equal(c.Points.Count, c.Calls);
            }
        }
    }
}
