using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using g3;
using Meshing2Acceptance;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Targeted regression, invariance, reuse, and determinism tests for the Perf PR B optimizations in
    /// <see cref="QualityMesh2"/> (lazy per-vertex source cache, PairOf fast-reject, BestCandidate verified path
    /// with locked-edge fallback, zero-allocation Collect/EncroachedByPoint/DeleteFreeInCircle, and
    /// ValidGridSplit/ConstraintInPixel AABB/pixel fast paths).
    /// </summary>
    public class QualityMesh2OptimizationTests
    {
        static OracleReport Judge(Mesh2Input input, out Mesh2Output output)
        {
            output = new QualityMesh2Candidate().Run(input);
            return Oracle.Check(input, output, new OracleExpect { Milestone = Milestone.M3 });
        }

        static Mesh2Input WedgeBox(double angleDeg, double scale = 1.0, double snap = 0.0, bool conforming = false)
        {
            double rad = angleDeg * Math.PI / 180.0;
            double[] xy = {
                0, 0,
                1 * scale, 0,
                Math.Cos(rad) * scale, Math.Sin(rad) * scale,
                -0.5 * scale, -0.5 * scale,
                1.5 * scale, -0.5 * scale,
                1.5 * scale, 1.5 * scale,
                -0.5 * scale, 1.5 * scale,
                0.4 * scale, 0.15 * scale,
                0.7 * scale, 0.25 * scale,
                0.5 * scale, -0.2 * scale
            };
            var input = Generators.Literal(xy);
            input.Segments.Add(new SegmentInput(0, 1, 1));
            input.Segments.Add(new SegmentInput(0, 2, 2));
            input.Rings.Add(new RingInput(new[] { 3, 4, 5, 6 }, false, 10));
            input.MinAngleDeg = 30;
            input.ConstrainedQuality = !conforming;
            input.Conforming = conforming;
            input.SnapTolerance = snap;
            input.SteinerLimit = 20000;
            return input;
        }

        [Theory]
        [InlineData(25.0)]
        [InlineData(59.5)]   // strictly below 60 deg: sin^2 ~= 0.742 < 0.75, must NOT be rejected by PairOf 0.76 guard
        [InlineData(60.5)]   // just above 60 deg: sin^2 ~= 0.757, falls through 0.76 guard to exact check
        [InlineData(62.0)]   // sin^2 ~= 0.78 > 0.76: hits PairOf fast-reject
        [InlineData(90.0)]   // exact axis-aligned 90 deg: hits exact orthogonal guard
        public void PairOfFastRejectBoundary_MatchesOracle(double angleDeg)
        {
            var input = WedgeBox(angleDeg);
            var report = Judge(input, out var output);
            Assert.Equal(Mesh2Status.Success, output.Status);
            Assert.True(output.Triangles.Length > 0);
            Assert.True(report.Ok, $"angle {angleDeg}: {report}");
        }

        [Theory]
        [InlineData(59.5, -400)] // l1sq ~ 2^-800 < 1e-140: bypasses PairOf fast-reject, exercises ScaleB path
        [InlineData(59.5, 0)]
        [InlineData(59.5, 200)]  // normal large scale (2^200), verifies 2^k bit-identity
        [InlineData(62.0, -400)] // > 60 deg fast-reject angle at sub-threshold scale vs normal scale
        [InlineData(62.0, 200)]
        public void PairOfExtremeScales_AreValidAndBitIdenticalUpToPowerOfTwo(double angleDeg, int exp)
        {
            double scale = ExactPoint3.ScaleB(1.0, exp);
            var baseInput = WedgeBox(angleDeg, 1.0);
            var scaledInput = WedgeBox(angleDeg, scale);

            var baseReport = Judge(baseInput, out var baseOut);
            var scaledReport = Judge(scaledInput, out var scaledOut);

            Assert.Equal(Mesh2Status.Success, baseOut.Status);
            Assert.Equal(Mesh2Status.Success, scaledOut.Status);
            Assert.True(baseReport.Ok, "base: " + baseReport);
            Assert.True(scaledReport.Ok, $"angle {angleDeg}, exp {exp}: {scaledReport}");

            Assert.Equal(baseOut.VX.Length, scaledOut.VX.Length);
            Assert.Equal(baseOut.Triangles.Length, scaledOut.Triangles.Length);
            for (int i = 0; i < baseOut.VX.Length; ++i) {
                Assert.Equal(ExactPoint3.ScaleB(baseOut.VX[i], exp), scaledOut.VX[i]);
                Assert.Equal(ExactPoint3.ScaleB(baseOut.VY[i], exp), scaledOut.VY[i]);
            }
            Assert.Equal(baseOut.Triangles, scaledOut.Triangles);
        }

        [Theory]
        [InlineData(59.5)]
        [InlineData(62.0)]
        public void PairOfLargeSpanExceedsUpperFastRejectThreshold_MatchesOracle(double angleDeg)
        {
            // Segment 0-2 has length 1.15e70 (l2sq = 1.3225e140 > 1e140) and outer ring edges have length 1.9e70
            // (3.61e140 > 1e140), while all coordinates stay within CoordinateLimit = 1e70, genuinely bypassing
            // the upper l1sq < 1e140 fast-reject guard in PairOf.
            double s = 0.65e70;
            double rad = angleDeg * Math.PI / 180.0;
            double scale2 = 1.15e70;
            double bx = -0.5 * s + scale2 * Math.Cos(rad);
            double by = -0.4 * s + scale2 * Math.Sin(rad);
            double[] xy = {
                -0.5 * s, -0.4 * s,
                0.9 * s, -0.4 * s,
                bx, by,
                -0.95e70, -0.95e70,
                0.95e70, -0.95e70,
                0.95e70, 0.95e70,
                -0.95e70, 0.95e70,
                0.0, -0.2 * s,
                0.2 * s, 0.0
            };
            var input = Generators.Literal(xy);
            input.Segments.Add(new SegmentInput(0, 1, 1));
            input.Segments.Add(new SegmentInput(0, 2, 2));
            input.Rings.Add(new RingInput(new[] { 3, 4, 5, 6 }, false, 10));
            input.MinAngleDeg = 30;
            input.ConstrainedQuality = true;
            input.SteinerLimit = 20000;

            var report = Judge(input, out var output);
            Assert.Equal(Mesh2Status.Success, output.Status);
            Assert.True(output.Triangles.Length > 0);
            Assert.True(report.Ok, $"large-span angle {angleDeg}: {report}");
        }

        [Fact]
        public void BestCandidateVerifiedPath_WithLockedEdgeAtDefaultPoint_StillTriggersLockedFallback()
        {
            // Exact dyadic Pythagorean triangle (1.5, 1.625), (2.5, 1.625), (2.0, 1.375):
            //   - circumcentre is EXACTLY (2.0, 2.0) with radius 0.625 (0.5^2 + 0.375^2 = 0.625^2 = 0.390625),
            //     lying directly ON the locked horizontal segment (0.5, 2.0) - (3.5, 2.0) (Orient2d == 0).
            //   - base angles are atan(0.5) ~= 26.565 deg < 30 deg, OffCentre is false (dflt == cc).
            //   - Walk stops at the triangle incident to the locked edge with blocked == -1, Score/Insertable
            //     accept dflt = (2.0, 2.0), and every unblocked petal candidate below y = 2.0 has smaller radius,
            //     so BestCandidate returns verified == true, chosen == false (best == 0).
            //   - SplitTriangle must still invoke LockedEdgeAt(at, c) when verified && !chosen && anyLocked
            //     so the locked segment is never split.
            var input = new Mesh2Input {
                X = new[] { 0.0, 4.0, 4.0, 0.0, 0.5, 3.5, 1.5, 2.5, 2.0 },
                Y = new[] { 0.0, 0.0, 4.0, 4.0, 2.0, 2.0, 1.625, 1.625, 1.375 }
            };
            input.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false, 1));
            input.Segments.Add(new SegmentInput(4, 5, 10) { Locked = true });
            input.MinAngleDeg = 30;
            input.ConstrainedQuality = true;
            input.SteinerLimit = 20000;

            var report = Judge(input, out var output);
            Assert.Equal(Mesh2Status.Success, output.Status);
            Assert.True(report.Ok, report.ToString());

            // The locked segment (marker 10) must remain a single unsplit subsegment connecting (0.5, 2) and (3.5, 2).
            var lockedSubs = output.Subsegments.Where(s => s.Marker == 10).ToList();
            Assert.Single(lockedSubs);
            var s0 = lockedSubs[0];
            var p0 = new Vector2d(output.VX[s0.A], output.VY[s0.A]);
            var p1 = new Vector2d(output.VX[s0.B], output.VY[s0.B]);
            Assert.True(
                (p0 == new Vector2d(0.5, 2.0) && p1 == new Vector2d(3.5, 2.0)) ||
                (p1 == new Vector2d(0.5, 2.0) && p0 == new Vector2d(3.5, 2.0)),
                $"Locked segment endpoints changed: {p0} - {p1}");
        }

        [Fact]
        public void VertexSourceCache_CrossingWedgesAndTJunctions_PassesOracleAndTagChecks()
        {
            // Crossing constraints + acute wedges + T-junctions at MinAngle = 30 exercise SplitSegment invalidation
            // of vertSrcState, ApexExempt, and SpansSmallAngle.
            var input = new Mesh2Input {
                X = new[] {
                    0.0, 10.0, 10.0, 0.0,
                    1.0, 9.0, 1.0, 9.0,
                    5.0, 9.0, 2.0, 8.0,
                    3.0, 7.0
                },
                Y = new[] {
                    0.0, 0.0, 10.0, 10.0,
                    2.0, 3.5, 3.0, 2.0,
                    2.75, 5.0, 7.0, 7.2,
                    5.0, 5.5
                }
            };
            input.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false, 1));
            input.Segments.Add(new SegmentInput(4, 5, 2));   // crosses 6-7 at a small angle
            input.Segments.Add(new SegmentInput(6, 7, 3));
            input.Segments.Add(new SegmentInput(8, 9, 4));   // T-junction / acute angle
            input.Segments.Add(new SegmentInput(10, 11, 5));
            input.MinAngleDeg = 30;
            input.ConstrainedQuality = true;
            input.SteinerLimit = 30000;

            bool prevTags = QualityMesh2.Refiner.CheckTagsForTests;
            bool prevVertSrc = QualityMesh2.Refiner.CheckVertexSourcesForTests;
            QualityMesh2.Refiner.CheckTagsForTests = true;
            QualityMesh2.Refiner.CheckVertexSourcesForTests = true;
            try {
                var report = Judge(input, out var output);
                Assert.Equal(Mesh2Status.Success, output.Status);
                Assert.True(output.Triangles.Length > 0);
                Assert.True(report.Ok, report.ToString());
            } finally {
                QualityMesh2.Refiner.CheckTagsForTests = prevTags;
                QualityMesh2.Refiner.CheckVertexSourcesForTests = prevVertSrc;
            }
        }

        [Theory]
        [InlineData(1)] // cached >= 1 (single-source vertex) -> gains rerouted segment's source
        [InlineData(2)] // cached -2 (multi-source vertex) -> gains rerouted segment's source
        public void VertexSourceCache_GridReroutesWithDefaultRules_ValidatesEveryCacheHit(int initialSourceCount)
        {
            // Under 100% default production rules (KeepChainsApart = true, KeepPinchFree = true, default 2-pixel floor,
            // no rule/floor overrides), ValidGridSplit allows routing a split through an input vertex (v < firstSteiner)
            // whose pixel holds the target point:
            //   - S_parent = (11, 25) -> (16, 10 - 2^-48) splits twice in FIFO order down to (14, 16) -> (15, 13),
            //     whose exact line passes strictly below pixel (15, 15) = [14.5, 15.5)^2 while double rounding maps
            //     target to (14.5, 14.5) -> pixel (15, 15).
            //   - Locked B1 = (13, 17) -> (14, 13) blocks (14, 15); v = (15, 15) encroaches (14, 16) -> (15, 13), so
            //     GridSplitPoint deterministically reroutes onto v = (15, 15).
            //   - Before S_parent finishes its two FIFO splits, an acute wedge meeting S0 (56.3 deg for single; 23.2 deg
            //     for multi) gets split by an encroacher so ApexExempt -> VertexHasSource(v, ...) populates
            //     vertSrcState[v] with >= 1 (single) or -2 (multi) BEFORE the reroute.
            //   - After the reroute, the above-floor skinny triangle ((15, 15), (18, 14), (38, 13)) triggers
            //     BadByAngle -> SpansSmallAngle -> EnsureVertSrc(v): dropping InvalidateVertexSources fails
            //     VerifyVertSrcCache on both single and multi states under default rules.
            double by = 10.0 - ExactPoint3.ScaleB(1.0, -48);
            var input = initialSourceCount == 1
                ? new Mesh2Input {
                    X = new[] { 0.0, 44.0, 44.0, 0.0, 15.0, 11.0, 16.0, 19.0, 14.0, 16.0, 13.0, 14.0, 18.0, 18.0, 38.0 },
                    Y = new[] { 0.0, 0.0, 44.0, 44.0, 15.0, 25.0, by, 21.0, 21.0, 22.0, 17.0, 13.0, 14.0, 10.0, 13.0 }
                }
                : new Mesh2Input {
                    X = new[] { 0.0, 44.0, 44.0, 0.0, 15.0, 11.0, 16.0, 15.0, 18.0, 14.0, 13.0, 14.0, 18.0, 18.0, 38.0 },
                    Y = new[] { 0.0, 0.0, 44.0, 44.0, 15.0, 25.0, by, 22.0, 22.0, 19.0, 17.0, 13.0, 14.0, 10.0, 13.0 }
                };
            input.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false, 1));
            input.Segments.Add(new SegmentInput(5, 6, 0));                     // S_parent -> reroutes onto v = (15, 15)
            input.Segments.Add(new SegmentInput(4, 7, 0));                     // S0 incident to v
            input.Segments.Add(initialSourceCount == 1
                ? new SegmentInput(8, 7, 0)                                    // S2 meets S0 at (19, 21) (56.3 deg < 60 deg)
                : new SegmentInput(4, 8, 0));                                  // S2 meets S0 at v (23.2 deg < 60 deg)
            input.Segments.Add(new SegmentInput(10, 11, 0) { Locked = true }); // B1 blocks (14, 15)
            input.Segments.Add(new SegmentInput(12, 13, 0) { Locked = true }); // preserves skinny triangle
            input.Segments.Add(new SegmentInput(12, 14, 0) { Locked = true }); // preserves skinny triangle
            input.SnapTolerance = 1.0;
            input.MinAngleDeg = 30;
            input.Conforming = true;
            input.SteinerLimit = 20000;

            bool prevVertSrc = QualityMesh2.Refiner.CheckVertexSourcesForTests;
            bool prevTags = QualityMesh2.Refiner.CheckTagsForTests;
            long prevReroutes = QualityMesh2.Refiner.ReroutesForTests;
            QualityMesh2.Refiner.CheckVertexSourcesForTests = true;
            QualityMesh2.Refiner.CheckTagsForTests = true;
            try {
                var output = new QualityMesh2Candidate().Run(input);
                Assert.Equal(Mesh2Status.Success, output.Status);
                Assert.True(output.Triangles.Length > 0);
                Assert.True(QualityMesh2.Refiner.ReroutesForTests > prevReroutes,
                    $"Expected default-rules grid reroute onto vertex (15, 15) for initialSourceCount={initialSourceCount}");
                var report = Oracle.Check(input, output, new OracleExpect { Milestone = Milestone.M3 });
                Assert.True(report.Ok, $"initialSourceCount={initialSourceCount}: {report}");
            } finally {
                QualityMesh2.Refiner.CheckVertexSourcesForTests = prevVertSrc;
                QualityMesh2.Refiner.CheckTagsForTests = prevTags;
            }
        }

        [Fact]
        public void VertexSourceCache_GridRerouteOntoFreeSteinerVertex_ValidatesEmptyCacheState()
        {
            // Covers the third stale cache state (-1 / empty -> 1 source) under default topology rules
            // (KeepChainsApart = true, KeepPinchFree = true):
            //   - In sweep 1, S = (14.1, 16.0) -> (15.1, 13.0) is blocked on all envelope pixels (by locked B1, B_1414,
            //     B2, and unlocked U crossing (15, 15)) and marked unsplittable.
            //   - U then splits at (16, 15), freeing pixel (15, 15); the SizeFunction splits ((14, 16), (15, 13), (17, 15))
            //     and inserts free Steiner vertex v = (15, 15) (0 incident constraints, state -1).
            //   - In sweep 2, Encroached(S) -> ApexExempt(S, v) caches vertSrcState[v] = -1 right before SplitSegment(S)
            //     reroutes S onto v = (15, 15).
            //   - FloorPixelsForBenchmarks = 0 is set solely so BadByAngle queries EnsureVertSrc(v) on the 1-pixel
            //     post-reroute triangle ((14, 16), (15, 15), (16, 15)); dropping InvalidateVertexSources fails
            //     VerifyVertSrcCache with "cached empty (-1), actual count 1".
            var input = new ConstrainedMesh2Input();
            var pts = new[] {
                new Vector2d(0, 0), new Vector2d(36, 0), new Vector2d(36, 36), new Vector2d(0, 36),
                new Vector2d(14.1, 16.0), new Vector2d(15.1, 13.0),
                new Vector2d(12, 15),
                new Vector2d(13, 17), new Vector2d(14, 13), new Vector2d(19, 19),
                new Vector2d(15.0, 13.0), new Vector2d(16.45, 18.0),
                new Vector2d(17, 15)
            };
            foreach (var p in pts) input.Points.Add(p);
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            input.Segments.Add(new Mesh2Segment(4, 5, 2));                     // S
            input.Segments.Add(new Mesh2Segment(6, 5, 4, locked: true));       // B_1414
            input.Segments.Add(new Mesh2Segment(7, 8, 5, locked: true));       // B1
            input.Segments.Add(new Mesh2Segment(5, 9, 6, locked: true));       // B2
            input.Segments.Add(new Mesh2Segment(10, 11, 3));                   // U

            bool prevVertSrc = QualityMesh2.Refiner.CheckVertexSourcesForTests;
            bool prevTags = QualityMesh2.Refiner.CheckTagsForTests;
            double? prevFloor = QualityMesh2.Refiner.FloorPixelsForBenchmarks;
            long prevReroutes = QualityMesh2.Refiner.ReroutesForTests;
            QualityMesh2.Refiner.CheckVertexSourcesForTests = true;
            QualityMesh2.Refiner.CheckTagsForTests = true;
            QualityMesh2.Refiner.FloorPixelsForBenchmarks = 0.0;
            try {
                var res = new QualityMesh2 {
                    SnapTolerance = 1.0,
                    MinAngle = 30,
                    Conforming = true,
                    SizeFunction = (x, y) => (x >= 12.5 && x <= 17.0 && y >= 13.5 && y <= 16.0) ? 2.5 : 1000.0,
                    SteinerLimit = 10000
                }.Compute(input);
                Assert.Equal(Triangulation2Status.Success, res.Status);
                AssertMeshValid(res.Mesh);
                Assert.True(QualityMesh2.Refiner.ReroutesForTests > prevReroutes,
                    "Expected grid reroute onto free Steiner vertex (15, 15).");
            } finally {
                QualityMesh2.Refiner.CheckVertexSourcesForTests = prevVertSrc;
                QualityMesh2.Refiner.CheckTagsForTests = prevTags;
                QualityMesh2.Refiner.FloorPixelsForBenchmarks = prevFloor;
            }
        }

        [Fact]
        public void LensDeletionZeroAlloc_DeletesFreeVerticesAndPassesBruteForceCheck()
        {
            // Lenses (and DeleteFreeInCircle) are enabled for constrained Delaunay when sin^2(MinAngle) <= 3/16
            // (MinAngle <= 25.65 deg). Use MinAngle = 25 deg on a box with internal segments so free Steiner vertices
            // fall inside subsegment diametral circles and get deleted, verified against brute-force CheckDeletionForTests.
            var input = new Mesh2Input {
                X = new[] {
                    0.0, 10.0, 10.0, 0.0,
                    1.0, 9.0, 1.0, 9.0,
                    2.0, 8.0, 5.0, 5.0,
                    3.2, 6.8, 4.5, 5.5
                },
                Y = new[] {
                    0.0, 0.0, 10.0, 10.0,
                    2.0, 2.4, 7.6, 8.0,
                    4.8, 5.2, 1.0, 9.0,
                    3.5, 3.6, 6.4, 6.5
                }
            };
            input.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false, 1));
            input.Segments.Add(new SegmentInput(4, 5, 2));
            input.Segments.Add(new SegmentInput(6, 7, 3));
            input.Segments.Add(new SegmentInput(8, 9, 4));
            input.Segments.Add(new SegmentInput(10, 11, 5));
            input.MinAngleDeg = 25;
            input.MaxArea = 0.25;
            input.ConstrainedQuality = true;
            input.SteinerLimit = 30000;

            bool prevDel = QualityMesh2.Refiner.CheckDeletionForTests;
            bool prevTags = QualityMesh2.Refiner.CheckTagsForTests;
            bool prevVertSrc = QualityMesh2.Refiner.CheckVertexSourcesForTests;
            long delBefore = QualityMesh2.Refiner.DeletedForTests;
            QualityMesh2.Refiner.CheckDeletionForTests = true;
            QualityMesh2.Refiner.CheckTagsForTests = true;
            QualityMesh2.Refiner.CheckVertexSourcesForTests = true;
            try {
                var report = Judge(input, out var output);
                Assert.Equal(Mesh2Status.Success, output.Status);
                Assert.True(output.Triangles.Length > 0);
                Assert.True(report.Ok, report.ToString());
                Assert.True(QualityMesh2.Refiner.DeletedForTests > delBefore,
                    "Expected DeleteFreeInCircle to delete at least one free Steiner vertex with lenses enabled.");
            } finally {
                QualityMesh2.Refiner.CheckDeletionForTests = prevDel;
                QualityMesh2.Refiner.CheckTagsForTests = prevTags;
                QualityMesh2.Refiner.CheckVertexSourcesForTests = prevVertSrc;
            }
        }

        [Theory]
        [InlineData(1.0 / 32.0)]
        [InlineData(0.05)]   // non-dyadic binary snap grid
        public void SnappedGrid_CrowdedChannelsHolesAndSmoothing_PassesOracleAndTagChecks(double snap)
        {
            var input = new Mesh2Input {
                X = new[] {
                    0.0, 10.0, 10.0, 0.0,
                    2.0, 4.0, 3.0,
                    6.0, 8.5, 8.5, 6.0,
                    1.0, 9.0, 1.0, 9.0
                },
                Y = new[] {
                    0.0, 0.0, 10.0, 10.0,
                    2.0, 2.0, 3.2,
                    5.5, 5.5, 7.5, 7.5,
                    4.1, 4.35, 4.55, 4.8
                }
            };
            input.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false, 1));
            input.Rings.Add(new RingInput(new[] { 4, 5, 6 }, true, 2)); // small hole
            input.Regions.Add(new RegionInput { Ring = new[] { 7, 8, 9, 10 }, Label = 5, MaxArea = 0.2 });
            // two closely spaced parallel constraints forming a narrow channel
            input.Segments.Add(new SegmentInput(11, 12, 3));
            input.Segments.Add(new SegmentInput(13, 14, 4));
            input.MinAngleDeg = 28;
            input.SmoothingPasses = 3;
            input.ConstrainedQuality = true;
            input.SnapTolerance = snap;
            input.SteinerLimit = 30000;

            bool prevTags = QualityMesh2.Refiner.CheckTagsForTests;
            bool prevVertSrc = QualityMesh2.Refiner.CheckVertexSourcesForTests;
            QualityMesh2.Refiner.CheckTagsForTests = true;
            QualityMesh2.Refiner.CheckVertexSourcesForTests = true;
            try {
                var report = Judge(input, out var output);
                Assert.Equal(Mesh2Status.Success, output.Status);
                Assert.True(output.Triangles.Length > 0);
                Assert.True(report.Ok, $"snap {snap}: {report}");
            } finally {
                QualityMesh2.Refiner.CheckTagsForTests = prevTags;
                QualityMesh2.Refiner.CheckVertexSourcesForTests = prevVertSrc;
            }
        }

        [Fact]
        public void DecimalGrid_CrowdedChannelsAndSmoothing_ValidAndOnDecimalGrid()
        {
            var input = new ConstrainedMesh2Input();
            double[] xy = {
                0.0, 0.0, 10.0, 0.0, 10.0, 10.0, 0.0, 10.0,
                2.0, 2.0, 4.0, 2.0, 3.0, 3.2,
                1.0, 4.11, 9.0, 4.37, 1.0, 4.56, 9.0, 4.82
            };
            for (int i = 0; i < xy.Length; i += 2) input.Points.Add(new Vector2d(xy[i], xy[i + 1]));
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            input.Rings.Add(new Mesh2Ring(new[] { 4, 5, 6 }, true, 2));
            input.Segments.Add(new Mesh2Segment(7, 8, 3));
            input.Segments.Add(new Mesh2Segment(9, 10, 4));

            var res = new QualityMesh2 {
                MinAngle = 28,
                OutputDecimalPlaces = 2,
                SmoothingPasses = 3,
                SteinerLimit = 30000
            }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            AssertMeshValid(res.Mesh);
            foreach (var v in res.Mesh.Vertices) {
                Assert.Equal(Math.Round(v.x, 2), v.x, 12);
                Assert.Equal(Math.Round(v.y, 2), v.y, 12);
            }
        }

        [Fact]
        public void SizeBounds_RegionMaxAreaTriangleAreasAndNullRegion_AllChecked()
        {
            var pts = new[] {
                new Vector2d(0, 0), new Vector2d(6, 0), new Vector2d(6, 6), new Vector2d(0, 6),
                new Vector2d(2, 2), new Vector2d(4, 2), new Vector2d(3, 4)
            };
            var input = new ConstrainedMesh2Input();
            foreach (var p in pts) input.Points.Add(p);
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            input.Regions.Add(Mesh2Region.ByRing(new[] { 4, 5, 6 }, 2));

            // 1. No size bound (hasSizeBound == false)
            var r1 = new QualityMesh2 { MinAngle = 28, SteinerLimit = 20000 }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, r1.Status);
            AssertMeshValid(r1.Mesh);

            // 2. Global MaxArea (hasSizeBound == true)
            var r2 = new QualityMesh2 { MinAngle = 28, MaxArea = 0.2, SteinerLimit = 20000 }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, r2.Status);
            AssertMeshValid(r2.Mesh);
            AssertMaxTriangleArea(r2.Mesh, 0.2);

            // 3. SizeFunction (hasSizeBound == true)
            var r3 = new QualityMesh2 { MinAngle = 28, SizeFunction = (x, y) => 0.5 + 0.1 * x, SteinerLimit = 20000 }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, r3.Status);
            AssertMeshValid(r3.Mesh);
            Assert.True(r3.Mesh.TriangleCount > r1.Mesh.TriangleCount);

            // 4. Region-only MaxArea (hasSizeBound == true solely via HasRegionArea())
            var inputRegion = new ConstrainedMesh2Input();
            foreach (var p in pts) inputRegion.Points.Add(p);
            inputRegion.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            inputRegion.Regions.Add(Mesh2Region.ByRing(new[] { 4, 5, 6 }, 2, maxArea: 0.1));
            var r4 = new QualityMesh2 { MinAngle = 28, SteinerLimit = 20000 }.Compute(inputRegion);
            Assert.Equal(Triangulation2Status.Success, r4.Status);
            AssertMeshValid(r4.Mesh);
            AssertMaxTriangleArea(r4.Mesh, 0.1, onlyLabel: 2);

            // 5. Per-triangle Refine-again target areas (hasSizeBound == true solely via triangleAreas != null)
            var targets = new double?[r1.Mesh.TriangleCount];
            for (int t = 0; t < targets.Length; ++t) if (r1.Mesh.TriangleLabels[t] == 2) targets[t] = 0.08;
            var r5 = new QualityMesh2 { MinAngle = 28, SteinerLimit = 20000 }.Refine(r1.Mesh, targets);
            Assert.Equal(Triangulation2Status.Success, r5.Status);
            AssertMeshValid(r5.Mesh);
            AssertMaxTriangleArea(r5.Mesh, 0.08, onlyLabel: 2);

            // 6. Null region entry must throw ArgumentException (not NullReferenceException)
            var badInput = new ConstrainedMesh2Input();
            foreach (var p in pts) badInput.Points.Add(p);
            badInput.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            badInput.Regions.Add(null);
            Assert.Throws<ArgumentException>(() => new QualityMesh2 { MinAngle = 28 }.Compute(badInput));
            Assert.Throws<ArgumentException>(() => new QualityMesh2 { MinAngle = 28, SnapTolerance = 0.05 }.Compute(badInput));
        }

        [Fact]
        public void CollectZeroAlloc_SmallHoleAndRegionConforming_PreservesTagsAndPassesOracle()
        {
            var input = new Mesh2Input {
                X = new[] {
                    0.0, 10.0, 10.0, 0.0,
                    4.0, 6.0, 5.0,
                    1.0, 3.0, 2.0,
                    5.0, 5.0
                },
                Y = new[] {
                    0.0, 0.0, 10.0, 10.0,
                    5.0, 5.0, 5.25,
                    1.0, 1.0, 2.5,
                    4.85, 5.4
                }
            };
            input.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false, 1));
            input.Rings.Add(new RingInput(new[] { 4, 5, 6 }, true, 2));
            input.Regions.Add(new RegionInput { Ring = new[] { 7, 8, 9 }, Label = 7, MaxArea = 0.15 });
            input.Conforming = true;
            input.MinAngleDeg = 25;
            input.SteinerLimit = 20000;

            bool prevTags = QualityMesh2.Refiner.CheckTagsForTests;
            QualityMesh2.Refiner.CheckTagsForTests = true;
            try {
                var report = Judge(input, out var output);
                Assert.Equal(Mesh2Status.Success, output.Status);
                Assert.True(report.Ok, report.ToString());
                Assert.Contains(7, output.TriangleLabels);
            } finally {
                QualityMesh2.Refiner.CheckTagsForTests = prevTags;
            }
        }

        public static IEnumerable<object[]> Similarities() => Similarity.All2D().Select(s => new object[] { s.Name });

        [Theory]
        [MemberData(nameof(Similarities))]
        public void CombinedFeatures_ValidUnderEverySimilarity2D(string name)
        {
            var s = Similarity.ByName(name);
            var input = WedgeBox(45.0, 1.0);
            for (int i = 0; i < input.Count; ++i) {
                var q = s.Apply(new Vector3d(input.X[i], input.Y[i], 0));
                input.X[i] = q.x;
                input.Y[i] = q.y;
            }
            var report = Judge(input, out var output);
            Assert.Equal(Mesh2Status.Success, output.Status);
            Assert.True(report.Ok, name + ": " + report);
        }

        [Fact]
        public void InstanceReuse_DistinctInputsAandB_MatchesFreshInstanceBitForBit()
        {
            // Input A: snapped grid, locked segment, hole, MaxArea
            var inputA = new ConstrainedMesh2Input();
            inputA.Points.Add(new Vector2d(0, 0));
            inputA.Points.Add(new Vector2d(10, 0));
            inputA.Points.Add(new Vector2d(10, 10));
            inputA.Points.Add(new Vector2d(0, 10));
            inputA.Points.Add(new Vector2d(3, 3));
            inputA.Points.Add(new Vector2d(5, 3));
            inputA.Points.Add(new Vector2d(4, 5));
            inputA.Points.Add(new Vector2d(1, 8));
            inputA.Points.Add(new Vector2d(9, 8));
            inputA.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            inputA.Rings.Add(new Mesh2Ring(new[] { 4, 5, 6 }, true, 2));
            inputA.Segments.Add(new Mesh2Segment(7, 8, 3, locked: true));

            // Input B: distinct non-snapped wedge + region with different options
            var inputB = new ConstrainedMesh2Input();
            inputB.Points.Add(new Vector2d(-2, -1));
            inputB.Points.Add(new Vector2d(8, -1));
            inputB.Points.Add(new Vector2d(8, 7));
            inputB.Points.Add(new Vector2d(-2, 7));
            inputB.Points.Add(new Vector2d(0, 0));
            inputB.Points.Add(new Vector2d(5, 0));
            inputB.Points.Add(new Vector2d(4.5, 2.2));
            inputB.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            inputB.Segments.Add(new Mesh2Segment(4, 5, 4));
            inputB.Segments.Add(new Mesh2Segment(4, 6, 5));

            var reused = new QualityMesh2 { MinAngle = 28, MaxArea = 0.5, SnapTolerance = 1.0 / 32.0, SteinerLimit = 20000 };
            var resA = reused.Compute(inputA);
            Assert.Equal(Triangulation2Status.Success, resA.Status);
            AssertMeshValid(resA.Mesh);

            // Reconfigure the same QualityMesh2 instance for Input B
            reused.MinAngle = 30;
            reused.MaxArea = null;
            reused.SnapTolerance = 0.0;
            var resBReused = reused.Compute(inputB);

            var fresh = new QualityMesh2 { MinAngle = 30, MaxArea = null, SnapTolerance = 0.0, SteinerLimit = 20000 };
            var resBFresh = fresh.Compute(inputB);

            Assert.Equal(Triangulation2Status.Success, resBReused.Status);
            Assert.Equal(Triangulation2Status.Success, resBFresh.Status);
            AssertMeshValid(resBFresh.Mesh);
            AssertMeshesBitIdentical(resBFresh.Mesh, resBReused.Mesh);
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(1.0 / 32.0)]
        public void ParallelDeterminism_BitIdenticalAcrossThreads(double snap)
        {
            var input = new ConstrainedMesh2Input();
            var rnd = new Random(42);
            int side = 8;
            for (int i = 0; i <= side; ++i)
                for (int j = 0; j <= side; ++j) {
                    bool edge = i == 0 || j == 0 || i == side || j == side;
                    input.Points.Add(new Vector2d(i + (edge ? 0 : (rnd.NextDouble() - 0.5) * 0.4), j + (edge ? 0 : (rnd.NextDouble() - 0.5) * 0.4)));
                }
            for (int i = 0; i < side; ++i)
                for (int j = 0; j < side; ++j) {
                    int a = i * (side + 1) + j;
                    input.Rings.Add(new Mesh2Ring(new[] { a, a + side + 1, a + side + 2, a + 1 }, false, i * side + j));
                }

            var results = new ConstrainedTriangulation2Result[8];
            Parallel.For(0, results.Length, idx => {
                results[idx] = new QualityMesh2 { MinAngle = 30, SnapTolerance = snap, SteinerLimit = 50000 }.Compute(input);
            });

            Assert.Equal(Triangulation2Status.Success, results[0].Status);
            AssertMeshValid(results[0].Mesh);
            for (int i = 1; i < results.Length; ++i) {
                Assert.Equal(Triangulation2Status.Success, results[i].Status);
                AssertMeshesBitIdentical(results[0].Mesh, results[i].Mesh);
            }
        }

        static void AssertMaxTriangleArea(ConstrainedMesh2 mesh, double maxArea, int? onlyLabel = null)
        {
            int checkedCount = 0;
            for (int t = 0; t < mesh.Triangles.Count; ++t) {
                if (onlyLabel != null && mesh.TriangleLabels[t] != onlyLabel.Value) continue;
                var tri = mesh.Triangles[t];
                var a = mesh.Vertices[tri.a];
                var b = mesh.Vertices[tri.b];
                var c = mesh.Vertices[tri.c];
                double area = 0.5 * ((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
                Assert.True(area <= maxArea * (1.0 + 1e-9), $"triangle {t} area {area} > {maxArea}");
                ++checkedCount;
            }
            Assert.True(checkedCount > 0, "Expected at least one triangle matching the area bound filter.");
        }

        static void AssertMeshValid(ConstrainedMesh2 mesh)
        {
            Assert.NotNull(mesh);
            Assert.True(mesh.TriangleCount > 0);
            for (int i = 0; i < mesh.Vertices.Count; ++i) {
                var p = mesh.Vertices[i];
                Assert.False(double.IsNaN(p.x) || double.IsInfinity(p.x) || double.IsNaN(p.y) || double.IsInfinity(p.y));
            }
            for (int t = 0; t < mesh.Triangles.Count; ++t) {
                var tri = mesh.Triangles[t];
                Assert.True(ExactPredicates.Orient2d(mesh.Vertices[tri.a], mesh.Vertices[tri.b], mesh.Vertices[tri.c]) > 0, $"non-CCW triangle {t}");
            }
            var dm = mesh.ToDMesh3();
            Assert.True(dm.CheckValidity(eFailMode: FailMode.ReturnOnly));
        }

        static void AssertMeshesBitIdentical(ConstrainedMesh2 expected, ConstrainedMesh2 actual)
        {
            Assert.Equal(expected.Vertices.Count, actual.Vertices.Count);
            Assert.Equal(expected.TriangleCount, actual.TriangleCount);
            Assert.Equal(expected.Subsegments.Count, actual.Subsegments.Count);
            for (int i = 0; i < expected.Vertices.Count; ++i) {
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected.Vertices[i].x), BitConverter.DoubleToInt64Bits(actual.Vertices[i].x));
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected.Vertices[i].y), BitConverter.DoubleToInt64Bits(actual.Vertices[i].y));
            }
            for (int i = 0; i < expected.Triangles.Count; ++i)
                Assert.Equal(expected.Triangles[i], actual.Triangles[i]);
            for (int i = 0; i < expected.TriangleLabels.Count; ++i)
                Assert.Equal(expected.TriangleLabels[i], actual.TriangleLabels[i]);
            for (int i = 0; i < expected.Subsegments.Count; ++i) {
                Assert.Equal(expected.Subsegments[i].A, actual.Subsegments[i].A);
                Assert.Equal(expected.Subsegments[i].B, actual.Subsegments[i].B);
                Assert.Equal(expected.Subsegments[i].Markers, actual.Subsegments[i].Markers);
            }
        }
    }
}
