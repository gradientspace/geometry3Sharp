using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1802: MeshOffset computed in the input's absolute coordinates (scaled, not translated), so far from the origin the grid,
    /// the Hermite points and the dual contouring vertices carried the rounding of the position: three crease vertices that are
    /// collinear at the origin were not, and DualContouring kept a needle triangle (NotCleanReason "degenerate triangles" from
    /// about 1e3 part sizes on; TpmsLattice then refused the inset as its domain, scenario S1 of #1786 at UTM). Now a part
    /// whose box centre is beyond 16 extents from the origin is offset on a recentred copy and translated back.
    /// </summary>
    public class MeshOffsetRecentreTests
    {
        // the closed cylinder of the #1802 repro: r 6, z in [0, 17], 24 slices, built in doubles
        static DMesh3 Cylinder()
        {
            const int slices = 24;
            const double r = 6, z1 = 17;
            var m = new DMesh3();
            int bc = m.AppendVertex(Vector3d.Zero), tc = m.AppendVertex(new Vector3d(0, 0, z1));
            var lo = new int[slices];
            var hi = new int[slices];
            for (int i = 0; i < slices; ++i) {
                double a = 2 * Math.PI * i / slices;
                lo[i] = m.AppendVertex(new Vector3d(r * Math.Cos(a), r * Math.Sin(a), 0));
                hi[i] = m.AppendVertex(new Vector3d(r * Math.Cos(a), r * Math.Sin(a), z1));
            }
            for (int i = 0; i < slices; ++i) {
                int j = (i + 1) % slices;
                m.AppendTriangle(bc, lo[j], lo[i]);
                m.AppendTriangle(tc, hi[i], hi[j]);
                m.AppendTriangle(lo[i], lo[j], hi[j]);
                m.AppendTriangle(lo[i], hi[j], hi[i]);
            }
            return m;
        }

        static DMesh3 Translated(DMesh3 m, Vector3d t)
        {
            var o = new DMesh3(m);
            MeshTransforms.Translate(o, t);
            return o;
        }

        static void AssertSolid(string label, DMesh3 m)
        {
            Assert.True(m != null && m.TriangleCount > 0, label + ": empty");
            Assert.True(Invariance.AllFinite(m), label + ": not finite");
            Assert.True(MeshRobustRepair.NotCleanReason(m) == "", label + ": " + MeshRobustRepair.NotCleanReason(m));
        }

        static MeshOffset Offset(DMesh3 m, double d, bool parallel = true)
        {
            var o = new MeshOffset(m, d) { UseParallel = parallel };
            Assert.True(o.Compute(), o.ResultStatus.ToString());
            return o;
        }

        static void AssertClean(string label, MeshOffset o)
        {
            Assert.Equal(MeshOffset.Status.Success, o.ResultStatus);
            Assert.True(o.SelfIntersectionFree, label + ": self-intersections");
            Assert.True(o.BandCertified, label + ": band " + o.BandDeviation);
            AssertSolid(label, o.Result);
        }

        // every vertex of a is a vertex of b within tol, and the counts agree
        static void AssertSameUpTo(string label, DMesh3 a, DMesh3 b, double tol)
        {
            Assert.Equal(b.TriangleCount, a.TriangleCount);
            Assert.Equal(b.VertexCount, a.VertexCount);
            var grid = new PointHashGrid3d<int>(Math.Max(16 * tol, b.CachedBounds.MaxDim / 64), -1);
            foreach (int v in b.VertexIndices())
                grid.InsertPoint(v, b.GetVertex(v));
            foreach (Vector3d p in a.Vertices()) {
                var hit = grid.FindNearestInRadius(p, tol, (v) => p.Distance(b.GetVertex(v)));
                Assert.True(hit.Key >= 0, $"{label}: {p} has no vertex within {tol}");
            }
        }

        static double Ulp(double x) => Math.Abs(x) * 2.3e-16 + double.Epsilon;

        public static IEnumerable<object[]> Shifts() => new[] { 0, 1e2, 1e3, 1e4, 3e4, 1e5, 3e5, 1e6, 5.7e6 }.Select(t => new object[] { t });

        // the inset and the offset of the cylinder translated by (t, 9.03 t, 0): clean at every t (before: degenerate triangles at
        // t = 1e3, 1e4, 3e4, 3e5, 1e6, 5.7e6). Where every shifted coordinate is beyond the limit (16 extents, 272: t >= 1e3) the
        // result is the one at the origin translated, up to the roundings of the input translation, the recentring's way back and
        // the result's translation in this test. At t = 100 the x of 100 is below the limit and stays as it is (as before #1802):
        // its rounding moves crease vertices of the dual contouring by more than that, so only clean is checked there
        [Theory]
        [MemberData(nameof(Shifts))]
        public void TranslationSweep_CleanAndTheOriginResultTranslated(double t)
        {
            var shift = new Vector3d(t, 9.03 * t, 0);
            foreach (double d in new[] { -1.5, 1.5 }) {
                MeshOffset origin = Offset(Cylinder(), d), moved = Offset(Translated(Cylinder(), shift), d);
                AssertClean($"t={t} d={d}", moved);
                double tol = 1e-12 * 30 + 64 * Ulp(shift.MaxAbs + 30);
                if (t >= 1e3)
                    AssertSameUpTo($"t={t} d={d}", moved.Result, Translated(origin.Result, shift), tol);
            }
        }

        // the S1 inset of #1786 in the frame rotated, scale 1e-3, utm (failed before: degenerate triangles) and in every other
        // frame; 2^k bit for bit
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Inset_UnderSimilarity_CleanAndPow2BitForBit(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 input = Cylinder();
            MeshOffset id = Offset(input, -1.5), o = Offset(Invariance.Transformed(input, s), s.ApplyLength(-1.5));
            AssertClean(s.Name, o);
            o = new MeshOffset(Invariance.Transformed(input, s), s.ApplyLength(-1.2)) { RelativeCellSize = 0.5 };
            Assert.True(o.Compute());
            AssertClean(s.Name + " (S1 cell)", o);
            o = Offset(Invariance.Transformed(input, s), s.ApplyLength(-1.5));
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(id.Result, Invariance.MappedBack(o.Result, s)));
            else     // the grid is aligned with the frame's axes: another contour of the same offset, the volume within the band
                Assert.True(Math.Abs(Invariance.Volume(id.Result) - Invariance.Volume(Invariance.MappedBack(o.Result, s))) <= 2e-3 * Invariance.Volume(id.Result), s.Name);
        }

        [Fact]
        public void Recentred_SerialEqualsParallel_RepeatedRun_AndReuse()
        {
            DMesh3 far = Translated(Cylinder(), new Vector3d(632117.25, 5712043.5, 113.75));
            MeshOffset parallel = Offset(far, -1.5), serial = Offset(far, -1.5, parallel: false), again = Offset(far, -1.5);
            Assert.Equal("", Invariance.Difference(parallel.Result, serial.Result));
            Assert.Equal("", Invariance.Difference(parallel.Result, again.Result));
            // one instance, computed twice, then on a mesh near the origin: each time the result of a fresh instance
            var o = new MeshOffset(far, -1.5);
            Assert.True(o.Compute());
            Assert.True(o.Compute());
            Assert.Equal("", Invariance.Difference(parallel.Result, o.Result));
            Assert.Equal(parallel.BandDeviation, o.BandDeviation);
            o.Mesh = Cylinder();
            Assert.True(o.Compute());
            Assert.Equal("", Invariance.Difference(Offset(Cylinder(), -1.5).Result, o.Result));
        }

        // inputs within 16 extents of the origin are not recentred: the result is the one of the path before #1802, bit for bit.
        // Compared in this process with that path forced (RecentreExtentsForTests = +infinity), not with recorded hashes: the
        // input's coordinates (cos, sin) and so the result's bits are not the same on every platform (Windows differed). "edge" is
        // just inside the limit (centre 270 against 16 x 17 = 272); beyond it (274) the two paths differ, which shows that the
        // comparison sees the recentring
        static MeshOffset OffsetWithoutRecentring(DMesh3 m, double d)
        {
            try {
                MeshOffset.RecentreExtentsForTests = double.PositiveInfinity;
                return Offset(m, d);
            } finally {
                MeshOffset.RecentreExtentsForTests = 0;
            }
        }

        [Theory]
        [InlineData(0, 0, 0, -1.5)]
        [InlineData(0, 0, 0, 1.5)]
        [InlineData(150, -200, 100, -1.5)]
        [InlineData(150, -200, 100, 1.5)]
        [InlineData(270, 270, -270, -1.5)]
        [InlineData(270, 270, -270, 1.5)]
        public void NearTheOrigin_BitIdenticalToThePathBefore(double x, double y, double z, double d)
        {
            DMesh3 m = Translated(Cylinder(), new Vector3d(x, y, z));
            Assert.Equal("", Invariance.Difference(OffsetWithoutRecentring(m, d).Result, Offset(m, d).Result));
        }

        [Fact]
        public void BeyondTheLimit_ThePathsDiffer()
        {
            DMesh3 m = Translated(Cylinder(), new Vector3d(1000, 9030, 0));
            Assert.NotEqual("", Invariance.Difference(OffsetWithoutRecentring(m, -1.5).Result, Offset(m, -1.5).Result));
        }

        // the inset of #1802 as the domain of TpmsLattice at UTM, the S1 step that failed (InvalidDomain)
        [Fact]
        public void UtmInset_IsAValidLatticeDomain()
        {
            DMesh3 far = Translated(Cylinder(), new Vector3d(632117.25, 5712043.5, 113.75));
            MeshOffset inset = Offset(far, -1.5);
            AssertClean("utm inset", inset);
            var t = new TpmsLattice() { CellSize = 4, Divisions = 8, DomainMesh = inset.Result };
            t.Compute();
            Assert.True(t.Status == TpmsStatus.Ok, t.Status + ": " + t.Message);
            AssertSolid("lattice", t.Mesh);
        }
    
        // the cylinder with coordinates on a grid of 2^-20, so that the shift by (2^22, 2^25, 0) is exact: the recentred copy is
        // then the near-origin copy bit for bit, so the far band bound is the near one plus the rounding of the way back (the
        // term exists: without it the two would be equal) and the result is the near one translated within that rounding
        [Fact]
        public void ExactShift_BandBoundHasTheWayBackTerm_ResultIsTheOriginTranslated()
        {
            DMesh3 grid = Cylinder();
            foreach (int v in grid.VertexIndices().ToList()) {
                Vector3d p = grid.GetVertex(v);
                grid.SetVertex(v, new Vector3d(Math.Round(p.x * 1048576) / 1048576, Math.Round(p.y * 1048576) / 1048576, Math.Round(p.z * 1048576) / 1048576));
            }
            var shift = new Vector3d(1 << 22, 1 << 25, 0);
            DMesh3 far = Translated(grid, shift);
            foreach (int v in grid.VertexIndices())
                Assert.Equal(grid.GetVertex(v) + shift, far.GetVertex(v));     // the shift is exact
            foreach (double d in new[] { -1.5, 1.5 }) {
                MeshOffset near = Offset(grid, d), o = Offset(far, d);
                AssertClean("exact shift " + d, o);
                Assert.True(o.BandDeviation > near.BandDeviation, $"{o.BandDeviation:R} vs {near.BandDeviation:R}");
                double term = o.BandDeviation - near.BandDeviation;
                Assert.True(term <= 8 * Ulp(shift.MaxAbs), $"way back term {term:R}");
                AssertSameUpTo("exact shift " + d, o.Result, Translated(near.Result, shift), 2 * Ulp(shift.MaxAbs));
            }
        }

        // where the recentring starts: x just beyond 16 x 17 = 272 (the other axes 0), and negative far coordinates
        [Theory]
        [InlineData(274, 0, 0)]
        [InlineData(-274, 0, 0)]
        [InlineData(-632117.25, -5712043.5, -113.75)]
        [InlineData(5712043.5, -632117.25, 4000)]
        public void BeyondTheLimit_AndNegative_Clean(double x, double y, double z)
        {
            DMesh3 m = Translated(Cylinder(), new Vector3d(x, y, z));
            foreach (double d in new[] { -1.5, 1.5 })
                AssertClean($"({x}, {y}, {z}) d={d}", Offset(m, d));
        }

        // a part smaller than the offset (the extent is |Distance|), an explicit CellSize, and an inset deeper than the part
        // (Empty), all far from the origin
        [Fact]
        public void FarAway_SmallPart_ExplicitCell_AndEmpty()
        {
            var utm = new Vector3d(632117.25, 5712043.5, 113.75);
            DMesh3 small = Translated(new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.5, 0.5)) }.Generate().MakeDMesh(), utm);   // the unit cube (half extents 0.5)
            MeshOffset big = Offset(small, 3);
            AssertClean("small part, offset 3", big);
            // the cube grown by 3: a^3 + 6 a^2 r + 3 pi a r^2 + 4/3 pi r^3 (Minkowski sum with the ball), within the contouring
            double a = 1, r = 3, expected = a * a * a + 6 * a * a * r + 3 * Math.PI * a * r * r + 4.0 / 3 * Math.PI * r * r * r;
            Assert.True(Math.Abs(Invariance.Volume(big.Result) - expected) < 0.02 * expected, $"{Invariance.Volume(big.Result)} vs {expected}");
            var cell = new MeshOffset(Translated(Cylinder(), utm), -1.5) { CellSize = 0.5 };
            Assert.True(cell.Compute());
            AssertClean("explicit cell", cell);
            Assert.Equal(0.5, cell.UsedCellSize);
            var empty = new MeshOffset(Translated(Cylinder(), utm), -7);
            Assert.False(empty.Compute());
            Assert.Equal(MeshOffset.Status.Empty, empty.ResultStatus);
        }
    }
}
