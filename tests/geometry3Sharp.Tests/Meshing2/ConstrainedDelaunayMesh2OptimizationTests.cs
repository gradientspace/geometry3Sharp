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
    /// Regression, invariance, and edge-case tests for the allocation and lookup optimizations in
    /// <see cref="ConstrainedDelaunayMesh2"/> and <see cref="DelaunayKernel2"/> (intrusive MergeNearPoints lists,
    /// SingleSource Piece fast path, RingParity singleton/solo-ring/multiplicity paths, CoverSubsegment fast paths and
    /// perpendicular filter, and zero-allocation Star enumeration).
    /// </summary>
    public class ConstrainedDelaunayMesh2OptimizationTests
    {
        static OracleReport Judge(Mesh2Input input, out Mesh2Output output)
        {
            output = new ConstrainedDelaunayMesh2Candidate().Run(input);
            return Oracle.Check(input, output, new OracleExpect { Milestone = Milestone.M2 });
        }

        // Guide claim: meshing-2d-and-tet#delaunay
        [Fact]
        public void MergeNearPoints_PreservesAscendingIndexOrder_IncludingIndexZero_AndDuplicateOfMerged()
        {
            // Square [0, 1]^2 so magnitude = 1, automatic tolerance = 2^-41, MergeNearPoints cell = 2 * tol.
            // Index 0 = (0, 0) tests ht == 0L (head = 0, tail = 0) and tail-appending onto cell 0.
            // Place P0 = (0.5, 0.5), P1 = (0.5 + 1.5*tol, 0.5) (> tol from P0, same cell),
            // P2 = (0.5 + 0.75*tol, 0.5) (within tol of BOTH P0 and P1), and P3 = P2 (exact duplicate of merged P2).
            // Ascending index order must merge P2 (and therefore P3) into P0, not P1; similarly near-origin points merge into index 0.
            double tol = ConstrainedDelaunayMesh2.AutoToleranceFactor;
            var input = new ConstrainedMesh2Input {
                Points = {
                    new Vector2d(0, 0),                    // 0
                    new Vector2d(1, 0),                    // 1
                    new Vector2d(1, 1),                    // 2
                    new Vector2d(0, 1),                    // 3
                    new Vector2d(0.5, 0.5),                // 4 (P0)
                    new Vector2d(0.5 + 1.5 * tol, 0.5),    // 5 (P1: same cell as P0, > tol away)
                    new Vector2d(0.5 + 0.75 * tol, 0.5),   // 6 (P2: within tol of P0 and P1 -> must merge into 4)
                    new Vector2d(0.5 + 0.75 * tol, 0.5),   // 7 (P3: exact duplicate of P2 -> must map to 4)
                    new Vector2d(1.5 * tol, 0),            // 8 (same cell as index 0, > tol away -> appended to cell 0)
                    new Vector2d(0.75 * tol, 0)            // 9 (within tol of index 0 and index 8 -> must merge into 0)
                }
            };
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            var res = new ConstrainedDelaunayMesh2().Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            var m = res.Mesh;
            Assert.NotNull(m);
            Assert.True(m.TriangleCount > 0);
            Assert.Equal(0, m.InputToVertex[0]);
            Assert.Equal(8, m.InputToVertex[8]);
            Assert.Equal(0, m.InputToVertex[9]);   // merged into index 0 (ht == 0L head), not index 8
            Assert.Equal(4, m.InputToVertex[4]);
            Assert.Equal(5, m.InputToVertex[5]);
            Assert.Equal(4, m.InputToVertex[6]);   // merged into earlier P0 (index 4), not P1 (index 5)
            Assert.Equal(4, m.InputToVertex[7]);   // exact duplicate of merged point maps to P0 too (#863)
        }

        [Fact]
        public void RingParity_CoversNoRings_Parcels_Multiplicity_SoloRing_NestedAndRegionRings()
        {
            // 1. No rings at all (segments-only domain: fast path in RingParity)
            {
                var noRings = new Mesh2Input {
                    X = new double[] { 0, 10, 10, 0, 2, 8 },
                    Y = new double[] { 0, 0, 10, 10, 5, 5 }
                };
                noRings.Segments.Add(new SegmentInput(4, 5, 0));
                var r = Judge(noRings, out var o);
                Assert.True(r.Ok, r.ToString());
                Assert.True(o.Triangles.Length > 0);
            }

            // 2. Parcel grid with shared borders (2-source toggle cancellation + soloRing fast path + multi-marker Covering)
            {
                const int side = 5;
                var xs = new List<double>();
                var ys = new List<double>();
                for (int j = 0; j <= side; ++j)
                    for (int i = 0; i <= side; ++i) { xs.Add(i * 10.0); ys.Add(j * 10.0); }
                var parcels = new Mesh2Input { X = xs.ToArray(), Y = ys.ToArray() };
                for (int j = 0; j < side; ++j)
                    for (int i = 0; i < side; ++i) {
                        int a = j * (side + 1) + i;
                        parcels.Rings.Add(new RingInput(new[] { a, a + 1, a + side + 2, a + side + 1 }, false, 100 + j * side + i));
                    }
                var r = Judge(parcels, out var o);
                Assert.True(r.Ok, r.ToString());
                Assert.Equal(2 * side * side, o.Triangles.Length);
                var direct = new ConstrainedDelaunayMesh2().Compute(ConstrainedDelaunayMesh2Candidate.Convert(parcels)).Mesh;
                // Every interior shared border must carry both adjacent parcels' markers (Marker == 0, 2 markers)
                int sharedBorders = direct.Subsegments.Count(s => s.Markers.Length == 2 && s.Marker == 0);
                Assert.Equal(2 * side * (side - 1), sharedBorders);
            }

            // 3. Same-ring multiplicity-2 cancellation (sc == 2 && r0 == r1 via a backtracking slit edge)
            {
                // Square [0,10]^2 with an inward slit (5,0) -> (5,5) -> (5,0) traversed twice by ring 0:
                // parity cancels across the slit so both sides remain inside the domain.
                var slit = new ConstrainedMesh2Input {
                    Points = {
                        new Vector2d(0, 0), new Vector2d(5, 0), new Vector2d(5, 5),
                        new Vector2d(10, 0), new Vector2d(10, 10), new Vector2d(0, 10)
                    }
                };
                slit.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 1, 3, 4, 5 }, false, 1));
                var res = new ConstrainedDelaunayMesh2().Compute(slit);
                Assert.Equal(Triangulation2Status.Success, res.Status);
                var m = res.Mesh;
                Assert.True(m.TryLocate(new Vector2d(2, 2), out _));
                Assert.True(m.TryLocate(new Vector2d(8, 2), out _));
                double area = m.Triangles.Sum(t => 0.5 * ((m.Vertices[t.b].x - m.Vertices[t.a].x) * (m.Vertices[t.c].y - m.Vertices[t.a].y)
                    - (m.Vertices[t.b].y - m.Vertices[t.a].y) * (m.Vertices[t.c].x - m.Vertices[t.a].x)));
                Assert.Equal(100.0, area, 12);
            }

            // 4. sc >= 3 coincident ring edges (with both odd and even multiplicities in scratch/oddBuf) + nested hole/island + soloRing + region ring
            {
                var input = new ConstrainedMesh2Input {
                    Points = {
                        new Vector2d(0, 0), new Vector2d(5, 0), new Vector2d(10, 0), new Vector2d(10, 10), new Vector2d(0, 10),   // 0..4
                        new Vector2d(0, 5), new Vector2d(5, 5), new Vector2d(10, 5),                                               // 5..7
                        new Vector2d(1, 6), new Vector2d(9, 6), new Vector2d(9, 9), new Vector2d(1, 9),                            // 8..11 (hole)
                        new Vector2d(3, 7), new Vector2d(7, 7), new Vector2d(7, 8), new Vector2d(3, 8),                            // 12..15 (island)
                        new Vector2d(7, 0), new Vector2d(13, 0), new Vector2d(13, 10), new Vector2d(7, 10)                         // 16..19 (overlapping solo+multi ring)
                    }
                };
                // Ring 0 (outer [0,10]^2) traverses (0,0)-(5,0) once; Ring 1 (outer [0,10]x[0,5]) traverses (0,0)-(5,0) once;
                // Ring 2 (hole [0,5]x[0,5]) traverses (0,0)-(5,0) once; Region 0 (ring [0,10]x[0,5], label 42) traverses (0,0)-(5,0) once -> sc == 4 on (0,0)-(5,0)!
                // Also add a second slit-doubled traversal on (5,0)-(10,0) in Ring 1 (via 1->2->1->2) -> sc >= 4 with even/odd cancellation!
                input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3, 4 }, false, 1));
                input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 1, 2, 7, 5 }, false, 2));
                input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 6, 5 }, true, 3));
                input.Rings.Add(new Mesh2Ring(new[] { 8, 9, 10, 11 }, true, 4));
                input.Rings.Add(new Mesh2Ring(new[] { 12, 13, 14, 15 }, false, 5));
                input.Rings.Add(new Mesh2Ring(new[] { 16, 17, 18, 19 }, false, 6));
                input.Regions.Add(Mesh2Region.ByRing(new[] { 0, 1, 2, 7, 5 }, 42));

                var res = new ConstrainedDelaunayMesh2().Compute(input);
                Assert.Equal(Triangulation2Status.Success, res.Status);
                var m = res.Mesh;
                Assert.True(m.TriangleCount > 0);
                Assert.False(m.TryLocate(new Vector2d(2.5, 2.5), out _));   // removed by Ring 2 (hole [0,5]x[0,5])
                Assert.True(m.TryLocate(new Vector2d(6, 2.5), out int regTri));
                Assert.Equal(42, m.TriangleLabels[regTri]);                 // inside Region 0
                Assert.False(m.TryLocate(new Vector2d(2, 7.5), out _));     // lake (Ring 3)
                Assert.True(m.TryLocate(new Vector2d(5, 7.5), out _));      // island (Ring 4)
                Assert.True(m.TryLocate(new Vector2d(12, 5), out int rightTri));
                Assert.Equal(0, m.TriangleLabels[rightTri]);                // outside Region 0, inside Ring 5 solo part
                for (int i = 0; i < m.TriangleCount; ++i) {
                    var t = m.Triangles[i];
                    Assert.True(ExactPredicates.Orient2d(m.Vertices[t.a], m.Vertices[t.b], m.Vertices[t.c]) > 0);
                }
            }
        }

        [Fact]
        public void CoverSubsegment_PropagatesMarkersAndLocksWithinTube_AndSkipsOutsideTube()
        {
            double tol = ConstrainedDelaunayMesh2.AutoToleranceFactor;   // magnitude = 10 -> actualTol = 10 * 2^-41
            double tube = 2 * 10 * tol;                                   // 2 * actualTol

            // Case A: Uniform single marker (5) everywhere, one unlocked segment and one locked segment 0.75 * tube (= 1.5 * actualTol > actualTol) away.
            // MergeNearPoints keeps both segments distinct; even though markers are uniform, needLock must trigger CoverSubsegment and propagate Locked = true.
            {
                var input = new ConstrainedMesh2Input {
                    Points = {
                        new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 10), new Vector2d(0, 10),
                        new Vector2d(2, 5), new Vector2d(8, 5),
                        new Vector2d(2, 5 + 0.75 * tube), new Vector2d(8, 5 + 0.75 * tube)
                    }
                };
                input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 5));
                input.Segments.Add(new Mesh2Segment(4, 5, marker: 5, locked: false));
                input.Segments.Add(new Mesh2Segment(6, 7, marker: 5, locked: true));
                var res = new ConstrainedDelaunayMesh2().Compute(input);
                Assert.Equal(Triangulation2Status.Success, res.Status);
                var m = res.Mesh;
                // Endpoints 4 and 6 stayed distinct (not merged by MergeNearPoints)
                Assert.NotEqual(m.InputToVertex[4], m.InputToVertex[6]);
                var unlockedSeg = m.Subsegments.Where(s => m.Vertices[s.A].y == 5.0 && m.Vertices[s.B].y == 5.0).ToArray();
                Assert.NotEmpty(unlockedSeg);
                Assert.All(unlockedSeg, s => {
                    Assert.True(s.Locked);
                    Assert.Equal(5, s.Marker);
                    Assert.Equal(new[] { 5 }, s.Markers);
                });
            }

            // Case B: Three distinct non-merging segments spaced by 0.75 * tube (= 1.5 * actualTol > actualTol):
            // y = 5 (marker 30), y = 5 + 0.75 * tube (marker 7), y = 5 - 0.75 * tube (marker 15), plus y = 5 + 3.0 * tube (marker 99, locked).
            // All four segments remain distinct (not merged by MergeNearPoints), so CoverSubsegment itself must propagate [7, 15, 30]
            // onto y = 5, while y = 5 + 0.75 * tube sees only [7, 30] (1.5 * tube away from y = 5 - 0.75 * tube) and y = 5 + 3 * tube sees only [99].
            {
                double yTop = 5 + 0.75 * tube;
                double yBot = 5 - 0.75 * tube;
                double yFar = 5 + 3.0 * tube;
                var input = new ConstrainedMesh2Input {
                    Points = {
                        new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 10), new Vector2d(0, 10),
                        new Vector2d(2, 5), new Vector2d(8, 5),
                        new Vector2d(2, yTop), new Vector2d(8, yTop),
                        new Vector2d(2, yBot), new Vector2d(8, yBot),
                        new Vector2d(2, yFar), new Vector2d(8, yFar)
                    }
                };
                input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
                input.Segments.Add(new Mesh2Segment(4, 5, marker: 30, locked: false));
                input.Segments.Add(new Mesh2Segment(6, 7, marker: 7, locked: false));
                input.Segments.Add(new Mesh2Segment(8, 9, marker: 15, locked: false));
                input.Segments.Add(new Mesh2Segment(10, 11, marker: 99, locked: true));
                var res = new ConstrainedDelaunayMesh2().Compute(input);
                Assert.Equal(Triangulation2Status.Success, res.Status);
                var m = res.Mesh;
                Assert.NotEqual(m.InputToVertex[4], m.InputToVertex[6]);
                Assert.NotEqual(m.InputToVertex[4], m.InputToVertex[8]);
                var mid = m.Subsegments.Where(s => m.Vertices[s.A].y == 5.0 && m.Vertices[s.B].y == 5.0).ToArray();
                Assert.NotEmpty(mid);
                Assert.All(mid, s => {
                    Assert.Equal(new[] { 7, 15, 30 }, s.Markers);
                    Assert.Equal(0, s.Marker);
                    Assert.False(s.Locked);
                });
                var top = m.Subsegments.Where(s => m.Vertices[s.A].y == yTop && m.Vertices[s.B].y == yTop).ToArray();
                Assert.NotEmpty(top);
                Assert.All(top, s => {
                    Assert.Equal(new[] { 7, 30 }, s.Markers);
                    Assert.Equal(0, s.Marker);
                    Assert.False(s.Locked);
                });
                var far = m.Subsegments.Where(s => m.Vertices[s.A].y == yFar && m.Vertices[s.B].y == yFar).ToArray();
                Assert.NotEmpty(far);
                Assert.All(far, s => {
                    Assert.Equal(new[] { 99 }, s.Markers);
                    Assert.Equal(99, s.Marker);
                    Assert.True(s.Locked);
                });
            }
        }

        [Fact]
        public void CoverSubsegment_SourceAt99PercentTubeFarAlongLongSegment_PropagatesAndRejectsOutsideTube()
        {
            // Use non-power-of-two domain [0, 250]^2 (magnitude = 250 < 2^8 => scale = 2^-7 = 1/128, scaled extent 1.953):
            // 1. Long diagonal source S_long = (1, 1) -> (249, 249): scaled length = 248/128 * sqrt(2) ~= 2.74 > 2.02,
            //    scaled l2 ~= 7.51 > 4. At 0.99 * tube offset (near t in [0.90, 0.96]), cu^2 = 0.9801 * l2 * tube^2 ~= 7.36 * tube^2
            //    > perpFactor (4 * tube^2), so dropping '* l2' (limit = perpFactor) rejects T_longIn.
            // 2. Short horizontal source S_short = (20, 200) -> (30, 200): scaled l2 = (10/128)^2 ~= 0.0061 << 1,
            //    so replacing '* l2' with '* l2^3' (perpFactor * l2^3) rejects T_shortIn at 0.99 * tube.
            // 3. Opposite-side controls at 1.05 * tube must not inherit markers or locks.
            double tol = 250.0 * ConstrainedDelaunayMesh2.AutoToleranceFactor;
            double tube = 2.0 * tol;
            double invSqrt2 = Math.Sqrt(0.5);
            double nx = -invSqrt2, ny = invSqrt2;
            double lp0x = 224.2, lp0y = 224.2;  // t = 0.90 along (1, 1) -> (249, 249)
            double lp1x = 239.08, lp1y = 239.08; // t = 0.96 along (1, 1) -> (249, 249)
            var longInA = new Vector2d(lp0x + 0.99 * tube * nx, lp0y + 0.99 * tube * ny);
            var longInB = new Vector2d(lp1x + 0.99 * tube * nx, lp1y + 0.99 * tube * ny);
            var longOutA = new Vector2d(lp0x - 1.05 * tube * nx, lp0y - 1.05 * tube * ny);
            var longOutB = new Vector2d(lp1x - 1.05 * tube * nx, lp1y - 1.05 * tube * ny);

            var shortInA = new Vector2d(22.0, 200.0 + 0.99 * tube);
            var shortInB = new Vector2d(28.0, 200.0 + 0.99 * tube);
            var shortOutA = new Vector2d(22.0, 200.0 - 1.05 * tube);
            var shortOutB = new Vector2d(28.0, 200.0 - 1.05 * tube);

            var input = new ConstrainedMesh2Input {
                Points = {
                    new Vector2d(0, 0), new Vector2d(250, 0), new Vector2d(250, 250), new Vector2d(0, 250), // 0..3
                    new Vector2d(1, 1), new Vector2d(249, 249),                                             // 4..5 (S_long)
                    longInA, longInB,                                                                       // 6..7 (0.99 * tube)
                    longOutA, longOutB,                                                                     // 8..9 (1.05 * tube)
                    new Vector2d(20, 200), new Vector2d(30, 200),                                           // 10..11 (S_short)
                    shortInA, shortInB,                                                                     // 12..13 (0.99 * tube)
                    shortOutA, shortOutB                                                                    // 14..15 (1.05 * tube)
                }
            };
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            input.Segments.Add(new Mesh2Segment(4, 5, marker: 42, locked: true));
            input.Segments.Add(new Mesh2Segment(6, 7, marker: 7, locked: false));
            input.Segments.Add(new Mesh2Segment(8, 9, marker: 9, locked: false));
            input.Segments.Add(new Mesh2Segment(10, 11, marker: 52, locked: true));
            input.Segments.Add(new Mesh2Segment(12, 13, marker: 17, locked: false));
            input.Segments.Add(new Mesh2Segment(14, 15, marker: 19, locked: false));

            var res = new ConstrainedDelaunayMesh2().Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            var m = res.Mesh;
            Assert.NotNull(m);
            Assert.True(m.TriangleCount > 0);
            int vInA = m.InputToVertex[6], vInB = m.InputToVertex[7];
            int vOutA = m.InputToVertex[8], vOutB = m.InputToVertex[9];
            int vS0 = m.InputToVertex[4], vS1 = m.InputToVertex[5];
            int vSh0 = m.InputToVertex[10], vSh1 = m.InputToVertex[11];
            int vShInA = m.InputToVertex[12], vShInB = m.InputToVertex[13];
            int vShOutA = m.InputToVertex[14], vShOutB = m.InputToVertex[15];
            Assert.NotEqual(vInA, vS0);
            Assert.NotEqual(vInB, vS1);
            Assert.NotEqual(vInA, vOutA);
            Assert.NotEqual(vInB, vOutB);
            Assert.NotEqual(vShInA, vSh0);
            Assert.NotEqual(vShInB, vSh1);
            Assert.NotEqual(vShInA, vShOutA);
            Assert.NotEqual(vShInB, vShOutB);
            // Verify mesh validity (finite vertices and strictly CCW triangles)
            for (int i = 0; i < m.Vertices.Count; ++i) {
                Assert.False(double.IsNaN(m.Vertices[i].x) || double.IsInfinity(m.Vertices[i].x));
                Assert.False(double.IsNaN(m.Vertices[i].y) || double.IsInfinity(m.Vertices[i].y));
            }
            for (int i = 0; i < m.TriangleCount; ++i) {
                var t = m.Triangles[i];
                Assert.True(ExactPredicates.Orient2d(m.Vertices[t.a], m.Vertices[t.b], m.Vertices[t.c]) > 0);
            }
            // Both S_long and S_short stayed single unsplit subsegments (confirming propagation via CoverSubsegment, not InsertPiece)
            Assert.Single(m.Subsegments.Where(s => (s.A == vS0 && s.B == vS1) || (s.A == vS1 && s.B == vS0)));
            Assert.Single(m.Subsegments.Where(s => (s.A == vSh0 && s.B == vSh1) || (s.A == vSh1 && s.B == vSh0)));

            var segIn = m.Subsegments.Where(s => (s.A == vInA && s.B == vInB) || (s.A == vInB && s.B == vInA)).ToArray();
            Assert.Single(segIn);
            Assert.True(segIn[0].Locked, "Subsegment at 0.99 * tube far along long diagonal source must inherit Lock.");
            Assert.Equal(new[] { 7, 42 }, segIn[0].Markers);
            Assert.Equal(0, segIn[0].Marker);

            var segOut = m.Subsegments.Where(s => (s.A == vOutA && s.B == vOutB) || (s.A == vOutB && s.B == vOutA)).ToArray();
            Assert.Single(segOut);
            Assert.False(segOut[0].Locked, "Subsegment at 1.05 * tube from long source must not inherit Lock.");
            Assert.Equal(new[] { 9 }, segOut[0].Markers);
            Assert.Equal(9, segOut[0].Marker);

            var segShIn = m.Subsegments.Where(s => (s.A == vShInA && s.B == vShInB) || (s.A == vShInB && s.B == vShInA)).ToArray();
            Assert.Single(segShIn);
            Assert.True(segShIn[0].Locked, "Subsegment at 0.99 * tube along short source (scaled l2 << 1) must inherit Lock.");
            Assert.Equal(new[] { 17, 52 }, segShIn[0].Markers);
            Assert.Equal(0, segShIn[0].Marker);

            var segShOut = m.Subsegments.Where(s => (s.A == vShOutA && s.B == vShOutB) || (s.A == vShOutB && s.B == vShOutA)).ToArray();
            Assert.Single(segShOut);
            Assert.False(segShOut[0].Locked, "Subsegment at 1.05 * tube from short source must not inherit Lock.");
            Assert.Equal(new[] { 19 }, segShOut[0].Markers);
            Assert.Equal(19, segShOut[0].Marker);
        }

        [Fact]
        public void SingleSourceAndMultiSourceCrossings_PreserveHeightsAndProvenance()
        {
            // Collinear overlapping horizontal segments (multi-source) crossed by a vertical single-source segment,
            // plus a third diagonal passing within 0.25*tol of the crossing (exercises NearVertex).
            double tol = 10 * ConstrainedDelaunayMesh2.AutoToleranceFactor;
            var input = new ConstrainedMesh2Input {
                Points = {
                    new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 10), new Vector2d(0, 10),
                    new Vector2d(1, 5), new Vector2d(9, 5),
                    new Vector2d(2, 5), new Vector2d(8, 5),
                    new Vector2d(5, 1), new Vector2d(5, 9),
                    new Vector2d(2, 2 + 0.25 * tol), new Vector2d(8, 8 + 0.25 * tol)
                },
                Heights = new List<double> { 0, 0, 0, 0, 10, 10, 10, 10, 20, 20, 30, 30 }
            };
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 1));
            input.Segments.Add(new Mesh2Segment(4, 5, marker: 10));
            input.Segments.Add(new Mesh2Segment(6, 7, marker: 11));
            input.Segments.Add(new Mesh2Segment(8, 9, marker: 12));
            input.Segments.Add(new Mesh2Segment(10, 11, marker: 13));

            var res = new ConstrainedDelaunayMesh2().Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            var m = res.Mesh;
            Assert.NotNull(m.Heights);
            Assert.Equal(m.Vertices.Count, m.Heights.Count);
            Assert.Equal(m.Subsegments.Count, m.SubsegmentSources.Length);
            Assert.Equal(m.Subsegments.Count, m.SubsegmentSourceIds.Length);
            Assert.NotNull(m.SavedSources);
            // NearVertex must merge the third diagonal's near-crossing into the single crossing vertex at (5, 5)
            Assert.Equal(13, m.Vertices.Count);
            var nearCrossings = new List<int>();
            for (int i = 12; i < m.Vertices.Count; ++i) {
                if (Math.Abs(m.Vertices[i].x - 5) <= 2 * tol && Math.Abs(m.Vertices[i].y - 5) <= 2 * tol) nearCrossings.Add(i);
            }
            Assert.Single(nearCrossings);
            Assert.Equal(10.0, m.Heights[nearCrossings[0]]);
            for (int i = 0; i < m.TriangleCount; ++i) {
                var t = m.Triangles[i];
                Assert.True(ExactPredicates.Orient2d(m.Vertices[t.a], m.Vertices[t.b], m.Vertices[t.c]) > 0);
            }
        }

        [Fact]
        public void DelaunayKernel2_Star_StructEnumerator_MatchesBoxedIEnumerable()
        {
            double[] x = { 0, 4, 4, 0, 2, 1, 3 };
            double[] y = { 0, 0, 4, 4, 2, 1, 3 };
            int[] inp = { 0, 1, 2, 3, 4, 5, 6 };
            var k = new DelaunayKernel2(x, y, inp);
            Assert.True(k.Build(default(System.Threading.CancellationToken)));
            k.BeginConstraints();
            for (int v = 0; v < k.N; ++v) {
                var viaForeach = new List<int>();
                foreach (int e in k.Star(v)) viaForeach.Add(e);
                var viaLinq = k.Star(v).ToList();
                Assert.NotEmpty(viaForeach);
                Assert.Equal(viaLinq, viaForeach);
            }
            // Infinite vertex has leaving[Infinite] == -1: empty star
            var emptyForeach = new List<int>();
            foreach (int e in k.Star(k.Infinite)) emptyForeach.Add(e);
            Assert.Empty(emptyForeach);
            Assert.Empty(k.Star(k.Infinite).ToList());
        }

        static Mesh2Input RichInput()
        {
            var xs = new List<double>();
            var ys = new List<double>();
            const int side = 3;
            for (int j = 0; j <= side; ++j)
                for (int i = 0; i <= side; ++i) { xs.Add(i * 4.0); ys.Add(j * 4.0); }
            var input = new Mesh2Input { X = xs.ToArray(), Y = ys.ToArray() };
            for (int j = 0; j < side; ++j)
                for (int i = 0; i < side; ++i) {
                    int a = j * (side + 1) + i;
                    input.Rings.Add(new RingInput(new[] { a, a + 1, a + side + 2, a + side + 1 }, false, 10 + j * side + i));
                }
            int Add(double x, double y) { input.X = input.X.Concat(new[] { x }).ToArray(); input.Y = input.Y.Concat(new[] { y }).ToArray(); return input.Count - 1; }
            // Hole inside parcel (1, 1)
            int h0 = Add(5, 5), h1 = Add(7, 5), h2 = Add(7, 7), h3 = Add(5, 7);
            input.Rings.Add(new RingInput(new[] { h0, h1, h2, h3 }, true, 99));
            // Crossing segments with distinct markers across parcels
            input.Segments.Add(new SegmentInput(Add(1, 1), Add(11, 11), 201));
            input.Segments.Add(new SegmentInput(Add(1, 11), Add(11, 1), 202));
            // Region ring
            int r0 = Add(0.5, 0.5), r1 = Add(3.5, 0.5), r2 = Add(3.5, 3.5), r3 = Add(0.5, 3.5);
            input.Regions.Add(new RegionInput { Ring = new[] { r0, r1, r2, r3 }, Label = 77 });
            return input;
        }

        public static IEnumerable<object[]> Similarities() => Similarity.All2D().Select(s => new object[] { s.Name });

        [Theory]
        [MemberData(nameof(Similarities))]
        public void RichInput_SimilarityAll2D_PassesOracleAndExactScaleBitIdentical(string name)
        {
            var s = Similarity.All2D().First(x => x.Name == name);
            var input = RichInput();
            var e = s.Rotation * Vector3d.AxisX;
            double norm = Math.Sqrt(e.x * e.x + e.y * e.y), cos = e.x / norm, sin = e.y / norm;
            var moved = RichInput();
            for (int i = 0; i < input.Count; ++i) {
                moved.X[i] = s.Scale * (cos * input.X[i] - sin * input.Y[i]) + s.Translation.x;
                moved.Y[i] = s.Scale * (sin * input.X[i] + cos * input.Y[i]) + s.Translation.y;
            }
            Assert.True(Judge(input, out var a).Ok);
            var report = Judge(moved, out var b);
            Assert.True(report.Ok, name + ": " + report);
            if (s.IsExact) {
                Assert.Equal(a.Triangles.Length, b.Triangles.Length);
                Assert.Equal(a.Subsegments.Count, b.Subsegments.Count);
                Assert.Equal(a.TriangleLabels, b.TriangleLabels);
                for (int i = 0; i < a.VX.Length; ++i) {
                    Assert.Equal(a.VX[i] * s.Scale, b.VX[i]);
                    Assert.Equal(a.VY[i] * s.Scale, b.VY[i]);
                }
            }
        }

        [Fact]
        public void RichInput_ReuseAcrossDistinctInputsAndParallel_BitIdentical()
        {
            var mesher = new ConstrainedDelaunayMesh2();
            // Compute a different input A first on the same instance, then compute input B and compare with a fresh instance.
            var other = new ConstrainedMesh2Input {
                Points = { new Vector2d(0, 0), new Vector2d(2, 0), new Vector2d(2, 2), new Vector2d(0, 2) }
            };
            other.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 3));
            Assert.Equal(Triangulation2Status.Success, mesher.Compute(other).Status);

            var input = ConstrainedDelaunayMesh2Candidate.Convert(RichInput());
            var reused = mesher.Compute(input);
            var fresh = new ConstrainedDelaunayMesh2().Compute(input);
            Assert.Equal(Triangulation2Status.Success, reused.Status);
            Assert.Equal(Triangulation2Status.Success, fresh.Status);
            Assert.Equal(fresh.Mesh.Vertices, reused.Mesh.Vertices);
            Assert.Equal(fresh.Mesh.Triangles, reused.Mesh.Triangles);
            Assert.Equal(fresh.Mesh.Neighbours, reused.Mesh.Neighbours);
            Assert.Equal(fresh.Mesh.TriangleLabels, reused.Mesh.TriangleLabels);
            Assert.Equal(
                fresh.Mesh.Subsegments.Select(s => (s.A, s.B, s.Marker, s.Locked, string.Join(",", s.Markers))),
                reused.Mesh.Subsegments.Select(s => (s.A, s.B, s.Marker, s.Locked, string.Join(",", s.Markers))));

            var parallel = new ConstrainedMesh2[6];
            Parallel.For(0, parallel.Length, i => parallel[i] = mesher.Compute(input).Mesh);
            for (int i = 0; i < parallel.Length; ++i) {
                Assert.Equal(fresh.Mesh.Vertices, parallel[i].Vertices);
                Assert.Equal(fresh.Mesh.Triangles, parallel[i].Triangles);
                Assert.Equal(fresh.Mesh.TriangleLabels, parallel[i].TriangleLabels);
                Assert.Equal(
                    fresh.Mesh.Subsegments.Select(s => (s.A, s.B, s.Marker, s.Locked, string.Join(",", s.Markers))),
                    parallel[i].Subsegments.Select(s => (s.A, s.B, s.Marker, s.Locked, string.Join(",", s.Markers))));
            }
        }
    }
}
