using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1930: where the input as a whole is not repaired (the solidify of parts far apart fails or is refused, the wrap is too coarse), each cluster
    /// of separable parts is repaired on its own, as Apply() repairs it alone, and the results are joined.
    /// </summary>
    public class MeshRobustRepairClusterRepairTests
    {
        readonly ITestOutputHelper o;
        public MeshRobustRepairClusterRepairTests(ITestOutputHelper output) { o = output; }

        static MeshRobustRepair PlateRr(DMesh3 m) => new MeshRobustRepair(m) { ExactResolve = false, SolidifyResolution = 16 };

        // the parts of PlateScene(parts), each repaired alone with the same settings, appended in their order
        static DMesh3 PartsAlone(int parts, Func<DMesh3, MeshRobustRepair> make, out bool allOk)
        {
            var all = new DMesh3();
            allOk = true;
            for (int p = 0; p < parts; ++p) {
                var rr = make(new DMesh3(MeshRobustRepairFarPartSolidifyTests.PlatePart(100 + p, new Vector3d(40 * p, 0, 0)), true));
                allOk &= rr.Apply();
                MeshEditor.Append(all, rr.Mesh);
            }
            return all;
        }

        void AssertClean(MeshRobustRepair rr)
        {
            ResultChecks.AssertClosed(rr.Mesh);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(rr.Mesh));
            Assert.All(MeshConnectedComponents.Separate(rr.Mesh), c => Assert.True(ResultChecks.Volume(c) > 0));
        }

        [Theory]
        [InlineData(2)]
        [InlineData(4)]
        public void PlateScene_RepairedPartByPart_EqualsThePartsAlone(int parts)
        {
            // master: refused, WrapTooCoarse (the solidify of the whole scene fails, the wrap is too coarse); each part alone repairs
            var rr = PlateRr(MeshRobustRepairFarPartSolidifyTests.PlateScene(parts));
            bool ok = rr.Apply();
            o.WriteLine($"ok={ok} reason='{rr.ResultReason}' clusters={rr.ClusterCount} paths={string.Join(",", rr.Clusters.Select(c => c.ResultPath))}");
            Assert.True(ok);
            Assert.Equal("", rr.ResultReason);
            AssertClean(rr);
            Assert.Equal(parts, rr.ClusterCount);
            Assert.Equal(parts, rr.Clusters.Count);
            Assert.All(rr.Clusters, c => Assert.True(c.Repaired));
            Assert.Equal(MeshRobustRepair.ResultPaths.Solidify, rr.ResultPath);
            Assert.True(rr.UsedSolidify);
            // the whole attempt's diagnostics stay: why it was split
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
            DMesh3 alone = PartsAlone(parts, PlateRr, out bool aloneOk);
            Assert.True(aloneOk);
            // the same triangles, exact coordinates (the order differs: clean parts passed through are appended after the repaired clusters)
            Assert.Equal("", Invariance.GeometricDifference(alone, rr.Mesh));
        }

        // Slow: #1930's 8-part scene is 8 cluster repairs after the attempt as a whole, about 2 s alone, up to 5.4 s in a full parallel run
        [Trait("Category", "Slow")]
        [Fact]
        public void PlateScene_8Parts_Repaired()
        {
            // the 8-part scene of #1930 (refused on master: WrapTooCoarse)
            var rr = PlateRr(MeshRobustRepairFarPartSolidifyTests.PlateScene(8));
            Assert.True(rr.Apply());
            Assert.Equal("", rr.ResultReason);
            AssertClean(rr);
            Assert.Equal(8, rr.ClusterCount);
            Assert.True(MeshConnectedComponents.Separate(rr.Mesh).Length >= 8);
        }

        // a cluster of four overlapping small boxes (one of them open) at x = at: cheap to solidify
        static DMesh3 BoxCluster(double at)
        {
            DMesh3 m = new DMesh3();
            for (int i = 0; i < 4; ++i) {
                DMesh3 b = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(at + 0.4 * i, 0.1 * i, 0), 0.3);
                if (i == 0)
                    b.RemoveTriangle(3, true, false);
                MeshEditor.Append(m, b);
            }
            return m;
        }

        [Fact]
        public void AboveSixtyFourComponents_RepairedPartByPart()
        {
            // 17 clusters of 4 boxes: 68 components, above the 64 of the WrapTooCoarse guard (master took a coarse wrap there: a blob per cluster)
            DMesh3 scene = new DMesh3();
            for (int k = 0; k < 17; ++k)
                MeshEditor.Append(scene, BoxCluster(40 * k));
            Assert.Equal(68, MeshConnectedComponents.Separate(scene).Length);
            var rr = new MeshRobustRepair(scene) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 4 };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool ok = rr.Apply();
            o.WriteLine($"ok={ok} path={rr.ResultPath} solid={rr.SolidifyReason} clusters={rr.ClusterCount} wrap={rr.WrapReason} vols={string.Join(",", MeshConnectedComponents.Separate(rr.Mesh).Take(4).Select(c => ResultChecks.Volume(c).ToString("G4")))} cell={rr.Solidify?.UsedCellSize} ms={sw.ElapsedMilliseconds}");
            Assert.True(ok);
            AssertClean(rr);
            Assert.Equal(17, rr.ClusterCount);
            Assert.Equal(17, MeshConnectedComponents.Separate(rr.Mesh).Length);
            // each cluster the union of its 4 boxes (0.216 each, overlapping): between one box and the 4 together, as the part alone gives it
            var alone = new MeshRobustRepair(BoxCluster(0)) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 4 };
            Assert.True(alone.Apply());
            double own = ResultChecks.Volume(alone.Mesh);
            Assert.InRange(own, 0.216, 4 * 0.216);
            foreach (DMesh3 c in MeshConnectedComponents.Separate(rr.Mesh))
                Assert.Equal(own, ResultChecks.Volume(c), 6);
        }

        [Fact]
        public void SphereAndFarCube_D150_ClusterReports()
        {
            // #1882's scene (its result: MeshRobustRepairClusterBehaviourTests): the most demanding stage over the clusters is the sphere's solidify
            // (the cube is clean: its repair stage); the whole attempt's diagnostics stay (its solidify refused, its wrap too coarse)
            var rr = new MeshRobustRepair(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150)) { RepairF = x => new DMesh3(x), ExactResolve = false };
            Assert.True(rr.Apply());
            Assert.Equal(2, rr.ClusterCount);
            Assert.Equal(MeshRobustRepair.ClusterStops.None, rr.ClusterStop);
            Assert.Equal(MeshRobustRepair.ResultPaths.Solidify, rr.ResultPath);
            Assert.Equal(new[] { MeshRobustRepair.ResultPaths.Solidify, MeshRobustRepair.ResultPaths.Repair }, rr.Clusters.Select(c => c.ResultPath).ToArray());
            Assert.Equal(12, rr.Clusters[1].InputTriangles);
            Assert.Equal(12, rr.Clusters[1].ResultTriangles);
            Assert.Equal(MeshRobustRepair.SolidifyTooCoarse, rr.SolidifyReason);
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
        }

        // an open unit sphere and an open sphere of radius 1e-3 at x = 1000
        static DMesh3 SphereAndTinySphere()
        {
            DMesh3 scene = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            scene.RemoveTriangle(5, true, false);
            DMesh3 small = new Sphere3Generator_NormalizedCube() { Radius = 1e-3, EdgeVertices = 12 }.Generate().MakeDMesh();
            small.RemoveTriangle(5, true, false);
            MeshTransforms.Translate(small, new Vector3d(1000, 0, 0));
            MeshEditor.Append(scene, small);
            return scene;
        }

        [Fact]
        public void ClusterDegenerateOnlyByTheSceneDiagonal_StopsThere_WholeOutcomeKept()
        {
            // each sphere is repaired clean on its own, but the small sphere's triangles (about 1e-7) are below the degenerate area of the whole scene
            // (1e-12 of its squared diagonal, about 1e-6): the union could not be clean, so the attempt stops at that cluster (no further cluster is
            // repaired) and the outcome of the whole stays, the same as without the per-cluster repair
            Func<bool, MeshRobustRepair> run = off => {
                var r = new MeshRobustRepair(SphereAndTinySphere()) { RepairF = x => new DMesh3(x), ExactResolve = false, NoClusterRepair = off };
                r.Apply();
                return r;
            };
            MeshRobustRepair with = run(false), without = run(true);
            o.WriteLine($"stop={with.ClusterStop} clusters={with.ClusterCount} tried={with.Clusters.Count} reason='{with.ResultReason}'");
            Assert.Equal(MeshRobustRepair.ClusterStops.DegenerateInScene, with.ClusterStop);
            Assert.Equal(0, with.ClusterCount);
            Assert.Equal(2, with.Clusters.Count);
            Assert.All(with.Clusters, c => Assert.True(c.Repaired));
            Assert.Equal(without.ResultReason, with.ResultReason);
            Assert.Equal("", Invariance.Difference(without.Mesh, with.Mesh));
        }

        [Theory]
        [InlineData(0.005)]
        [InlineData(0.01)]
        public void ClustersThatWouldOverlap_StopThere_WholeOutcomeKept(double gap)
        {
            // review B1 of #2007: an open plate (half thickness 0.01), an open cube of half size 0.004 at the gap above it (separable: the gap is
            // above the padding), and an open cube far away. The plate's wrap (alpha = diagonal / 30) reaches the small cube: the union would
            // overlap (winding 2, "inside-out components"). The attempt stops at the plate, the outcome of the whole stays
            DMesh3 m = new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(1, 1, 0.01)), NoSharedVertices = false }.Generate().MakeDMesh();
            m.RemoveTriangle(3, true, false);
            DMesh3 small = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(0, 0, 0.01 + gap + 0.004), 0.004);
            small.RemoveTriangle(3, true, false);
            MeshEditor.Append(m, small);
            DMesh3 far = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(150, 0, 0), 0.5);
            far.RemoveTriangle(3, true, false);
            MeshEditor.Append(m, far);
            Assert.Equal(3, MeshRobustRepairClusters.Split(m).Count);
            Func<bool, MeshRobustRepair> run = off => {
                var r = new MeshRobustRepair(new DMesh3(m)) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 16,
                    WrapRelativeAlpha = 30, WrapRelativeOffset = 30, NoClusterRepair = off };
                r.Apply();
                return r;
            };
            MeshRobustRepair with = run(false), without = run(true);
            o.WriteLine($"stop={with.ClusterStop} tried={with.Clusters.Count} {string.Join(",", with.Clusters.Select(c => c.ResultPath))} reason='{with.ResultReason}'");
            Assert.Equal(MeshRobustRepair.ClusterStops.Overlap, with.ClusterStop);
            Assert.Equal(0, with.ClusterCount);
            Assert.Equal(MeshRobustRepair.ResultPaths.AlphaWrap, with.Clusters[0].ResultPath);
            Assert.Equal(without.ResultReason, with.ResultReason);
            Assert.Equal("", Invariance.Difference(without.Mesh, with.Mesh));
        }

        [Fact]
        public void PredictedWorkAboveTheCap_NotTried_WholeOutcomeKept()
        {
            // 64 open unit cubes 40 apart at the default resolution: about 64 times 30000 predicted cells (64 times 1 to 2 s), above MaxClusterWork:
            // not tried (review B2 of #2007: 84 s before the cap)
            DMesh3 m = new DMesh3();
            for (int i = 0; i < 64; ++i) {
                DMesh3 b = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(40 * i, 0, 0), 0.5);
                b.RemoveTriangle(3, true, false);
                MeshEditor.Append(m, b);
            }
            var rr = new MeshRobustRepair(m) { RepairF = x => new DMesh3(x), ExactResolve = false };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(rr.Apply());
            o.WriteLine($"ms={sw.ElapsedMilliseconds} work={rr.ClusterWork}");
            Assert.Equal(MeshRobustRepair.ClusterStops.WorkCap, rr.ClusterStop);
            Assert.True(rr.ClusterWork > MeshRobustRepair.MaxClusterWork);
            Assert.Empty(rr.Clusters);
            Assert.Equal("not repaired", rr.ResultReason);
        }

        // the plate scene of #1930 with the counted work bound lowered so that it is reached after the second cluster (about 27000 units each)
        static MeshRobustRepair CappedPlates(DMesh3 m, bool off = false)
        {
            var r = new MeshRobustRepair(m) { ExactResolve = false, SolidifyResolution = 16, NoClusterRepair = off };
            r.MaxClusterCountedWorkForTests = 40000;
            return r;
        }

        [Fact]
        public void PlateScene_CountedWorkAboveTheBound_StopsThere_WholeOutcomeKept()
        {
            // the bound is on counted work, not time: after each cluster its winding evaluations and 10 per result triangle are added; above the
            // bound the attempt stops after that cluster, the outcome of the whole stays
            DMesh3 scene = MeshRobustRepairFarPartSolidifyTests.PlateScene(4);
            var rr = CappedPlates(new DMesh3(scene));
            long counted = 0;
            long nodes = 0;
            rr.ClusterInstanceTestHook = c => { long n = c.Solidify != null ? c.Solidify.WindingNodes : 0; nodes += n; counted += n + 10L * c.Mesh.TriangleCount; };
            bool ok = rr.Apply();
            o.WriteLine($"stop={rr.ClusterStop} tried={rr.Clusters.Count} counted={rr.ClusterCountedWork}");
            Assert.False(ok);
            Assert.Equal(MeshRobustRepair.ClusterStops.WorkCap, rr.ClusterStop);
            Assert.Equal(2, rr.Clusters.Count);
            Assert.Equal(0, rr.ClusterCount);
            // the count: winding evaluations plus 10 per result triangle, summed over the clusters tried
            Assert.Equal(counted, rr.ClusterCountedWork);
            Assert.True(rr.ClusterCountedWork > 40000);
            // the octree nodes of the clusters' solidifies are part of it (passed up from the contour)
            Assert.True(nodes > 1000, "nodes " + nodes);
            var without = CappedPlates(new DMesh3(scene), true);
            without.Apply();
            Assert.Equal(without.ResultReason, rr.ResultReason);
            Assert.Equal("", Invariance.Difference(without.Mesh, rr.Mesh));
            // the default bound is not reached by the 4 parts
            var free = PlateRr(new DMesh3(scene));
            Assert.True(free.Apply());
            Assert.Equal(4, free.ClusterCount);
            Assert.True(free.ClusterCountedWork < MeshRobustRepair.MaxClusterCountedWork);
        }

        [Fact]
        public void AFailedCluster_StopsAsNotRepaired_AlsoAboveTheCountedBound()
        {
            // review N2 of #2007: which stop wins: the nested cubes (NestingAmbiguous alone) are the first cluster; with the counted bound at 1 the
            // cluster is both failed and above the bound, and the stop is ClusterNotRepaired (the bound is checked only for a repaired cluster)
            var rr = new MeshRobustRepair(NestedCubesAndSphere()) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 32 };
            rr.MaxClusterCountedWorkForTests = 1;
            Assert.False(rr.Apply());
            Assert.Equal(MeshRobustRepair.ClusterStops.ClusterNotRepaired, rr.ClusterStop);
            Assert.Single(rr.Clusters);
            Assert.True(rr.ClusterCountedWork > 1);
        }

        [Fact]
        public void CountedWork_ExactResolvePath_100PerTriangle()
        {
            // a cluster repaired by the exact resolve counts 100 per result triangle (no solidify): its cost per unit in the range of the solidify's
            var rr = new MeshRobustRepair(MeshRobustRepairFarPartSolidifyTests.PlatePart(100, Vector3d.Zero));
            Assert.True(rr.Apply());
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, rr.ResultPath);
            Assert.Null(rr.Solidify);
            Assert.Equal(100L * rr.Mesh.TriangleCount, rr.counted_work());
        }

        public static IEnumerable<object[]> ExactSimilarities() => Similarity.All().Where(x => x.IsExact).Select(x => new object[] { x.Name });

        // the capped plate scene repaired once: its stop and counted work (computed once for the cases below)
        static readonly Lazy<(MeshRobustRepair.ClusterStops stop, long counted, int tried)> CappedReference = new Lazy<(MeshRobustRepair.ClusterStops, long, int)>(() => {
            var r = CappedPlates(MeshRobustRepairFarPartSolidifyTests.PlateScene(4));
            r.Apply();
            return (r.ClusterStop, r.ClusterCountedWork, r.Clusters.Count);
        });

        [Theory]
        [MemberData(nameof(ExactSimilarities))]
        public void CountedWork_Deterministic_At2PowKScales(string similarity)
        {
            // integer counts in cluster order (the octree nodes, not the evaluations, which follow the thread schedule): the same at every 2^k scale
            var b = CappedPlates(Invariance.Transformed(MeshRobustRepairFarPartSolidifyTests.PlateScene(4), Similarity.ByName(similarity)));
            b.Apply();
            Assert.Equal(CappedReference.Value.stop, b.ClusterStop);
            Assert.Equal(CappedReference.Value.counted, b.ClusterCountedWork);
            Assert.Equal(CappedReference.Value.tried, b.Clusters.Count);
        }

        [Fact]
        public void CountedWork_Deterministic_Twice()
        {
            var a = CappedPlates(MeshRobustRepairFarPartSolidifyTests.PlateScene(4));
            a.Apply();
            long first = a.ClusterCountedWork;
            a.Mesh = MeshRobustRepairFarPartSolidifyTests.PlateScene(4);
            a.Apply();
            Assert.Equal(first, a.ClusterCountedWork);
            Assert.Equal(MeshRobustRepair.ClusterStops.WorkCap, a.ClusterStop);
        }

        [Fact]
        public void PredictedWork_IsResolutionSquaredTimesAreaOverDiagonalSquared()
        {
            // a unit cube (area 6, diagonal sqrt(3)) and a cube of half size 2 (area 96, diagonal 4 sqrt(3)): 2 R^2 each
            DMesh3 a = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5), b = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(10, 0, 0), 2);
            Assert.Equal(4.0 * 16 * 16, MeshRobustRepairClusters.PredictedWork(new List<DMesh3> { a, b }, 16), 9);
        }

        [Fact]
        public void CancelDuringTheClusters_Cancelled()
        {
            // the whole attempt makes a fixed number of CancelF calls (deterministic); cancelling a few calls after it lands in the first cluster
            int calls = 0;
            var probe = PlateRr(MeshRobustRepairFarPartSolidifyTests.PlateScene(2));
            probe.NoClusterRepair = true;
            probe.CancelF = () => { System.Threading.Interlocked.Increment(ref calls); return false; };
            probe.Apply();
            int whole = calls;
            calls = 0;
            var rr = PlateRr(MeshRobustRepairFarPartSolidifyTests.PlateScene(2));
            rr.CancelF = () => System.Threading.Interlocked.Increment(ref calls) > whole + 3;
            Assert.False(rr.Apply());
            Assert.Equal(MeshRobustRepair.ClusterStops.Cancelled, rr.ClusterStop);
            Assert.Equal(0, rr.ClusterCount);
        }

        [Fact]
        public void CountedWork_OfAnInstance_IncludesItsClusters()
        {
            // what a cluster adds to the count of the instance that split it: its solidify's octree nodes, 10 per result triangle and the count of
            // its own clusters (here this instance after a per-cluster repair: its whole attempt's solidify, the union, the clusters' count)
            var rr = new MeshRobustRepair(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150)) { RepairF = x => new DMesh3(x), ExactResolve = false };
            Assert.True(rr.Apply());
            Assert.True(rr.ClusterCountedWork > 0);
            Assert.Equal(rr.Solidify.WindingNodes + 10L * rr.Mesh.TriangleCount + rr.ClusterCountedWork, rr.counted_work());
            // a copy for a cluster starts with nothing counted
            Assert.Equal(0, rr.cluster_instance(MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5)).ClusterCountedWork);
        }

        [Fact]
        public void ClusterInstance_FreshSettingsOfItsOwn()
        {
            // the copy measures nothing for the union (this instance does), keeps its own per-cluster repair (as the cluster alone) and has the
            // pass-through on, also where this instance repairs as a whole after its pass-through fell back
            var rr = new MeshRobustRepair(new DMesh3()) { MeasureResultVolumeIoU = true, MeasureLostArea = true };
            rr.PassThroughOffForTests = true;
            MeshRobustRepair c = rr.cluster_instance(MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5));
            Assert.False(c.MeasureResultVolumeIoU);
            Assert.False(c.MeasureLostArea);
            Assert.False(c.NoClusterRepair);
            Assert.False(c.PassThroughOffForTests);
            Assert.NotSame(rr.PhaseMilliseconds, c.PhaseMilliseconds);
            Assert.NotSame(rr.ExactResolveSelfIntersections, c.ExactResolveSelfIntersections);
            // and the instance itself is unchanged
            Assert.True(rr.MeasureResultVolumeIoU);
            Assert.True(rr.PassThroughOffForTests);
        }

        [Fact]
        public void RepairAsAWhole_AfterClusters_ClearsTheirReports_KeepsTheCountedWork()
        {
            // review N1 of #2007: a repair as a whole after a per-cluster one within one Apply() (the fallback of the pass-through) reports no
            // clusters, but the work counted so far stays (it bounds the clusters of the whole Apply()). #1882's scene at resolution 32 (cheaper)
            var rr = new MeshRobustRepair(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150)) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 32 };
            Assert.True(rr.Apply());
            Assert.Equal(2, rr.ClusterCount);
            long counted = rr.ClusterCountedWork;
            Assert.True(counted > 0);
            rr.Mesh = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5);
            rr.Mesh.RemoveTriangle(3, true, false);
            Assert.True(rr.ApplyCheckedWholeForTests());
            Assert.Equal(0, rr.ClusterCount);
            Assert.Empty(rr.Clusters);
            Assert.Equal(MeshRobustRepair.ClusterStops.None, rr.ClusterStop);
            Assert.Equal(counted, rr.ClusterCountedWork);
        }

        [Fact]
        public void Reuse_ACleanInputAfterClusters_ReportsNone()
        {
            // a clean input is returned as it is (the pass-through of the whole, before any stage): the reports of the clusters of the Apply()
            // before are not kept
            var rr = PlateRr(MeshRobustRepairFarPartSolidifyTests.PlateScene(2));
            Assert.True(rr.Apply());
            Assert.Equal(2, rr.ClusterCount);
            rr.Mesh = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5);
            Assert.True(rr.Apply());
            Assert.Equal(MeshRobustRepair.ResultPaths.PassThrough, rr.ResultPath);
            Assert.Equal(0, rr.ClusterCount);
            Assert.Empty(rr.Clusters);
        }

        [Fact]
        public void LostAreaTolerance_FromTheClusters()
        {
            // review N2 of #2007: with clusters, the stage term of MeasureLostArea is the largest over the clusters (the sphere's solidify cell,
            // about 0.03), not that of the attempt as a whole (its cell of about 1.2 on the scene's 150 units)
            var rr = new MeshRobustRepair(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150)) { RepairF = x => new DMesh3(x), ExactResolve = false, MeasureLostArea = true };
            Assert.True(rr.Apply());
            Assert.Equal(2, rr.ClusterCount);
            o.WriteLine($"tolerance={rr.UsedLostAreaTolerance} whole cell={rr.Solidify.UsedCellSize}");
            Assert.True(rr.UsedLostAreaTolerance < 0.1, "tolerance " + rr.UsedLostAreaTolerance);
            Assert.True(rr.Solidify.UsedCellSize > 1);
        }

        [Fact]
        public void SeamOff_TheWholeOutcomeAsBefore()
        {
            var rr = PlateRr(MeshRobustRepairFarPartSolidifyTests.PlateScene(2));
            rr.NoClusterRepair = true;
            Assert.False(rr.Apply());
            Assert.Equal(0, rr.ClusterCount);
            Assert.Empty(rr.Clusters);
        }

        // an outer cube around an inner cube oriented outward at x = 150 (alone: NestingAmbiguous), and an open sphere at the origin
        static DMesh3 NestedCubesAndSphere()
        {
            DMesh3 scene = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(150, 0, 0), 1.0);
            MeshEditor.Append(scene, MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(150, 0, 0), 0.4));
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            sphere.RemoveTriangle(5, true, false);
            MeshEditor.Append(scene, sphere);
            return scene;
        }

        [Fact]
        public void AClusterThatFails_TheWholeOutcomeIsKept()
        {
            // an outer cube around an inner cube oriented outward (alone: NestingAmbiguous, Apply() false) far from an open sphere: the whole is
            // refused, the nested cubes fail on their own, so the outcome of the whole stays, the same as without the per-cluster repair
            DMesh3 scene = NestedCubesAndSphere();
            Func<bool, MeshRobustRepair> run = (off) => {
                var r = new MeshRobustRepair(new DMesh3(scene)) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 32, NoClusterRepair = off };
                r.Apply();
                return r;
            };
            MeshRobustRepair with = run(false), without = run(true);
            o.WriteLine($"with: reason='{with.ResultReason}' clusters={with.ClusterCount} tried={with.Clusters.Count} {string.Join(",", with.Clusters.Select(c => c.Repaired + ":" + c.ResultReason))}");
            Assert.Equal(0, with.ClusterCount);
            Assert.NotEmpty(with.Clusters);
            Assert.False(with.Clusters.Last().Repaired);
            Assert.Equal(without.ResultReason, with.ResultReason);
            Assert.Equal(without.ResultPath, with.ResultPath);
            Assert.Equal("", Invariance.Difference(without.Mesh, with.Mesh));
        }

        public static IEnumerable<object[]> Similarities() => Similarity.Names();

        [Theory]
        [MemberData(nameof(Similarities))]
        public void Decision_InvariantOverSimilarities(string similarity)
        {
            DMesh3 scene = MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150);
            var refRr = new MeshRobustRepair(new DMesh3(scene)) { RepairF = x => new DMesh3(x), ExactResolve = false };
            bool refOk = refRr.Apply();
            Similarity s = Similarity.ByName(similarity);
            var rr = new MeshRobustRepair(Invariance.Transformed(scene, s)) { RepairF = x => new DMesh3(x), ExactResolve = false };
            bool ok = rr.Apply();
            Assert.Equal(refOk, ok);
            Assert.Equal(refRr.ClusterCount, rr.ClusterCount);
            Assert.Equal(refRr.ResultPath, rr.ResultPath);
            Assert.Equal(refRr.ResultReason, rr.ResultReason);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(refRr.Mesh, Invariance.MappedBack(rr.Mesh, s)));
        }

        [Fact]
        public void Reuse_TwiceGivesTheSameResult()
        {
            DMesh3 scene = MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150);
            var rr = new MeshRobustRepair(new DMesh3(scene)) { RepairF = x => new DMesh3(x), ExactResolve = false };
            Assert.True(rr.Apply());
            DMesh3 first = rr.Mesh;
            int clusters = rr.ClusterCount;
            rr.Mesh = new DMesh3(scene);
            Assert.True(rr.Apply());
            Assert.Equal(clusters, rr.ClusterCount);
            Assert.Equal(2, rr.Clusters.Count);
            Assert.Equal("", Invariance.Difference(first, rr.Mesh));
            // a repair as a whole after it reports no clusters
            rr.Mesh = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5);
            Assert.True(rr.Apply());
            Assert.Equal(0, rr.ClusterCount);
            Assert.Empty(rr.Clusters);
        }

        [Fact]
        public void Split_ClustersInOrder_Compact_AndBounds()
        {
            DMesh3 a = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5), b = BoxCluster(10);
            DMesh3 scene = new DMesh3(a);
            MeshEditor.Append(scene, b);
            List<DMesh3> clusters = MeshRobustRepairClusters.Split(scene);
            Assert.Equal(2, clusters.Count);
            Assert.Equal("", Invariance.Difference(new DMesh3(a, true), clusters[0]));
            Assert.Equal("", Invariance.Difference(new DMesh3(b, true), clusters[1]));
            // one cluster: none
            Assert.Null(MeshRobustRepairClusters.Split(a));
            // 64 clusters: split; 65: none (the bound, a literal here)
            Func<int, DMesh3> cubes = k => {
                DMesh3 many = new DMesh3();
                for (int i = 0; i < k; ++i)
                    MeshEditor.Append(many, MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(3 * i, 0, 0), 0.5));
                return many;
            };
            Assert.Equal(64, MeshRobustRepairClusters.Split(cubes(64)).Count);
            Assert.Null(MeshRobustRepairClusters.Split(cubes(65)));
            // two cubes 0.001 apart: their boxes do not meet, their boxes padded by 1e-3 of their diagonals (0.0017) do: one cluster
            DMesh3 near = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5);
            MeshEditor.Append(near, MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(1.001, 0, 0), 0.5));
            Assert.Null(MeshRobustRepairClusters.Split(near));
            DMesh3 apart = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5);
            MeshEditor.Append(apart, MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(1.004, 0, 0), 0.5));
            Assert.Equal(2, MeshRobustRepairClusters.Split(apart).Count);
        }
    }
}
