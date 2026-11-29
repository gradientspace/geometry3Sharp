using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stabilisation scenario S7 (#1786): terrain. A DGM before and after an excavation (a pit with 1:1 slopes), each made into a
    /// certified TIN (TerrainGridTin), then the cut/fill volumes between the TINs (TerrainVolumeDifference, TerrainCellVolumes),
    /// then the crests of the TIN after (TerrainBreakLines), then safety lines at a distance from the longest crest in the three
    /// modes (TerrainSafetyLines). Each step's contract (docs/guides/terrain-and-pointclouds.md, the class comments) is checked on
    /// its output, and the output is the next step's input. A second chain has no-data holes and 1:3 walls.
    /// </summary>
    public class StabilisationScenarioS7Tests : IClassFixture<StabilisationScenarioS7Tests.Inputs>
    {
        /// <summary> builds the shared chains once per class, before its tests (their cost is not charged to the first test that needs them) </summary>
        public sealed class Inputs
        {
            public Inputs() { _ = Origin.Value; _ = NoData.Value; }
        }

        const int N = 81;           // 80 x 80 m, 1 m cells
        const double Eps = 0.05;    // the TIN's vertical error

        static double Ground(double x, double y) => 5 * Math.Sin(x / 12) * Math.Cos(y / 9) + 0.02 * x;
        static double Pit(double x, double y, double z0, double slope)
        {
            double dx = Math.Max(0, Math.Max(30 - x, x - 50)), dy = Math.Max(0, Math.Max(30 - y, y - 50));
            return z0 + slope * Math.Sqrt(dx * dx + dy * dy);
        }

        // cells of `scale` m, heights times `scale` (a similarity of the terrain)
        static HeightGrid Grid(Vector2d origin, Func<int, int, double> z, double scale = 1)
        {
            var h = new double[N * N];
            for (int j = 0; j < N; ++j)
                for (int i = 0; i < N; ++i) h[i + N * j] = scale * z(i, j);
            return new HeightGrid(h, N, N, origin.x, origin.y, scale);
        }

        static TerrainGridTin Tin(HeightGrid g, double eps)
        {
            var tin = new TerrainGridTin { Grid = g, Epsilon = eps };
            Assert.True(tin.Compute(), $"{tin.Status}: {tin.Message}");
            Assert.Equal(TerrainGridTinStatus.Ok, tin.Status);
            Assert.True(tin.SurfaceError <= eps);
            // the certified error, checked independently on the result
            TerrainGridTin.ErrorOfTin(g, tin.Result, out double nodeError, out double surfaceError);
            Assert.True(surfaceError <= eps && nodeError <= eps, $"ErrorOfTin {surfaceError}");
            Assert.Equal(0, TerrainVolumeDifference.XYOverlaps(tin.Result));
            Assert.True(ScenarioInputs.Finite(tin.Result));
            return tin;
        }

        static double HorizontalDistance(Vector2d q, List<Vector3d> src)
        {
            double best = double.MaxValue;
            for (int i = 0; i + 1 < src.Count; ++i)
                best = Math.Min(best, Math.Sqrt(new Segment2d(src[i].xy, src[i + 1].xy).DistanceSquared(q)));
            return best;
        }

        static bool FiniteLines(TerrainSafetyLines sl) => sl.Lines.All(l => l.All(p => ScenarioInputs.IsFinite(p.x) && ScenarioInputs.IsFinite(p.y) && ScenarioInputs.IsFinite(p.z)));

        // grid -> TIN -> volume difference -> cell volumes -> break lines; returns the TIN after and its longest crest
        static (DMesh3 after, List<Vector3d> crest, TerrainVolumeDifference volume) Chain(Vector2d origin, double scale = 1)
        {
            HeightGrid before = Grid(origin, (i, j) => Ground(i, j), scale), after = Grid(origin, (i, j) => Math.Min(Ground(i, j), Pit(i, j, -6, 1)), scale);
            double eps = Eps * scale;
            DMesh3 tinBefore = Tin(before, eps).Result, tinAfter = Tin(after, eps).Result;

            var exactVolume = new TerrainVolumeDifference(before.BuildMesh(), after.BuildMesh());
            Assert.True(exactVolume.Compute());
            var volume = new TerrainVolumeDifference(tinBefore, tinAfter);
            Assert.True(volume.Compute());
            double area = (N - 1) * (N - 1) * scale * scale;
            Assert.True(Math.Abs(volume.OverlapArea - area) <= 1e-9 * area, $"overlap area {volume.OverlapArea}");
            // each TIN is within eps of its grid, so the thickness before - after differs by at most 2 eps at every point, and the cut
            // max(0, before - after) too; it is nonzero only where one of the two pairs has cut: the volumes differ by at most 2 eps over
            // the TINs' cut area plus the grids'
            Assert.True(Math.Abs(volume.CutVolume - exactVolume.CutVolume) <= 2 * eps * (volume.CutArea + exactVolume.CutArea),
                $"cut {volume.CutVolume} vs the grids' {exactVolume.CutVolume}");
            // after <= before on the grids, so the TINs' fill comes only from their error: at most 2 eps over the fill area
            Assert.True(volume.FillVolume <= 2 * eps * volume.FillArea + 1e-9 * area * eps, $"spurious fill {volume.FillVolume} over {volume.FillArea} m2");

            var cells = new TerrainCellVolumes(tinBefore, tinAfter, origin.x, origin.y, 10 * scale, 10 * scale, 8, 8);
            Assert.True(cells.Compute());
            Assert.True(Math.Abs(cells.CutVolume.Sum() - volume.CutVolume) <= 1e-9 * volume.CutVolume, $"cells {cells.CutVolume.Sum()} vs {volume.CutVolume}");
            Assert.True(Math.Abs(cells.FillVolume.Sum() - volume.FillVolume) <= 1e-9 * Math.Max(1, volume.FillVolume));

            var breaks = new TerrainBreakLines(tinAfter) { MinAngle = 20 };
            Assert.True(breaks.Compute());
            Assert.NotEmpty(breaks.Crests);
            return (tinAfter, breaks.Crests.OrderByDescending(c => c.Count).First(), volume);
        }

        // the chain at the origin, run once (shared work: its checks run in the first test that needs it); copies handed out
        static readonly Lazy<(DMesh3 after, List<Vector3d> crest, TerrainVolumeDifference volume)> Origin =
            new Lazy<(DMesh3, List<Vector3d>, TerrainVolumeDifference)>(() => Chain(Vector2d.Zero));

        static (DMesh3 after, List<Vector3d> crest, TerrainVolumeDifference volume) OriginChain()
        {
            var c = Origin.Value;
            return (new DMesh3(c.after), c.crest.ToList(), c.volume);
        }

        [Fact]
        public void Pit_GridTinVolumesBreakLinesAndHorizontalSafetyLine()
        {
            var (after, crest, _) = OriginChain();
            const double D = 5;
            var sl = new TerrainSafetyLines(after, new[] { crest }, D);
            Assert.True(sl.Compute(), sl.Status.ToString());
            Assert.NotEmpty(sl.Lines);
            Assert.True(FiniteLines(sl));
            // the line points lie exactly at the distance, the chords between them at most Tolerance inside it (a chord across a
            // concave kink of the level, at a concave bend of the crest, lies outside it: the safe side, not bounded by the contract)
            foreach (var line in sl.Lines) {
                foreach (var p in line) Assert.InRange(HorizontalDistance(p.xy, crest), D - 1e-9, D + 1e-9);
                for (int i = 0; i + 1 < line.Count; ++i)
                    Assert.True(HorizontalDistance(0.5 * (line[i].xy + line[i + 1].xy), crest) >= D - sl.Tolerance - 1e-9, $"segment {i}");
            }
        }

        [Fact]
        public void Pit_GuaranteedSafetyLine_IsOnTheSafeSide()
        {
            var (after, crest, _) = OriginChain();
            const double D = 5;
            var sl = new TerrainSafetyLines(after, new[] { crest }, D) { Mode = TerrainSafetyLines.Modes.Guaranteed, MaxSteinerPoints = 3 };   // no doubling rounds of the bound (time); the certificate is checked as it is
            Assert.True(sl.Compute(), sl.Status.ToString());
            Assert.NotEmpty(sl.Lines);
            Assert.True(FiniteLines(sl));
            Assert.True(sl.MinLineDistance >= D, $"MinLineDistance {sl.MinLineDistance}");
            AssertCertificate(sl, D);
        }

        // the certificate as the class defines it: certified exactly when the lines are at least D from the sources and at most
        // ExcessTolerance beyond D along the terrain; the excess bounds are upper bounds of a distance beyond D, so not negative
        static void AssertCertificate(TerrainSafetyLines sl, double D)
        {
            Assert.Equal(sl.MinLineDistance >= D && sl.MaxExcess <= sl.ExcessTolerance, sl.Certified);
            Assert.Equal(sl.MaxExcess > sl.ExcessTolerance, sl.UncertifiedSegments > 0);
            Assert.Equal(sl.Lines.Count, sl.Excess.Count);
            for (int i = 0; i < sl.Lines.Count; ++i) {
                Assert.Equal(sl.Lines[i].Count, sl.Excess[i].Count);
                Assert.True(sl.Excess[i].All(x => x >= 0 && !double.IsNaN(x)), $"line {i}: a negative or NaN excess");
            }
        }

        [Fact]
        public void Pit_AlongSurfaceSafetyLine_IsBeyondTheHorizontalDistance()
        {
            var (after, crest, _) = OriginChain();
            const double D = 5;
            var sl = new TerrainSafetyLines(after, new[] { crest }, D) { Mode = TerrainSafetyLines.Modes.AlongSurface };
            Assert.True(sl.Compute(), sl.Status.ToString());
            Assert.NotEmpty(sl.Lines);
            Assert.True(FiniteLines(sl));
            // the horizontal distance is at most the distance along the surface, and the line is drawn where the heat method gives
            // D + SafetyMargin (0.35 x EdgeLength h). The heat method is not exact (documented: it overestimates next to break lines,
            // which moves the line inwards; here it also underestimates by up to 0.04 h on the plateau, which moves it outwards, the
            // safe side): measured at most D + 0.39 h horizontally. The bound of D + h catches a broken field. On the 1:1 slope
            // the horizontal distance goes down to about D / sqrt(2), so there is no lower bound from it.
            double h = D / 8;
            double max = sl.Lines.SelectMany(l => l).Max(p => HorizontalDistance(p.xy, crest));
            Assert.True(max <= D + h, $"a line point at {max} horizontally (D + h = {D + h})");
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names2D();

        // the last step (safety lines) on the TIN and crest moved by every similarity of the plane (a TIN rotated about z is a terrain)
        [Theory]
        [MemberData(nameof(Frames))]
        public void Pit_SafetyLine_IsInvariant(string name)
        {
            Similarity s = Similarity.ByName(name);
            var (after, crest, _) = OriginChain();
            DMesh3 moved = Invariance.Transformed(after, s);
            var crestMoved = crest.Select(s.Apply).ToList();
            var a = new TerrainSafetyLines(after, new[] { crest }, 5); Assert.True(a.Compute());
            var b = new TerrainSafetyLines(moved, new[] { crestMoved }, s.ApplyLength(5)) { Tolerance = s.ApplyLength(0.01) }; Assert.True(b.Compute());
            Assert.Equal(a.Lines.Count, b.Lines.Count);
            if (s.IsExact) {
                for (int i = 0; i < a.Lines.Count; ++i)
                    Assert.Equal(a.Lines[i], b.Lines[i].Select(s.Inverse).ToList());     // 2^k: the same bits
            } else {
                // other scales round the grid's exact ties of the refinement differently (13870 instead of 13892 triangles at 1e-3),
                // so the points differ in number and place: every one is still at the distance, and the line is as long
                double tol = 1e-9 + 64 * s.Resolution(80);
                double la = 0, lb = 0;
                for (int i = 0; i < a.Lines.Count; ++i) {
                    var back = b.Lines[i].Select(s.Inverse).ToList();
                    foreach (var p in back) Assert.InRange(HorizontalDistance(p.xy, crest), 5 - tol, 5 + tol);
                    for (int k = 0; k + 1 < back.Count; ++k) lb += back[k].xy.Distance(back[k + 1].xy);
                    for (int k = 0; k + 1 < a.Lines[i].Count; ++k) la += a.Lines[i][k].xy.Distance(a.Lines[i][k + 1].xy);
                }
                Assert.True(Math.Abs(la - lb) <= 1e-3 * la, $"{name}: length {lb} vs {la}");
            }
        }

        // the steps before (grid -> TIN -> volumes -> cell volumes -> break lines) run again on the grids moved by the translations and
        // scales of All2D(); a HeightGrid lies on the axes, so the rotations are left out here (the test above has them on the TIN)
        public static IEnumerable<object[]> GridFrames() => Similarity.Names2D().Where(n => Similarity.ByName((string)n[0]).IsRotated == false);

        [Theory]
        [MemberData(nameof(GridFrames))]
        public void Pit_GridToCrest_IsInvariant(string name)
        {
            Similarity s = Similarity.ByName(name);
            var (after, crest, volume) = OriginChain();
            var (afterMoved, crestMoved, volumeMoved) = Chain(new Vector2d(s.Translation.x, s.Translation.y), s.Scale);
            double s3 = s.Scale * s.Scale * s.Scale;
            if (s.IsExact) {
                Assert.Equal(after.TriangleCount, afterMoved.TriangleCount);
                Assert.Equal(crest.Select(p => s.Scale * p).ToList(), crestMoved);          // 2^k: the same bits
                Assert.Equal(volume.CutVolume * s3, volumeMoved.CutVolume);
                Assert.Equal(volume.FillVolume * s3, volumeMoved.FillVolume);
            } else {
                // other scales round the TIN's certified error tests differently at ties (2885 instead of 2886 triangles at 1e3): each
                // TIN is certified on its own (Chain checks it against its grid), so the counts and the volumes agree up to that
                Assert.InRange(afterMoved.TriangleCount, after.TriangleCount * 0.99, after.TriangleCount * 1.01);
                // (the longest crest is not compared: one triangle more or less at a junction chains it differently, eg 45 instead of 31
                // points at 1e3; TerrainBreakLines itself gives the same crests on the same TIN scaled by 1e3)
                // both cut volumes are within 2 Eps x (their cut area + the grids') of the same grid volume
                Assert.True(Math.Abs(volumeMoved.CutVolume / s3 - volume.CutVolume) <= 4 * Eps * (volume.CutArea + volumeMoved.CutArea / (s.Scale * s.Scale)),
                    $"{name}: cut {volumeMoved.CutVolume / s3} vs {volume.CutVolume}");
            }
        }

        [Fact]
        public void Pit_SafetyLines_ComputeTwice_SameLines()
        {
            var (after, crest, _) = OriginChain();
            var sl = new TerrainSafetyLines(after, new[] { crest }, 5);
            Assert.True(sl.Compute());
            var first = sl.Lines.Select(l => l.ToList()).ToList();
            Assert.True(sl.Compute());
            Assert.Equal(first.Count, sl.Lines.Count);
            for (int i = 0; i < first.Count; ++i) Assert.Equal(first[i], sl.Lines[i]);
        }

        // a DGM with no-data holes (a disc and a corner block) and steep 1:3 walls: the TIN leaves the holes out, the volumes count
        // only the common footprint, and the safety lines at a short and a long distance stay finite and on the safe side
        static (DMesh3 after, List<Vector3d> crest) NoDataChain()
        {
            bool hole(int i, int j) => (i - 15) * (i - 15) + (j - 60) * (j - 60) < 25 || (i > 70 && j < 8);
            HeightGrid before = Grid(Vector2d.Zero, (i, j) => Ground(i, j));
            HeightGrid after = Grid(Vector2d.Zero, (i, j) => hole(i, j) ? double.NaN : Math.Min(Ground(i, j), Pit(i, j, -6, 3)));
            DMesh3 tinBefore = Tin(before, 0.02).Result, tinAfter = Tin(after, 0.02).Result;
            var volume = new TerrainVolumeDifference(tinBefore, tinAfter);
            Assert.True(volume.Compute());
            var exact = new TerrainVolumeDifference(before.BuildMesh(), after.BuildMesh());
            Assert.True(exact.Compute());
            Assert.True(Math.Abs(volume.OverlapArea - exact.OverlapArea) <= 1e-9 * exact.OverlapArea, $"{volume.OverlapArea} vs {exact.OverlapArea}");
            Assert.True(volume.OverlapArea < (N - 1) * (N - 1) - 50, "the holes are not in the footprint");
            Assert.True(Math.Abs(volume.CutVolume - exact.CutVolume) <= 0.04 * (volume.CutArea + exact.CutArea));     // 2 x eps, as in Chain
            var breaks = new TerrainBreakLines(tinAfter);
            Assert.True(breaks.Compute());
            return (tinAfter, breaks.Crests.OrderByDescending(c => c.Count).First());
        }

        static readonly Lazy<(DMesh3 after, List<Vector3d> crest)> NoData = new Lazy<(DMesh3, List<Vector3d>)>(NoDataChain);

        [Theory]
        [InlineData(2.5)]
        [InlineData(12.0)]
        public void NoDataSteepPit_HorizontalSafetyLine(double D)
        {
            var (after, crest) = NoData.Value;
            var h = new TerrainSafetyLines(new DMesh3(after), new[] { crest }, D);
            Assert.True(h.Compute(), $"D {D}: {h.Status}");
            Assert.NotEmpty(h.Lines);
            Assert.True(FiniteLines(h));
            foreach (var p in h.Lines.SelectMany(l => l)) Assert.InRange(HorizontalDistance(p.xy, crest), D - 1e-9, D + 1e-9);
        }

        [Fact]
        public void NoDataSteepPit_GuaranteedSafetyLine()
        {
            var (after, crest) = NoData.Value;
            const double D = 12;
            var g = new TerrainSafetyLines(new DMesh3(after), new[] { crest }, D) { Mode = TerrainSafetyLines.Modes.Guaranteed, MaxSteinerPoints = 3 };   // as above
            Assert.True(g.Compute(), g.Status.ToString());
            Assert.NotEmpty(g.Lines);
            Assert.True(FiniteLines(g));
            Assert.True(g.MinLineDistance >= D, $"MinLineDistance {g.MinLineDistance}");
            AssertCertificate(g, D);
        }
    }
}
