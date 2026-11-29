// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using g3;
using Meshing2Acceptance;
using Xunit;

namespace geometry3Sharp.Tests
{
    public class QualityMesh2WedgeToleranceTests
    {
        static double MinAngleDegrees(ConstrainedMesh2 mesh)
        {
            double minSin2 = double.MaxValue;
            foreach (var tri in mesh.Triangles) {
                var a = mesh.Vertices[tri.a];
                var b = mesh.Vertices[tri.b];
                var c = mesh.Vertices[tri.c];
                double qx = b.x - a.x, qy = b.y - a.y, rx = c.x - a.x, ry = c.y - a.y;
                double area2 = qx * ry - qy * rx;
                double l0 = (rx - qx) * (rx - qx) + (ry - qy) * (ry - qy);
                double l1 = rx * rx + ry * ry;
                double l2 = qx * qx + qy * qy;
                double maxProd = Math.Max(l1 * l2, Math.Max(l0 * l2, l0 * l1));
                double s2 = maxProd > 0 ? (area2 * area2) / maxProd : 0;
                if (s2 < minSin2) minSin2 = s2;
            }
            return Math.Asin(Math.Sqrt(Math.Max(0.0, Math.Min(1.0, minSin2)))) * (180.0 / Math.PI);
        }

        static bool SameMesh(ConstrainedMesh2 a, ConstrainedMesh2 b)
        {
            if (a.Vertices.Count != b.Vertices.Count || a.Triangles.Count != b.Triangles.Count) return false;
            for (int i = 0; i < a.Vertices.Count; ++i)
                if (BitConverter.DoubleToInt64Bits(a.Vertices[i].x) != BitConverter.DoubleToInt64Bits(b.Vertices[i].x)
                    || BitConverter.DoubleToInt64Bits(a.Vertices[i].y) != BitConverter.DoubleToInt64Bits(b.Vertices[i].y))
                    return false;
            for (int i = 0; i < a.Triangles.Count; ++i)
                if (a.Triangles[i] != b.Triangles[i]) return false;
            return true;
        }

        static ConstrainedMesh2 AssertOracleClean(Mesh2Input benchInput, QualityMesh2 mesher, bool constrainedMode = false)
        {
            var g3Input = ConstrainedDelaunayMesh2Candidate.Convert(benchInput);
            var res = mesher.Compute(g3Input);
            Assert.True(res.Status == Triangulation2Status.Success, string.Join("; ", res.Diagnostics));
            Assert.NotNull(res.Mesh);

            var outObj = ConstrainedDelaunayMesh2Candidate.Output(res);
            outObj.BadTriangles = res.Mesh.BadTriangles.ToArray();
            outObj.SteinerLimitReached = res.Mesh.SteinerLimitReached;

            if (constrainedMode) {
                benchInput.Conforming = false;
                benchInput.ConstrainedQuality = true;
            }
            var report = Oracle.Check(benchInput, outObj, new OracleExpect { Milestone = Milestone.M3 });
            Assert.True(report.Ok, "Oracle violations:\n" + string.Join("\n", report.Violations.Select(v => v.ToString())));
            return res.Mesh;
        }

        [Fact]
        public void WedgeTolerance_InvalidArgumentsThrow()
        {
            var input = new ConstrainedMesh2Input {
                Points = new List<Vector2d> { new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 10), new Vector2d(0, 10) }
            };
            foreach (double bad in new[] { -0.01, double.NaN, double.PositiveInfinity, double.NegativeInfinity }) {
                Assert.Throws<ArgumentException>(() => new ConstrainedDelaunayMesh2 { WedgeTolerance = bad }.Compute(input));
                Assert.Throws<ArgumentException>(() => new QualityMesh2 { MinAngle = 25, WedgeTolerance = bad }.Compute(input));
            }
        }

        [Fact]
        public void F19_Case1_ThinWedge_CollapsedAndCornerPreserved_ZeroBadTrianglesAt30Deg()
        {
            // Spec F-19 case 1: border (0,0)-(20,0), wall (5,0)-(15, 0.025)-(15, 5), snap 0.01, wedge 0.03, min angle 30 deg
            foreach (bool conforming in new[] { false, true }) {
                var bench = new B()
                    .Rect(-1, -1, 21, 6)
                    .Seg(0, 0, 20, 0)
                    .Polyline(5, 0, 15, 0.025, 15, 5)
                    .Snap(0.01)
                    .Wedge(0.03)
                    .Min(30)
                    .Build();
                if (!conforming) bench.ConstrainedQuality = true;
                else bench.Conforming = true;

                var mesh = AssertOracleClean(bench, new QualityMesh2 {
                    MinAngle = 30, SnapTolerance = 0.01, WedgeTolerance = 0.03, Conforming = conforming
                }, constrainedMode: !conforming);

                Assert.Empty(mesh.BadTriangles);
                Assert.True(MinAngleDegrees(mesh) >= 30.0 - 1e-9,
                    "Expected no triangle below 30 deg (got " + MinAngleDegrees(mesh) + ", conforming=" + conforming + ")");

                // Vertex (15, 0.025) must still be present (snapped to pixel centre at y = 0.02 or 0.03, NOT merged onto y = 0)
                int cornerInputIdx = -1;
                for (int i = 0; i < bench.Count; ++i)
                    if (bench.X[i] == 15.0 && bench.Y[i] == 0.025) { cornerInputIdx = i; break; }
                Assert.True(cornerInputIdx >= 0);
                var cornerPt = mesh.Vertices[mesh.InputToVertex[cornerInputIdx]];
                Assert.True(Math.Abs(cornerPt.x - 15.0) <= 0.01 + 1e-12, "Corner x shifted: " + cornerPt.x);
                Assert.True(Math.Abs(cornerPt.y - 0.025) <= 0.01 + 1e-12 && cornerPt.y > 0.01,
                    "Expected corner vertex (15, 0.025) to remain present off y=0, got " + cornerPt);
            }
        }

        [Fact]
        public void F19_Case2_WiderOffset_005_NotMerged()
        {
            // Spec F-19 case 2: o = 0.05 > wedge tolerance 0.03 -> NOT merged (bit-identical to WedgeTolerance = 0)
            var input = ConstrainedDelaunayMesh2Candidate.Convert(
                new B().Rect(-1, -1, 21, 6).Seg(0, 0, 20, 0).Polyline(5, 0, 15, 0.05, 15, 5).Build());
            var withoutWedge = new ConstrainedDelaunayMesh2 { SnapTolerance = 0.01, WedgeTolerance = 0 }.Compute(input);
            var withWedge = new ConstrainedDelaunayMesh2 { SnapTolerance = 0.01, WedgeTolerance = 0.03 }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, withWedge.Status);
            Assert.True(SameMesh(withoutWedge.Mesh, withWedge.Mesh), "o = 0.05 must not be merged at WedgeTolerance = 0.03");
        }

        [Fact]
        public void F19_Case3_ShortLargeAngleSegment_NotMerged()
        {
            // Spec F-19 case 3: short segment (5,0)-(5.02, 0.025) at ~51 deg (>= 10 deg) within 0.03 -> NOT merged
            var input = ConstrainedDelaunayMesh2Candidate.Convert(
                new B().Rect(-1, -1, 21, 6).Seg(0, 0, 20, 0).Seg(5, 0, 5.02, 0.025).Build());
            var withoutWedge = new ConstrainedDelaunayMesh2 { SnapTolerance = 0.01, WedgeTolerance = 0 }.Compute(input);
            var withWedge = new ConstrainedDelaunayMesh2 { SnapTolerance = 0.01, WedgeTolerance = 0.03 }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, withWedge.Status);
            Assert.True(SameMesh(withoutWedge.Mesh, withWedge.Mesh), "Short large-angle segment (~51 deg) must not be merged");
        }

        [Fact]
        public void F19_Case4_SlowlyDriftingPolyline_MergedCompletely_ZeroBadTriangles()
        {
            // Spec F-19 case 4: polyline from (2,0) with vertices (2 + 2i, 0.003 * i), i = 1..8 (drifts to 0.024 <= 0.03)
            var b = new B().Rect(-1, -1, 21, 6).Seg(0, 0, 20, 0);
            var poly = new List<double> { 2.0, 0.0 };
            for (int i = 1; i <= 8; ++i) {
                poly.Add(2.0 + 2.0 * i);
                poly.Add(0.003 * i);
            }
            b.Polyline(poly.ToArray()).Snap(0.01).Wedge(0.03).Min(30);
            var bench = b.Build();
            bench.Conforming = true;

            var mesh = AssertOracleClean(bench, new QualityMesh2 {
                MinAngle = 30, SnapTolerance = 0.01, WedgeTolerance = 0.03, Conforming = true
            });

            Assert.Empty(mesh.BadTriangles);
            Assert.True(MinAngleDegrees(mesh) >= 30.0 - 1e-9);

            // Every polyline vertex must have merged onto y = 0
            for (int i = 0; i < bench.Count; ++i) {
                if (bench.X[i] >= 2.0 && bench.X[i] <= 18.0 && bench.Y[i] >= 0.0 && bench.Y[i] <= 0.03) {
                    var pt = mesh.Vertices[mesh.InputToVertex[i]];
                    Assert.Equal(0.0, pt.y);
                }
            }
        }

        [Fact]
        public void F19_Case5_SteeperDriftingPolyline_BorderNotDraggedBeyondTolerance()
        {
            // Spec F-19 case 5: slope 0.0075 * i, i = 1..8 (drifts to 0.06 > 0.03): border (0,0)-(20,0) must not move > 0.03
            var b = new B().Rect(-1, -1, 21, 6).Seg(0, 0, 20, 0);
            var poly = new List<double> { 2.0, 0.0 };
            for (int i = 1; i <= 8; ++i) {
                poly.Add(2.0 + 2.0 * i);
                poly.Add(0.0075 * i);
            }
            b.Polyline(poly.ToArray()).Snap(0.01).Wedge(0.03).Min(20);
            var bench = b.Build();
            bench.Conforming = true;

            var mesh = AssertOracleClean(bench, new QualityMesh2 {
                MinAngle = 20, SnapTolerance = 0.01, WedgeTolerance = 0.03, Conforming = true
            });

            // Border endpoints (0,0) and (20,0) must stay at y = 0 (zero drag)
            for (int i = 0; i < bench.Count; ++i) {
                if ((bench.X[i] == 0.0 || bench.X[i] == 20.0) && bench.Y[i] == 0.0) {
                    var pt = mesh.Vertices[mesh.InputToVertex[i]];
                    Assert.Equal(0.0, pt.y);
                }
            }
            // No input vertex moved by more than WedgeTolerance + SnapTolerance from its original coordinate
            for (int i = 0; i < bench.Count; ++i) {
                var orig = new Vector2d(bench.X[i], bench.Y[i]);
                var actual = mesh.Vertices[mesh.InputToVertex[i]];
                Assert.True((actual - orig).Length <= 0.03 + 0.01,
                    "Input vertex " + i + " drifted too far: " + orig + " -> " + actual);
            }
            // Far end (18, 0.06) must NOT have been pulled onto y = 0
            int farIdx = -1;
            for (int i = 0; i < bench.Count; ++i)
                if (bench.X[i] == 18.0 && Math.Abs(bench.Y[i] - 0.06) < 1e-12) { farIdx = i; break; }
            Assert.True(farIdx >= 0);
            Assert.True(mesh.Vertices[mesh.InputToVertex[farIdx]].y >= 0.05,
                "Far polyline end at y=0.06 should not be collapsed onto y=0");
        }

        [Fact]
        public void WedgeCollapse_WorksWithoutSnapTolerance_WithHeightsRingsAndLocks()
        {
            // ConstrainedDelaunayMesh2 with SnapTolerance = 0, WedgeTolerance = 0.05, linear heights, ring + interior wedge
            var bench = new B()
                .Rect(0, 0, 20, 10)
                .Polyline(4, 0, 14, 0.03, 14, 4)
                .Build();
            var input = ConstrainedDelaunayMesh2Candidate.Convert(bench);
            input.Heights = input.Points.Select(p => 3.0 * p.x - 2.0 * p.y + 1.0).ToList();

            var cdt = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.05 }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, cdt.Status);
            Assert.Equal(input.Points.Count, cdt.Mesh.InputCount);
            // Foot vertex (14, 0) was inserted and interpolated linearly along bottom ring edge
            bool foundFoot = false;
            for (int i = 0; i < cdt.Mesh.Vertices.Count; ++i) {
                var p = cdt.Mesh.Vertices[i];
                Assert.Equal(3.0 * p.x - 2.0 * p.y + 1.0, cdt.Mesh.Heights[i], 10);
                if (Math.Abs(p.x - 14.0) < 1e-12 && Math.Abs(p.y) < 1e-12) foundFoot = true;
            }
            Assert.True(foundFoot, "Expected foot vertex (14, 0) to be created on host edge");

            // Locked wedge segment is NOT collapsed (spec O9)
            var lockedIn = ConstrainedDelaunayMesh2Candidate.Convert(
                new B().Rect(-1, -1, 21, 6).Seg(0, 0, 20, 0).Seg(5, 0, 15, 0.025, marker: 5, locked: true).Build());
            var lockedNoWedge = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0 }.Compute(lockedIn);
            var lockedWithWedge = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.05 }.Compute(lockedIn);
            Assert.True(SameMesh(lockedNoWedge.Mesh, lockedWithWedge.Mesh), "Locked wedge segment must not be collapsed");
        }

        [Fact]
        public void TextFormat_RoundTrips_WedgeTolerance()
        {
            var input = new B().Rect(-1, -1, 21, 6).Seg(0, 0, 20, 0).Snap(1.0 / 128).Wedge(5.0 / 128).Min(30).Build();
            string text = TextFormat.WriteInput(input);
            Assert.Contains("wedge_tolerance ", text);
            var parsed = TextFormat.ReadInput(text);
            Assert.Equal(5.0 / 128, parsed.WedgeTolerance);
            Assert.Equal(TextFormat.InputSha256(input), TextFormat.InputSha256(parsed));

            var plain = new B().Square(10).Min(25).Build();
            string plainText = TextFormat.WriteInput(plain);
            Assert.DoesNotContain("wedge_tolerance", plainText);

            var bad = new B().Square(10).Build();
            bad.WedgeTolerance = -0.01;
            Assert.Throws<InvalidOperationException>(() => TextFormat.WriteInput(bad));
            Assert.Throws<FormatException>(() => TextFormat.ReadInput(plainText.Replace("end\n", "wedge_tolerance -0.01\nend\n")));
        }

        [Fact]
        public void WedgeCollapse_Cancellation_AndScalingOnLargeDriftingPolylines()
        {
            var input = ConstrainedDelaunayMesh2Candidate.Convert(
                new B().Rect(-1, -1, 21, 6).Seg(0, 0, 20, 0).Polyline(5, 0, 15, 0.025, 15, 5).Build());
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                new QualityMesh2 { MinAngle = 30, WedgeTolerance = 0.03 }.Compute(input, cts.Token));

            // Multi-scale BVH scaling check: n vs 4n parallel hosts with thin wedges (verifies O(E log E), no quadratic blowup)
            ConstrainedMesh2Input MakeStripes(int count)
            {
                var b = new B().Rect(-1, -1, 25, count * 2 + 1);
                for (int i = 0; i < count; ++i) {
                    double y = 2.0 * i;
                    b.Seg(0, y, 20, y);
                    b.Polyline(2, y, 14, y + 0.02, 14, y + 0.5);
                }
                return ConstrainedDelaunayMesh2Candidate.Convert(b.Build());
            }
            var r1 = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 }.Compute(MakeStripes(40));
            var r4 = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 }.Compute(MakeStripes(160));
            Assert.Equal(Triangulation2Status.Success, r1.Status);
            Assert.Equal(Triangulation2Status.Success, r4.Status);
            Assert.True(r4.Mesh.Triangles.Count >= 3 * r1.Mesh.Triangles.Count);
        }

        static ConstrainedMesh2 AssertOracleCleanM2(Mesh2Input benchInput, ConstrainedDelaunayMesh2 mesher)
        {
            var g3Input = ConstrainedDelaunayMesh2Candidate.Convert(benchInput);
            var res = mesher.Compute(g3Input);
            Assert.True(res.Status == Triangulation2Status.Success, string.Join("; ", res.Diagnostics));
            Assert.NotNull(res.Mesh);
            var outObj = ConstrainedDelaunayMesh2Candidate.Output(res);
            var report = Oracle.Check(benchInput, outObj, new OracleExpect { Milestone = Milestone.M2 });
            Assert.True(report.Ok, "M2 Oracle violations:\n" + string.Join("\n", report.Violations.Select(v => v.ToString())));
            return res.Mesh;
        }

        [Fact]
        public void HostSegmentEndpointsStayPinned_WhenAlsoShallowToLongerSegment()
        {
            // Edge 0 (len 4): (1, 0)-(5, -0.01) merges onto Edge 1 (len 8): (0, 0)-(8, 0), pinning (0, 0) and (8, 0).
            // Edge 2 (len 20): (0, 0)-(20, 0.04) is shallower than 10 deg and within WedgeTolerance (0.03) of (8, 0).
            // Because Edge 1 already acted as a host, its endpoint (8, 0) must remain pinned at y = 0.
            var benchInput = new B()
                .Rect(-1, -1, 21, 6)
                .Point(1, 0).Point(5, -0.01)
                .Point(0, 0).Point(8, 0)
                .Point(20, 0.04)
                .Wedge(0.03)
                .Build();
            benchInput.Segments.Add(new SegmentInput(4, 5)); // short wedge onto edge (6, 7)
            benchInput.Segments.Add(new SegmentInput(6, 7)); // host for edge (4, 5)
            benchInput.Segments.Add(new SegmentInput(6, 8)); // longer segment shallow to edge (6, 7)

            var mesh = AssertOracleCleanM2(benchInput, new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 });
            int v7 = mesh.InputToVertex[7];
            Assert.Equal(8.0, mesh.Vertices[v7].x);
            Assert.Equal(0.0, mesh.Vertices[v7].y);
        }

        [Fact]
        public void CaseI_ThenCaseII_TwoHosts_DoesNotReuseStaleFootByCoord()
        {
            // Finding 1 regression: Case I moves q=(10, 0.025) to (10, 0.0) on H1;
            // later Case II on H2 needs foot (10, 0.025) and must NOT reuse stale footByCoord[(10, 0.025)] -> q.
            var benchInput = new B()
                .Rect(-1, -1, 21, 6)
                .Seg(0, 0, 20, 0)            // H1
                .Seg(0, 0.025, 20, 0.025)    // H2
                .Seg(2, 0, 10, 0.025)        // E1: free wedge on H1 (Case I moves (10, 0.025) -> (10, 0))
                .Polyline(2, 0.025, 10, 0.05, 10, 5) // E2: corner wedge on H2 (Case II foot (10, 0.025))
                .Wedge(0.03)
                .Build();

            var mesh = AssertOracleCleanM2(benchInput, new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 });
            // A fresh foot vertex at (10, 0.025) must exist on H2
            Assert.Contains(mesh.Vertices, p => Math.Abs(p.x - 10.0) < 1e-12 && Math.Abs(p.y - 0.025) < 1e-12);
        }

        [Fact]
        public void DuplicateInputCoordinates_AtWedgeCornerAndLockedEndpoint_StayUnified()
        {
            // Finding 2 regression (a): duplicate input points at corner (15, 0.025) must stay unified (Case II, not torn apart)
            var inp = new Mesh2Input {
                X = new[] { -1.0, 21.0, 21.0, -1.0, 0.0, 20.0, 5.0, 15.0, 15.0, 15.0 },
                Y = new[] { -1.0, -1.0, 6.0, 6.0, 0.0, 0.0, 0.0, 0.025, 0.025, 5.0 },
                WedgeTolerance = 0.03
            };
            inp.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false));
            inp.Segments.Add(new SegmentInput(4, 5));
            inp.Segments.Add(new SegmentInput(6, 7));
            inp.Segments.Add(new SegmentInput(8, 9));

            var mesh = AssertOracleCleanM2(inp, new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 });
            Assert.Equal(mesh.InputToVertex[7], mesh.InputToVertex[8]);
            Assert.Equal(0.025, mesh.Vertices[mesh.InputToVertex[7]].y);

            // Finding 2 regression (b): duplicate coordinate shared with a locked segment endpoint must not move under Case I
            var inp2 = new Mesh2Input {
                X = new[] { -1.0, 21.0, 21.0, -1.0, 0.0, 20.0, 5.0, 15.0, 15.0, 18.0 },
                Y = new[] { -1.0, -1.0, 6.0, 6.0, 0.0, 0.0, 0.0, 0.025, 0.025, 0.03 },
                WedgeTolerance = 0.03
            };
            inp2.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false));
            inp2.Segments.Add(new SegmentInput(4, 5));
            inp2.Segments.Add(new SegmentInput(6, 7));
            inp2.Segments.Add(new SegmentInput(8, 9, 0, locked: true));

            var mesh2 = AssertOracleCleanM2(inp2, new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 });
            Assert.Equal(mesh2.InputToVertex[7], mesh2.InputToVertex[8]);
            Assert.Equal(0.025, mesh2.Vertices[mesh2.InputToVertex[7]].y);
        }

        [Fact]
        public void HostPriority_LockedAndRingHostsWinOverSlightlyLongerWedgeHypotenuse()
        {
            // Finding 3a: locked host H=(0,0)-(10,0) (len 10) vs tilted wedge E=(0,0)-(10, 0.025) (len sqrt(100.000625) > 10)
            var b1 = new B()
                .Rect(-1, -1, 12, 6)
                .Point(0, 0).Point(10, 0).Point(10, 0.025)
                .Wedge(0.03);
            var inp1 = b1.Build();
            inp1.Segments.Add(new SegmentInput(4, 5, 0, locked: true));
            inp1.Segments.Add(new SegmentInput(4, 6));

            var m1 = AssertOracleCleanM2(inp1, new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 });
            // Wedge far endpoint 6 must collapse onto locked host endpoint (10, 0)
            Assert.Equal(m1.InputToVertex[5], m1.InputToVertex[6]);
            Assert.Equal(0.0, m1.Vertices[m1.InputToVertex[6]].y);

            // Finding 3b: outer ring edge (0,0)-(10,0) (len 10) vs free interior segment (0,0)-(10, 0.025) (len > 10)
            var b2 = new B()
                .Square(10)
                .Point(10, 0.025)
                .Wedge(0.03);
            var inp2 = b2.Build();
            inp2.Segments.Add(new SegmentInput(0, 4));

            var m2 = AssertOracleCleanM2(inp2, new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 });
            // Outer ring corner 1=(10,0) must not move; free segment endpoint 4 collapses onto (10,0)
            Assert.Equal(10.0, m2.Vertices[m2.InputToVertex[1]].x);
            Assert.Equal(0.0, m2.Vertices[m2.InputToVertex[1]].y);
            Assert.Equal(m2.InputToVertex[1], m2.InputToVertex[4]);
        }

        [Fact]
        public void AnchorBestP_IsPinnedAfterCaseII_SoSecondHostCannotRipReroutedEdge()
        {
            // Finding 4 regression: E1=(5,0)-(15,0.02) + wall reroutes onto H1=(0,0)-(20,0) via foot (15,0).
            // E2=(0,0.01)-(5,0) against H2=(0,0.01)-(20,0.01) must NOT move anchor (5,0) onto H2.
            var b = new B()
                .Rect(-1, -1, 21, 6)
                .Point(0, 0).Point(20, 0)         // 4, 5: H1
                .Point(0, 0.01).Point(20, 0.01)   // 6, 7: H2
                .Point(5, 0).Point(15, 0.02).Point(15, 5) // 8, 9, 10: E1 + wall
                .Wedge(0.03);
            var inp = b.Build();
            inp.Segments.Add(new SegmentInput(4, 5));
            inp.Segments.Add(new SegmentInput(6, 7));
            inp.Segments.Add(new SegmentInput(8, 9));
            inp.Segments.Add(new SegmentInput(9, 10));
            inp.Segments.Add(new SegmentInput(6, 8)); // E2

            var mesh = AssertOracleCleanM2(inp, new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 });
            Assert.Equal(5.0, mesh.Vertices[mesh.InputToVertex[8]].x);
            Assert.Equal(0.0, mesh.Vertices[mesh.InputToVertex[8]].y);
        }

        [Fact]
        public void LargeFiniteHeights_CaseIIFootInterpolationDoesNotOverflow()
        {
            // Finding 5 regression: z0 = -1e308, z1 = 1e308 must not overflow (z1 - z0) to Infinity
            var input = new ConstrainedMesh2Input {
                Points = new List<Vector2d> {
                    new Vector2d(-1, -1), new Vector2d(21, -1), new Vector2d(21, 6), new Vector2d(-1, 6),
                    new Vector2d(0, 0), new Vector2d(20, 0),
                    new Vector2d(5, 0), new Vector2d(15, 0.025), new Vector2d(15, 5)
                },
                Heights = new List<double> { 0, 0, 0, 0, -1e308, 1e308, -0.5e308, 0.5e308, 0 },
                Rings = new List<Mesh2Ring> { new Mesh2Ring(new[] { 0, 1, 2, 3 }, false) },
                Segments = new List<Mesh2Segment> {
                    new Mesh2Segment(4, 5),
                    new Mesh2Segment(6, 7),
                    new Mesh2Segment(7, 8)
                }
            };
            var res = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            Assert.NotNull(res.Mesh.Heights);
            foreach (double z in res.Mesh.Heights)
                Assert.False(double.IsNaN(z) || double.IsInfinity(z));
            // Foot at (15, 0) has t = 0.75 -> 0.25 * (-1e308) + 0.75 * (1e308) = 0.5e308
            int footIdx = -1;
            for (int i = 0; i < res.Mesh.Vertices.Count; ++i)
                if (res.Mesh.Vertices[i].x == 15.0 && res.Mesh.Vertices[i].y == 0.0) footIdx = i;
            Assert.True(footIdx >= 0);
            Assert.Equal(0.5e308, res.Mesh.Heights[footIdx], 1e295);
        }

        [Fact]
        public void ShuffledLongParallelStripes_CentroidSplitBvhScalesSubQuadratically()
        {
            // Finding 6 regression: shuffled long horizontal stripes (L = 10000 >> y_span) must NOT trigger O(E^2)
            ConstrainedMesh2Input MakeShuffledStripes(int count)
            {
                var pts = new List<Vector2d>(4 + count * 5) {
                    new Vector2d(-10, -10), new Vector2d(10010, -10), new Vector2d(10010, count * 0.5 + 10), new Vector2d(-10, count * 0.5 + 10)
                };
                var segs = new List<Mesh2Segment>(count * 3);
                // Deterministic pseudo-random shuffle using coprime stride (197 is prime, coprime to 128 and 512)
                for (int idx = 0; idx < count; ++idx) {
                    int i = (idx * 197 + 31) % count;
                    double y = 0.5 * i;
                    int b = pts.Count;
                    pts.Add(new Vector2d(0, y));
                    pts.Add(new Vector2d(10000, y));
                    pts.Add(new Vector2d(100, y));
                    pts.Add(new Vector2d(200, y + 0.02));
                    pts.Add(new Vector2d(200, y + 0.25));
                    segs.Add(new Mesh2Segment(b, b + 1));
                    segs.Add(new Mesh2Segment(b + 2, b + 3));
                    segs.Add(new Mesh2Segment(b + 3, b + 4));
                }
                return new ConstrainedMesh2Input {
                    Points = pts,
                    Rings = new List<Mesh2Ring> { new Mesh2Ring(new[] { 0, 1, 2, 3 }, false) },
                    Segments = segs
                };
            }

            WedgeCollapse2.Apply(MakeShuffledStripes(128), 0.03, CancellationToken.None, out _, out int r1, out long visits1);
            WedgeCollapse2.Apply(MakeShuffledStripes(512), 0.03, CancellationToken.None, out _, out int r4, out long visits4);
            Assert.Equal(128, r1);
            Assert.Equal(512, r4);
            double ratio = (double)visits4 / visits1;
            // O(E log E) on 4x input scales by ~4.5-6x; O(E^2) AABB-split blows up to ~16x
            Assert.True(ratio < 8.0, $"BVH visits scaled by {ratio:F2}x ({visits1} -> {visits4}), expected sub-quadratic < 8x");
        }

        [Fact]
        public void ExtremePow2Scales_WedgeCollapseIsExactWithoutUnderflowOrOverflow()
        {
            var basePoints = new[] {
                new Vector2d(-1, -1), new Vector2d(21, -1), new Vector2d(21, 6), new Vector2d(-1, 6),
                new Vector2d(0, 0), new Vector2d(20, 0),
                new Vector2d(5, 0), new Vector2d(15, 1.0 / 32), new Vector2d(15, 5)
            };
            ConstrainedMesh2Input ScaleInput(double scale) => new ConstrainedMesh2Input {
                Points = basePoints.Select(p => new Vector2d(p.x * scale, p.y * scale)).ToList(),
                Rings = new List<Mesh2Ring> { new Mesh2Ring(new[] { 0, 1, 2, 3 }, false) },
                Segments = new List<Mesh2Segment> { new Mesh2Segment(4, 5), new Mesh2Segment(6, 7), new Mesh2Segment(7, 8) }
            };

            var baseRes = new QualityMesh2 { MinAngle = 30, SnapTolerance = 1.0 / 128, WedgeTolerance = 5.0 / 128 }.Compute(ScaleInput(1.0));
            Assert.Equal(Triangulation2Status.Success, baseRes.Status);
            Assert.Empty(baseRes.Mesh.BadTriangles);

            foreach (int exp in new[] { -200, 200 }) {
                double s = ExactPoint3.ScaleB(1.0, exp);
                var scaled = new QualityMesh2 { MinAngle = 30, SnapTolerance = (1.0 / 128) * s, WedgeTolerance = (5.0 / 128) * s }.Compute(ScaleInput(s));
                Assert.Equal(Triangulation2Status.Success, scaled.Status);
                Assert.Empty(scaled.Mesh.BadTriangles);
                Assert.Equal(baseRes.Mesh.Vertices.Count, scaled.Mesh.Vertices.Count);
                Assert.Equal(baseRes.Mesh.Triangles.Count, scaled.Mesh.Triangles.Count);
                for (int i = 0; i < baseRes.Mesh.Vertices.Count; ++i) {
                    Assert.Equal(baseRes.Mesh.Vertices[i].x * s, scaled.Mesh.Vertices[i].x);
                    Assert.Equal(baseRes.Mesh.Vertices[i].y * s, scaled.Mesh.Vertices[i].y);
                }
            }
        }

        static readonly Vector2d[] SimilarityBasePoints = {
            new Vector2d(-1, -1), new Vector2d(21, -1), new Vector2d(21, 6), new Vector2d(-1, 6),
            new Vector2d(0, 0), new Vector2d(20, 0),
            new Vector2d(5, 0), new Vector2d(15, 1.0 / 32), new Vector2d(15, 5)
        };

        static Mesh2Input SimilarityInput(Similarity sim)
        {
            var b = new B();
            foreach (var p in SimilarityBasePoints) {
                var q = sim.Apply(new Vector3d(p.x, p.y, 0));
                b.Point(q.x, q.y);
            }
            b.Snap((1.0 / 128) * sim.Scale).Wedge((5.0 / 128) * sim.Scale).Min(30);
            var inp = b.Build();
            inp.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false));
            inp.Segments.Add(new SegmentInput(4, 5));
            inp.Segments.Add(new SegmentInput(6, 7));
            inp.Segments.Add(new SegmentInput(7, 8));
            return inp;
        }

        static QualityMesh2 SimilarityMesher(Similarity sim) => new QualityMesh2 {
            MinAngle = 30, SnapTolerance = (1.0 / 128) * sim.Scale, WedgeTolerance = (5.0 / 128) * sim.Scale, Conforming = true
        };

        // The oracle judges the baseline and the frames that are no 2^k scaling; an exact frame must equal the baseline scaled, bit
        // for bit, so the oracle's verdict on it would repeat the baseline's.
        static void CheckSimilarityFrame(Similarity sim, ConstrainedMesh2 baseline)
        {
            var benchInput = SimilarityInput(sim);
            var m = SimilarityMesher(sim);
            ConstrainedMesh2 mesh;
            if (sim.IsExact) {
                var res = m.Compute(ConstrainedDelaunayMesh2Candidate.Convert(benchInput));
                Assert.Equal(Triangulation2Status.Success, res.Status);
                mesh = res.Mesh;
            } else mesh = AssertOracleClean(benchInput, m);
            if (sim.IsExact) {
                Assert.Empty(mesh.BadTriangles);
                Assert.True(MinAngleDegrees(mesh) >= 30.0 - 1e-9, "Min angle below 30 under " + sim.Name);
                Assert.Equal(baseline.Vertices.Count, mesh.Vertices.Count);
                Assert.Equal(baseline.Triangles.Count, mesh.Triangles.Count);
                for (int i = 0; i < baseline.Vertices.Count; ++i) {
                    Assert.Equal(baseline.Vertices[i].x * sim.Scale, mesh.Vertices[i].x);
                    Assert.Equal(baseline.Vertices[i].y * sim.Scale, mesh.Vertices[i].y);
                }
                for (int i = 0; i < baseline.Triangles.Count; ++i)
                    Assert.Equal(baseline.Triangles[i], mesh.Triangles[i]);
            }
        }

        [Fact]
        public void WedgeCollapse_SimilarityAll2D_Reuse_AndParallelDeterminism()
        {
            var baselineInput = SimilarityInput(Similarity.Identity);
            var baselineMesher = SimilarityMesher(Similarity.Identity);
            var baseline = AssertOracleClean(baselineInput, baselineMesher);
            Assert.Empty(baseline.BadTriangles);

            // (the rotated, UTM, millimetre frame is the oracle's exact arithmetic on long rationals, 3.5 s: its own test below)
            foreach (var sim in Similarity.All2D())
                if (sim != Similarity.RotatedZUtmMillimetre) CheckSimilarityFrame(sim, baseline);

            // Instance reuse
            var g3BaselineInput = ConstrainedDelaunayMesh2Candidate.Convert(baselineInput);
            var again = baselineMesher.Compute(g3BaselineInput);
            Assert.Equal(Triangulation2Status.Success, again.Status);
            Assert.True(SameMesh(baseline, again.Mesh), "Reused QualityMesh2 instance produced different output");

            // Parallel determinism across 8 threads
            var results = new ConstrainedMesh2[8];
            Parallel.For(0, 8, i => {
                results[i] = SimilarityMesher(Similarity.Identity).Compute(ConstrainedDelaunayMesh2Candidate.Convert(baselineInput)).Mesh;
            });
            for (int i = 0; i < results.Length; ++i)
                Assert.True(SameMesh(baseline, results[i]), "Parallel run " + i + " differed from serial");
        }

        [Fact]
        [Trait("Category", "Slow")] // oracle judgement of the rotated UTM millimetre frame: exact rationals of 20+ digits, about 3.5 s
        public void WedgeCollapse_RotatedUtmMillimetreFrame_IsOracleClean()
        {
            var baseline = AssertOracleClean(SimilarityInput(Similarity.Identity), SimilarityMesher(Similarity.Identity));
            CheckSimilarityFrame(Similarity.RotatedZUtmMillimetre, baseline);
        }

        // ---- review fixes (#1769): moved vertices on a rotated host, rerouted hosts, new crossings ----

        static ConstrainedMesh2Input Wedge2Input(double[] xy, params int[][] segments)
        {
            var input = new ConstrainedMesh2Input();
            for (int i = 0; i + 1 < xy.Length; i += 2) input.Points.Add(new Vector2d(xy[i], xy[i + 1]));
            foreach (var sg in segments) input.Segments.Add(new Mesh2Segment(sg[0], sg[1], 0, false));
            return input;
        }

        [Fact]
        public void RotatedHost_NoSnap_MovedVertexLiesOnTheHostWithinRounding()
        {
            // Review probe: host (0,0)-(20,7), no snap grid. The foot of a rotated host is not representable, so the moved vertex is
            // the rounded projection: within a few ulp of the host line (the documented contract), and the mesh stays valid.
            double[] xy = { 0, 0, 20, 7, 1, 0.35, 3.0, 1.07, -1, -1, 21, -1, 21, 8, -1, 8 };
            var input = Wedge2Input(xy, new[] { 0, 1 }, new[] { 2, 3 });
            input.Rings.Add(new Mesh2Ring(new[] { 4, 5, 6, 7 }, false, 0));
            var applied = WedgeCollapse2.Apply(input, 0.03, CancellationToken.None, out int merged, out int rerouted);
            Assert.Equal(1, merged);
            Assert.Equal(0, rerouted);
            Vector2d q = applied.Points[3];
            Assert.NotEqual(new Vector2d(3.0, 1.07), q);
            double dist = Math.Abs(7.0 * q.x - 20.0 * q.y) / Math.Sqrt(7.0 * 7.0 + 20.0 * 20.0);
            Assert.True(dist <= 8 * MathUtil.Epsilon * 20.0, "moved vertex " + q + " is " + dist + " from the host line");
            Assert.True(new Vector2d(3.0, 1.07).Distance(q) <= 0.03);
            var res = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
        }

        [Fact]
        public void HostThatCaseIIRerouted_IsNoHostForALaterEdge()
        {
            // h = (0,0)-(10,0.2) is rerouted by Case II onto H = (0,0)-(20,0) (its far end (10,0.2) has a wall). e2 = (5,0.1)-(6,0.125) comes
            // after h in the input order and lies within the tolerance of h: it must not collapse onto a line that no longer exists.
            double[] xy = { 0, 0, 20, 0, 10, 0.2, 10, 3, 5, 0.1, 6, 0.125 };
            var input = Wedge2Input(xy, new[] { 0, 1 }, new[] { 0, 2 }, new[] { 2, 3 }, new[] { 4, 5 });
            var applied = WedgeCollapse2.Apply(input, 0.3, CancellationToken.None, out int merged, out int rerouted);
            Assert.Equal(1, rerouted);
            Assert.Equal(0, merged);
            Assert.Equal(new Vector2d(6, 0.125), applied.Points[5]);
        }

        [Fact]
        public void HostUsedByAnEarlierCollapse_IsNotReroutedLater()
        {
            // The same input, e2 first: e2 collapses onto h. Then h (a Case II candidate) must keep its line, or the vertex that was
            // moved onto it would lie on nothing.
            double[] xy = { 0, 0, 20, 0, 10, 0.2, 10, 3, 5, 0.1, 6, 0.125 };
            var input = Wedge2Input(xy, new[] { 0, 1 }, new[] { 4, 5 }, new[] { 0, 2 }, new[] { 2, 3 });
            var applied = WedgeCollapse2.Apply(input, 0.3, CancellationToken.None, out int merged, out int rerouted);
            Assert.Equal(1, merged);
            Assert.Equal(0, rerouted);
            var q = applied.Points[5];
            Assert.True(Math.Abs(q.y - 0.02 * q.x) <= 8 * MathUtil.Epsilon * Math.Max(Math.Abs(q.y), Math.Abs(0.02 * q.x)), "e2's far end " + q + " is not on h (within 8 ulp)");
        }

        [Fact]
        public void CaseIMove_ThatWouldCrossAnotherConstraint_IsRefused()
        {
            // Polyline (5,0)-(15,0.025)-(25,0.02) along H = (0,0)-(30,0). Moving (15,0.025) onto H turns its second edge into
            // (15,0)-(25,0.02), which crosses S = (20,0.012)-(20,0.0095); S does not meet the input's edge. The move is refused
            // (no change), so the input stays valid without ResolveCrossings.
            double[] xy = { 0, 0, 30, 0, 5, 0, 15, 0.025, 25, 0.02, 20, 0.012, 20, 0.0095, -1, -1, 31, -1, 31, 2, -1, 2 };
            var input = Wedge2Input(xy, new[] { 0, 1 }, new[] { 2, 3 }, new[] { 3, 4 }, new[] { 5, 6 });
            input.Rings.Add(new Mesh2Ring(new[] { 7, 8, 9, 10 }, false, 0));
            var applied = WedgeCollapse2.Apply(input, 0.03, CancellationToken.None, out int merged, out int rerouted);
            Assert.Equal(0, merged);
            Assert.Equal(new Vector2d(15, 0.025), applied.Points[3]);
            var res = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03, ResolveCrossings = false }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
        }

        [Fact]
        public void CaseIMove_WithoutANewCrossing_StillHappens()
        {
            // The same polyline without S: the move is made (the refusal is not a blanket veto).
            double[] xy = { 0, 0, 30, 0, 5, 0, 15, 0.025, 25, 0.02, -1, -1, 31, -1, 31, 2, -1, 2 };
            var input = Wedge2Input(xy, new[] { 0, 1 }, new[] { 2, 3 }, new[] { 3, 4 });
            input.Rings.Add(new Mesh2Ring(new[] { 5, 6, 7, 8 }, false, 0));
            WedgeCollapse2.Apply(input, 0.03, CancellationToken.None, out int merged, out _);
            Assert.True(merged >= 1, "the polyline collapses onto the host without S");
        }

        [Fact]
        public void CaseIIReroute_ThatWouldCrossAnotherConstraint_IsRefused()
        {
            // h = (0,0)-(10,0.2) with a wall at its far end is rerouted along H = (0,0)-(20,0) and up (10,0)-(10,0.2). S = (9.9,0.1)-(10.1,0.1)
            // runs between h's end and H: the connector would cross it, h does not. The reroute is refused, so the input stays as it is.
            double[] xy = { 0, 0, 20, 0, 10, 0.2, 10, 3, 9.9, 0.1, 10.1, 0.1, -1, -1, 21, -1, 21, 4, -1, 4 };
            var input = Wedge2Input(xy, new[] { 0, 1 }, new[] { 0, 2 }, new[] { 2, 3 }, new[] { 4, 5 });
            input.Rings.Add(new Mesh2Ring(new[] { 6, 7, 8, 9 }, false, 0));
            WedgeCollapse2.Apply(input, 0.3, CancellationToken.None, out int merged, out int rerouted);
            Assert.Equal(0, rerouted);
            Assert.Equal(0, merged);
            var res = new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.3, ResolveCrossings = false }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
        }

        [Fact]
        public void CaseIIReroute_WithoutANewCrossing_StillHappens()
        {
            // the same input without S: the reroute is made (the refusal is not a blanket veto)
            double[] xy = { 0, 0, 20, 0, 10, 0.2, 10, 3, -1, -1, 21, -1, 21, 4, -1, 4 };
            var input = Wedge2Input(xy, new[] { 0, 1 }, new[] { 0, 2 }, new[] { 2, 3 });
            input.Rings.Add(new Mesh2Ring(new[] { 4, 5, 6, 7 }, false, 0));
            WedgeCollapse2.Apply(input, 0.3, CancellationToken.None, out _, out int rerouted);
            Assert.Equal(1, rerouted);
        }
    }
}
