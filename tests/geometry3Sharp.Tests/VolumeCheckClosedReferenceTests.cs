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
    /// #1932: the reference of the volume check (WindingContouring.OrientedCopy) is reversed as a whole by its signed volume, which far open parts can
    /// dominate; the closed solids then come out inside out, no sample lies in the input's solid, and the check took "no solid" for "accepted"
    /// (NaN) although the input has closed volume. Now, where the reference has no solid but the input has closed components of nonzero volume,
    /// the check measures against the closed components alone (each outward unless a cavity by nesting). Uses only API of master.
    /// </summary>
    public class VolumeCheckClosedReferenceTests
    {
        readonly ITestOutputHelper o;
        public VolumeCheckClosedReferenceTests(ITestOutputHelper output) { o = output; }

        // a part: 4 rotated thin boxes, 3 closed and 1 open (one triangle removed), at x = index * spacing
        static DMesh3 Part(int seed, bool open = true)
        {
            var rnd = new Random(seed);
            DMesh3 m = new DMesh3();
            for (int i = 0; i < 4; ++i) {
                var c = new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble());
                var e = new Vector3d(0.3 + 0.2 * rnd.NextDouble(), 0.02 + 0.03 * rnd.NextDouble(), 0.3);
                var b = new TrivialBox3Generator() { Box = new Box3d(c, e) }.Generate().MakeDMesh();
                var axis = new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5).Normalized;
                MeshTransforms.Rotate(b, c, PortableMath.AxisAngleD(axis, 360 * rnd.NextDouble()));
                MeshEditor.Append(m, b);
            }
            if (open)
                m.RemoveTriangle(3, true, false);
            return m;
        }

        static DMesh3 Parts(int n, double spacing, bool open = true)
        {
            var m = new DMesh3();
            for (int i = 0; i < n; ++i) {
                var p = Part(1 + i, open);
                MeshTransforms.Translate(p, new Vector3d(i * spacing, 0, 0));
                MeshEditor.Append(m, p);
            }
            return m;
        }

        static bool IsClosedComponent(DMesh3 m, int[] tris) => tris.All(t => {
            Index3i te = m.GetTriEdges(t);
            return !m.IsBoundaryEdge(te.a) && !m.IsBoundaryEdge(te.b) && !m.IsBoundaryEdge(te.c);
        });

        static List<int[]> Components(DMesh3 m)
        {
            var comps = new MeshConnectedComponents(m);
            comps.FindConnectedT();
            return comps.Components.Select(c => c.Indices).ToList();
        }

        // the clean but wrong result: the closed components shrunk to 40 % about their centres (volume 6.4 %), the open ones dropped
        static DMesh3 ShrunkClosed(DMesh3 s)
        {
            var r = new DMesh3(s);
            foreach (int[] c in Components(r)) {
                if (!IsClosedComponent(r, c)) {
                    foreach (int t in c) r.RemoveTriangle(t, true, false);
                    continue;
                }
                var box = AxisAlignedBox3d.Empty;
                var vs = new HashSet<int>();
                foreach (int t in c) {
                    box.Contain(r.GetTriBounds(t));
                    Index3i tv = r.GetTriangle(t);
                    vs.Add(tv.a); vs.Add(tv.b); vs.Add(tv.c);
                }
                Vector3d ctr = box.Center;
                foreach (int v in vs) r.SetVertex(v, ctr + 0.4 * (r.GetVertex(v) - ctr));
            }
            return new DMesh3(r, true);
        }

        // the closed components only
        static DMesh3 ClosedOnly(DMesh3 s)
        {
            var r = new DMesh3(s);
            foreach (int[] c in Components(r))
                if (!IsClosedComponent(r, c))
                    foreach (int t in c) r.RemoveTriangle(t, true, false);
            return new DMesh3(r, true);
        }

        static double ClosedVolume(DMesh3 m) => ResultChecks.Volume(ClosedOnly(m));

        static DMesh3 Reversed(DMesh3 m)
        {
            var r = new DMesh3(m, true);
            r.ReverseOrientation(false);
            return r;
        }

        internal static DMesh3 Join(params DMesh3[] parts)
        {
            var m = new DMesh3();
            foreach (DMesh3 p in parts) MeshEditor.Append(m, p);
            return m;
        }

        static DMesh3 BoxAt(Vector3d c, double h) => MeshRobustRepairCoarseWrapGuardTests.Box(c, h);

        static DMesh3 OpenSphere(double radius)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { EdgeVertices = 12, Radius = radius }.Generate().MakeDMesh();
            foreach (int t in m.TriangleIndices().OrderByDescending(t => m.GetTriCentroid(t).z).ThenBy(t => t).Take(2).ToArray())
                m.RemoveTriangle(t);
            return m;
        }

        static DMesh3 ClosedSphere(double radius, bool inverted)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { EdgeVertices = 12, Radius = radius }.Generate().MakeDMesh();
            if (inverted) m.ReverseOrientation(false);
            return m;
        }

        // a square sheet in the plane x = x0 (area 4) facing +x or -x
        internal static DMesh3 Sheet(double x0, bool facePlusX)
        {
            var sheet = new DMesh3();
            int a = sheet.AppendVertex(new Vector3d(x0, -1, -1)), b = sheet.AppendVertex(new Vector3d(x0, 1, -1));
            int c = sheet.AppendVertex(new Vector3d(x0, 1, 1)), d = sheet.AppendVertex(new Vector3d(x0, -1, 1));
            sheet.AppendTriangle(a, b, c);
            sheet.AppendTriangle(a, c, d);
            if (!facePlusX) sheet.ReverseOrientation(false);
            return sheet;
        }

        static MeshFidelityMetrics Fidelity(DMesh3 reference, DMesh3 mesh) =>
            new MeshFidelityMetrics(reference, mesh) { SurfaceSamples = 2000, EdgeSamples = 500, VolumeSamples = 20000 };

        // ---- the reproducer ----

        [Theory]
        [InlineData(2)]
        [InlineData(8)]
        public void FarParts_VolumeIoUAtLeast_IsReal_AndRefuses(int n)
        {
            DMesh3 scene = Parts(n, 40);
            DMesh3 wrong = ShrunkClosed(scene);
            bool ok = MeshRepairMetrics.VolumeIoUAtLeast(scene, wrong, 0.99, out double iou);
            Assert.False(double.IsNaN(iou));
            Assert.InRange(iou, 0.0, 0.2);          // 6.4 % of the volume (the open boxes are dropped too)
            Assert.False(ok);
        }

        [Theory]
        [InlineData(2)]
        [InlineData(8)]
        public void FarParts_VolumeIoU_IsReal(int n)
        {
            DMesh3 scene = Parts(n, 40);
            double iou = MeshRepairMetrics.VolumeIoU(scene, ShrunkClosed(scene), out double missing, out double extra);
            Assert.False(double.IsNaN(iou));
            Assert.InRange(iou, 0.0, 0.2);
            Assert.False(double.IsNaN(missing));
            Assert.InRange(missing, 0.8, 1.0);
            // (#1994: the scene is oriented right, so the reference has the solid of its open boxes as well, there is no fallback and the extra volume
            // of the result is judged: none, the shrunk boxes lie inside the scene's solid. Before: NaN, "not judged in the fallback")
            Assert.False(double.IsNaN(extra));
            Assert.InRange(extra, 0.0, 0.01);
        }

        [Theory]
        [InlineData(2)]
        [InlineData(8)]
        public void FarParts_AgreeWithTheClosedComponentsAlone(int n)
        {
            // the value equals that against the closed components as a mesh of their own (outward), which has no open part to decide a sign
            DMesh3 scene = Parts(n, 40);
            DMesh3 wrong = ShrunkClosed(scene);
            DMesh3 closed = ClosedOnly(scene);
            Assert.True(ClosedVolume(scene) > 0);
            MeshRepairMetrics.VolumeIoUAtLeast(scene, wrong, 0.99, out double iou);
            MeshRepairMetrics.VolumeIoUAtLeast(closed, wrong, 0.99, out double alone);
            // (early answers: the estimates of the samples used, not equal)
            Assert.InRange(iou, 0.0, 0.2);
            Assert.InRange(alone, 0.0, 0.2);
        }

        [Theory]
        [InlineData(2)]
        [InlineData(8)]
        public void FarParts_RepairF_IsNotAccepted_ByTheStagedCheck(int n)
        {
            // what MeshRobustRepair.Apply() asks of a stage's result: the shrunk closed boxes (RepairF) are refused, the unshrunk ones accepted
            DMesh3 scene = Parts(n, 40);
            var rr = new MeshRobustRepair(new DMesh3(scene)) { RepairF = x => ShrunkClosed(x), ExactResolve = false };
            DMesh3 stage = rr.RepairF(new DMesh3(scene));
            Assert.True(ResultChecks.Volume(stage) < 0.1 * ClosedVolume(scene));
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, stage, 0.99, out double iou));
            Assert.False(double.IsNaN(iou));
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(scene, ClosedOnly(scene), 0.5, out double good));
            Assert.InRange(good, 0.5, 1.0);
        }

        [Fact]
        public void FarParts_Apply_DoesNotTakeTheShrunkResult()
        {
            DMesh3 scene = Parts(2, 40);
            double closedVolume = ClosedVolume(scene);
            double wrongVolume = ResultChecks.Volume(ShrunkClosed(scene));
            var rr = new MeshRobustRepair(new DMesh3(scene)) { RepairF = x => ShrunkClosed(x), ExactResolve = false };
            bool ok = rr.Apply();
            // either a refusal or a fallback that names the volume; never the shrunk result taken without a word
            Assert.False(ok && rr.FallbackReason == "");
            if (ok) {
                Assert.Contains("volume differs", rr.FallbackReason);
                Assert.True(ResultChecks.Volume(rr.Mesh) > 2 * wrongVolume, "volume " + ResultChecks.Volume(rr.Mesh) + " of " + closedVolume);
                Assert.Equal("", MeshRobustRepair.NotCleanReason(rr.Mesh));       // (closed, manifold, finite)
            }
        }

        [Fact]
        public void NearParts_AlreadyCaught_Unchanged()
        {
            // (the reference has a solid here: this path is not the fallback)
            DMesh3 scene = Parts(2, 3);
            DMesh3 wrong = ShrunkClosed(scene);
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, wrong, 0.99, out double iou));
            Assert.InRange(iou, 0.0, 0.1);
            double again;
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, wrong, 0.99, out again));
            Assert.Equal(BitConverter.DoubleToInt64Bits(iou), BitConverter.DoubleToInt64Bits(again));
            double full = MeshRepairMetrics.VolumeIoU(scene, wrong, out double missing, out double extra);
            Assert.InRange(full, 0.0, 0.1);
            Assert.False(double.IsNaN(extra));      // (the fallback does not judge the extra volume: it was not taken)
        }

        // ---- MeshFidelityMetrics ----

        [Theory]
        [InlineData(2, false)]
        [InlineData(2, true)]
        [InlineData(8, false)]
        public void Fidelity_FarParts_VolumeMissing_IsReal(int n, bool insideOut)
        {
            // the reference with its closed solids inside out as a whole (the flux of its open parts): what the mesh lacks of the closed parts is
            // reported (the IoUs stay as they were: extra volume is not judged against the closed parts alone)
            DMesh3 input = Parts(n, 40);
            DMesh3 reference = insideOut ? Reversed(input) : input;
            var fSame = Fidelity(reference, ClosedOnly(input));
            Assert.True(fSame.Compute());
            // (#1994: what the closed boxes alone lack of the scene's solid is its open boxes, 0.255 of it: 1 - 0.2128 / 0.2839 = 0.25. Before: 0, the
            // open boxes did not count. n = 8: 32 components, where the strata of #2005 take over from the sparse region samples)
            Assert.InRange(fSame.VolumeMissing, 0.2, 0.3);
            var fShrunk = Fidelity(reference, ShrunkClosed(input));
            Assert.True(fShrunk.Compute());
            Assert.InRange(fShrunk.VolumeMissing, 0.8, 1.0);
        }

        [Fact]
        public void Fidelity_FarParts_ParallelEqualsSerial()
        {
            DMesh3 input = Parts(2, 40);
            DMesh3 shrunk = ShrunkClosed(input);
            var fp = Fidelity(input, shrunk);
            var fs = Fidelity(input, shrunk);
            fs.Parallel = false;
            Assert.True(fp.Compute());
            Assert.True(fs.Compute());
            Assert.InRange(fp.VolumeMissing, 0.8, 1.0);
            Assert.Equal(BitConverter.DoubleToInt64Bits(fp.VolumeMissing), BitConverter.DoubleToInt64Bits(fs.VolumeMissing));
        }

        [Fact]
        public void Fidelity_FarParts_MatchesTheRepairMetric()
        {
            DMesh3 input = Parts(2, 40);
            DMesh3 shrunk = ShrunkClosed(input);
            var f = Fidelity(input, shrunk);
            Assert.True(f.Compute());
            double iou = MeshRepairMetrics.VolumeIoU(input, shrunk, out double missing, out double extra);
            Assert.InRange(Math.Abs(f.VolumeMissing - missing), 0, 0.03);
            Assert.InRange(1 - missing - iou, -1e-12, 1e-12);
        }

        [Fact]
        public void Fidelity_ComputeTwice_GivesTheSameValues()
        {
            DMesh3 input = Parts(2, 40);
            var f = Fidelity(input, ShrunkClosed(input));
            Assert.True(f.Compute());
            double iou = f.VolumeIoU, outer = f.OuterVolumeIoU, missing = f.VolumeMissing, extra = f.VolumeExtra;
            Assert.InRange(missing, 0.8, 1.0);
            Assert.True(f.Compute());
            Assert.Equal(BitConverter.DoubleToInt64Bits(iou), BitConverter.DoubleToInt64Bits(f.VolumeIoU));
            Assert.Equal(BitConverter.DoubleToInt64Bits(outer), BitConverter.DoubleToInt64Bits(f.OuterVolumeIoU));
            Assert.Equal(missing, f.VolumeMissing);
            Assert.Equal(BitConverter.DoubleToInt64Bits(extra), BitConverter.DoubleToInt64Bits(f.VolumeExtra));
        }

        [Fact]
        public void Fidelity_NearParts_Unchanged()
        {
            DMesh3 scene = Parts(2, 3);
            var f = Fidelity(scene, ShrunkClosed(scene));
            Assert.True(f.Compute());
            Assert.InRange(f.VolumeIoU, 0.0, 0.2);
        }

        // ---- the cases that stay as they are ----

        [Fact]
        public void SingleOpenSheet_StaysNaNAndAccepted()
        {
            DMesh3 sheet = Join(Sheet(0, true));
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(sheet, BoxAt(Vector3d.Zero, 1), 0.99, out double iou));
            Assert.True(double.IsNaN(iou));
            double v = MeshRepairMetrics.VolumeIoU(sheet, BoxAt(Vector3d.Zero, 1), out double missing, out double extra);
            Assert.True(double.IsNaN(v));
            var f = Fidelity(sheet, BoxAt(Vector3d.Zero, 1));
            Assert.True(f.Compute());
            Assert.True(double.IsNaN(f.VolumeIoU));
        }

        [Fact]
        public void OpenSheetsOnly_NoClosedComponent_NoSolid_IsNaNAndAccepted()
        {
            // #1994: two sheets that face each other (normals into the gap, an inside-out slab) enclose no volume: the capped volume is 0 (each sheet is planar), so
            // the tie keeps the orientation as given, the winding number next to a sheet is -0.5, there is no solid and the answer is the documented one for an
            // input without a solid, NaN and accepted. On master the flux of the sheets (relative to the center, -80/3) reversed the whole into an outward slab, a sample
            // next to a sheet then has winding number 0.5, has_solid took the 0.5 of a sheet for a solid and the answer was 0 (refused): that decision was made by the
            // origin and the has_solid artifact, not by a volume.
            DMesh3 sheets = Join(Sheet(0, true), Sheet(60, false));
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(sheets, BoxAt(Vector3d.Zero, 1), 0.99, out double iou));
            Assert.True(double.IsNaN(iou));
        }

        [Fact]
        public void OpenSheetsOnly_FacingOutward_AreAsOnMaster()
        {
            // the pair as given the other way round (normals away from the gap): kept as given, as on master (its flux was positive, not reversed); the
            // sample next to a sheet has winding number 0.5, which has_solid takes for a solid: refused with 0, as before (a has_solid artifact, not touched here)
            DMesh3 sheets = Join(Sheet(0, false), Sheet(60, true));
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(sheets, BoxAt(Vector3d.Zero, 1), 0.99, out double iou));
            Assert.Equal(0, iou);
        }

        [Fact]
        public void CavityOfAnOpenShell_IsStillACavity()
        {
            // the open (nearly closed) shell encloses an inside-out cavity: the reference has a solid (the wall), so the fallback is not taken
            DMesh3 input = Join(OpenSphere(1), ClosedSphere(0.5, true));
            DMesh3 result = Join(ClosedSphere(1, false), ClosedSphere(0.5, true));
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(input, result, 0.99, out double iou));
            Assert.InRange(iou, 0.99, 1.0);
            Assert.True(MeshRepairMetrics.VolumeIoU(input, result, out double missing, out double extra) > 0.99);
            // a filled cavity is not the same solid
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(input, ClosedSphere(1, false), 0.99, out double filled));
            Assert.InRange(filled, 0.5, 0.95);
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(1e5)]
        public void CorrectClosedMesh_FarFromTheOrigin_Unchanged(double offset)
        {
            DMesh3 box = BoxAt(new Vector3d(offset, -offset, 2 * offset), 0.5);
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(box, new DMesh3(box), 0.99, out double iou));
            Assert.InRange(iou, 0.99, 1.0);
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(box, BoxAt(new Vector3d(offset, -offset, 2 * offset), 0.25), 0.99, out double small));
            Assert.InRange(small, 0.0, 0.2);
            // an inside-out input is read as its solid (OrientedCopy)
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(Reversed(box), box, 0.99, out double inside));
            Assert.InRange(inside, 0.99, 1.0);
        }

        [Theory]
        [InlineData(2.0, 0.6)]
        [InlineData(1.8, 0.75)]
        public void InsideOutOpenSphereAndClosedBox_BoxOnlyResultIsNotTheSolid(double dx, double h)
        {
            // the whole input is inside out; the open sphere and the box are its solids
            DMesh3 outward = Join(OpenSphere(1), BoxAt(new Vector3d(dx, 0, 0), h));
            DMesh3 input = Reversed(outward);
            DMesh3 boxOnly = BoxAt(new Vector3d(dx, 0, 0), h);
            bool ok = MeshRepairMetrics.VolumeIoUAtLeast(input, boxOnly, 0.9, out double iou);
            o.WriteLine("inside-out open sphere + box dx {0}: ok {1}, iou {2:R}", dx, ok, iou);
            Assert.False(ok);
            Assert.InRange(iou, 0.0, 0.8);
        }

        [Fact]
        public void InsideOutOpenSphereAndClosedBox_IsNotTheFallbackPath()
        {
            // OrientedCopy reads the open sphere as a solid and leaves the box inside out: the reference has a solid, so this is not the NaN
            // path and the check is not changed by #1932 (what it says of the box is a limit of OrientedCopy, which this fix does not touch).
            // Only that the answers are repeatable and that the fidelity reference, reversed as a whole, is outward.
            DMesh3 outward = Join(OpenSphere(1), BoxAt(new Vector3d(2, 0, 0), 0.6));
            DMesh3 input = Reversed(outward);
            bool ok1 = MeshRepairMetrics.VolumeIoUAtLeast(input, outward, 0.9, out double iou1);
            bool ok2 = MeshRepairMetrics.VolumeIoUAtLeast(input, outward, 0.9, out double iou2);
            Assert.Equal(ok1, ok2);
            Assert.Equal(BitConverter.DoubleToInt64Bits(iou1), BitConverter.DoubleToInt64Bits(iou2));
            MeshRepairMetrics.VolumeIoU(input, outward, out double missing, out double extra);
            Assert.False(double.IsNaN(extra));
            var f = Fidelity(input, outward);
            Assert.True(f.Compute());
            Assert.InRange(f.VolumeIoU, 0.9, 1.0);
        }

        // the fallback reference alone: a closed solid and a cavity of it, next to far open sheets that turn the whole inside out
        [Fact]
        public void ClosedHollowSolid_AndFarSheets_TheCavityIsRespected()
        {
            // a hollow ball (outer r = 1, cavity 0.5) and a far sheet facing the origin: the flux of the sheet decides the sign of the whole
            DMesh3 hollow = Join(ClosedSphere(1, false), ClosedSphere(0.5, true));
            DMesh3 scene = Join(hollow, Sheet(60, false));
            DMesh3 filled = ClosedSphere(1, false);
            // the result with the cavity is the same solid, the filled ball is not (the cavity is 12.5 % of the ball)
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(scene, hollow, 0.98, out double same, samples: 20000));
            Assert.InRange(same, 0.98, 1.0);
            // (one that lacks the wall is refused as well)
            // (#1994: the scene is oriented right, the cavity is 12.5 % of the ball: a result that fills it has that much extra volume, which is judged now: refused.
            // Before, the far sheet turned the whole inside out, and extra volume was not judged)
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, filled, 0.98, out double fill, samples: 20000));
            Assert.InRange(fill, 0.8, 0.95);
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, ClosedSphere(0.7, false), 0.98, out double thin, samples: 20000));
            var f = Fidelity(scene, hollow);
            Assert.True(f.Compute());
            Assert.True(double.IsNaN(f.VolumeIoU) ? f.VolumeMissing < 0.03 : f.VolumeIoU > 0.97);
        }

        // ---- the property: the fallback refuses only where the closed parts' solid is really missing from the result ----

        static DMesh3 Outward(params DMesh3[] parts) => Join(parts);

        static bool Accepts(DMesh3 scene, DMesh3 result, double min = 0.9) => MeshRepairMetrics.VolumeIoUAtLeast(scene, result, min, out double iou, samples: 20000);

        [Theory]
        [InlineData(2)]
        [InlineData(8)]
        public void FarParts_FullyClosedResult_IsAccepted(int n)
        {
            // B1: a correct repair closes the open boxes; the closed box is extra volume against the closed parts, not a difference
            DMesh3 scene = Parts(n, 40);
            DMesh3 repaired = Parts(n, 40, false);
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(scene, repaired, 0.99, out double iou, samples: 20000));
            Assert.False(double.IsNaN(iou));
            Assert.InRange(iou, 0.99, 1.0);
            // (#1994: the open boxes are part of the scene's solid now (before: the scene came out inside out and only its closed boxes counted), so a result
            // that drops them lacks about a quarter of the volume, measured 0.2128 of 0.2839 for n = 2, 0.7393 of 1.0078 for n = 8: refused, IoU 0.745 / 0.757 by VolumeIoU)
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, ClosedOnly(scene), 0.99, out double alone, samples: 20000));
            Assert.InRange(alone, 0.2, 0.85);       // (an early answer: the estimate of the samples used, 0.745 / 0.757 by VolumeIoU)
        }

        [Theory]
        [InlineData(2, 0.28)]
        [InlineData(8, 0.9967)]
        public void FarParts_DefaultApply_IsRepaired(int n, double volume)
        {
            DMesh3 scene = Parts(n, 40);
            var rr = new MeshRobustRepair(new DMesh3(scene));
            Assert.True(rr.Apply());
            Assert.InRange(ResultChecks.Volume(rr.Mesh) / volume, 0.99, 1.01);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(rr.Mesh));       // (closed, manifold, finite)
        }

        // closed parts side by side, as built (outward), then variants of them; a far sheet facing the origin makes the old rule reverse the whole
        static IEnumerable<(string name, DMesh3[] parts)> ClosedPartScenes()
        {
            Func<double, DMesh3> box = x => BoxAt(new Vector3d(x, 0, 0), 0.5);
            yield return ("all closed", new[] { box(0), box(3), box(6) });
            yield return ("inverted", new[] { Reversed(box(0)), Reversed(box(3)), Reversed(box(6)) });
            yield return ("mixed", new[] { box(0), Reversed(box(3)), box(6) });
            // nested: the inner box is a cavity by parity; the result reads it so
            yield return ("nested", new[] { BoxAt(new Vector3d(0, 0, 0), 1.0), Reversed(BoxAt(new Vector3d(0, 0, 0), 0.5)), BoxAt(new Vector3d(6, 0, 0), 1.0) });
            yield return ("touching", new[] { box(0), box(1), box(6) });
            yield return ("crossing", new[] { box(0), BoxAt(new Vector3d(0.5, 0.5, 0), 0.5), box(6) });
        }

        public static IEnumerable<object[]> ClosedPartSceneNames() => new[] { "all closed", "inverted", "mixed", "nested", "touching", "crossing" }.Select(n => new object[] { n });

        [Theory]
        [MemberData(nameof(ClosedPartSceneNames))]
        public void ClosedParts_AndAFarSheet_ACorrectResultIsAccepted_AMissingPartIsRefused(string name)
        {
            var parts = ClosedPartScenes().First(c => c.name == name).parts;
            DMesh3 scene = Join(Join(parts), Sheet(60, false));
            // the result: the closed parts as they are read (inverted ones outward), plus more (the sheet closed to a thin slab, extra volume)
            DMesh3 correct = Join(parts.Select(p => ResultChecks.Volume(p) < 0 && name != "nested" ? Reversed(p) : p).ToArray());
            if (name == "nested")
                correct = Join(parts);
            DMesh3 extra = Join(correct, BoxAt(new Vector3d(20, 0, 0), 0.5));
            Assert.True(Accepts(scene, correct), name + " correct");
            // (#1994: the scene is oriented right, so its reference is the real solid and a box that is not in it is extra volume: judged, refused. Before the
            // far sheet turned the whole inside out and extra volume was not judged)
            Assert.False(Accepts(scene, extra, 0.99), name + " with extra volume");
            // the part at x = 6 missing
            DMesh3 missingFar = Join(parts.Take(parts.Length - 1).Select(p => ResultChecks.Volume(p) < 0 && name != "nested" ? Reversed(p) : p).ToArray());
            Assert.False(Accepts(scene, missingFar), name + " missing part");
        }

        // P6: a nearly closed open sphere as the main body, small closed boxes far away, a far sheet
        [Fact]
        public void OpenSphereSmallFarBoxesAndASheet_TheCorrectRepairIsAccepted()
        {
            DMesh3 scene = Join(OpenSphere(1), BoxAt(new Vector3d(10, 0, 0), 0.1), BoxAt(new Vector3d(-10, 4, 0), 0.1), Sheet(60, false));
            DMesh3 repaired = Join(ClosedSphere(1, false), BoxAt(new Vector3d(10, 0, 0), 0.1), BoxAt(new Vector3d(-10, 4, 0), 0.1));
            Assert.True(Accepts(scene, repaired));
            // a box lost: 0.2 % of the volume. #1994 LOOSENS this check: the reference is the whole solid, the open sphere's included, and a part below 1 - IoU
            // of it (0.9 by default) is not seen by a volume IoU, however it is sampled (the estimate is 0.998); LostComponents is the check for that. Before, the sphere
            // was inside out with the far sheet, the closed boxes alone were the reference and the lost one was a half of it.
            var lost = Join(ClosedSphere(1, false), BoxAt(new Vector3d(10, 0, 0), 0.1));
            Assert.True(Accepts(scene, lost));
            // (the check for it is LostComponents: it flags the lost box, also relative to the largest component)
            Assert.Equal(1, MeshRepairMetrics.LostComponents(scene, lost));
        }

        // P7: an outward open sphere with a closed box inside it, a far box and a sheet: the far box decides, the one inside the open sphere is not judged
        [Fact]
        public void OpenSphereWithABoxInside_AFarBoxAndASheet_TheFarBoxDecides()
        {
            DMesh3 scene = Join(OpenSphere(1), BoxAt(Vector3d.Zero, 0.3), BoxAt(new Vector3d(10, 0, 0), 0.3), Sheet(60, false));
            DMesh3 covering = Join(ClosedSphere(1, false), BoxAt(new Vector3d(10, 0, 0), 0.3));
            DMesh3 missingFar = Join(ClosedSphere(1, false), BoxAt(Vector3d.Zero, 0.3));
            Assert.True(Accepts(scene, covering, 0.5));
            Assert.False(Accepts(scene, missingFar, 0.99));
        }

        // P8: the cavity of an open shell (an inverted closed sphere) and a far sheet: the cavity is not a solid of the closed reference
        [Fact]
        public void CavityOfAnOpenShell_AndAFarSheet_TheHollowResultIsAccepted()
        {
            DMesh3 scene = Join(OpenSphere(1), ClosedSphere(0.9, true), Sheet(60, false));
            DMesh3 hollow = Join(ClosedSphere(1, false), ClosedSphere(0.9, true));
            Assert.True(Accepts(scene, hollow, 0.99));
        }

        // ---- the scaled path and the cached closed reference ----

        [Fact]
        public void ScaledExtent_UsesTheScaledClosedReference()
        {
            DMesh3 scene = Parts(2, 40), wrong = ShrunkClosed(scene);
            double s = Math.Pow(2, -320);
            DMesh3 small = new DMesh3(scene), smallWrong = new DMesh3(wrong);
            MeshTransforms.Scale(small, s);
            MeshTransforms.Scale(smallWrong, s);
            Assert.NotEqual(1.0, MeshRepairMetrics.normalizing_scale(small, smallWrong));
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(small, smallWrong, 0.99, out double iou, samples: 20000));
            Assert.InRange(iou, 0.0, 0.5);
            DMesh3 smallFull = new DMesh3(Parts(2, 40, false));
            MeshTransforms.Scale(smallFull, s);
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(small, smallFull, 0.99, out double ok, samples: 20000));
            Assert.InRange(ok, 0.99, 1.0);
        }

        static DMesh3 ClosedOnlyOf(DMesh3 m) => ClosedOnly(m);

        [Fact]
        public void CachedClosedReference_SameAnswersAsAFreshInstance()
        {
            DMesh3 scene = Parts(2, 40), wrong = ShrunkClosed(scene), good = Parts(2, 40, false);      // (#1994: the open boxes are part of the solid: the good result closes them)
            var shared = new MeshRepairMetrics.SolidReference(scene);
            bool a1 = MeshRepairMetrics.VolumeIoUAtLeast(shared, MeshRepairMetrics.SolidReference.Unoriented(wrong), 0.99, out double i1, 20000);
            bool a2 = MeshRepairMetrics.VolumeIoUAtLeast(shared, MeshRepairMetrics.SolidReference.Unoriented(good), 0.99, out double i2, 20000);
            bool a3 = MeshRepairMetrics.VolumeIoUAtLeast(shared, MeshRepairMetrics.SolidReference.Unoriented(wrong), 0.99, out double i3, 20000);
            bool f1 = MeshRepairMetrics.VolumeIoUAtLeast(new MeshRepairMetrics.SolidReference(scene), MeshRepairMetrics.SolidReference.Unoriented(wrong), 0.99, out double j1, 20000);
            bool f2 = MeshRepairMetrics.VolumeIoUAtLeast(new MeshRepairMetrics.SolidReference(scene), MeshRepairMetrics.SolidReference.Unoriented(good), 0.99, out double j2, 20000);
            Assert.False(a1); Assert.True(a2); Assert.False(a3);
            Assert.Equal((a1, a2), (f1, f2));
            Assert.Equal(BitConverter.DoubleToInt64Bits(i1), BitConverter.DoubleToInt64Bits(j1));
            Assert.Equal(BitConverter.DoubleToInt64Bits(i2), BitConverter.DoubleToInt64Bits(j2));
            Assert.Equal(BitConverter.DoubleToInt64Bits(i1), BitConverter.DoubleToInt64Bits(i3));
        }

        // ---- invariance ----

        [Fact]
        public void Decision_IsInvariantOverSimilarities()
        {
            DMesh3 scene = Parts(2, 40);
            DMesh3 wrong = ShrunkClosed(scene);
            bool ok0 = MeshRepairMetrics.VolumeIoUAtLeast(scene, wrong, 0.99, out double iou0, samples: 20000);
            Assert.False(ok0);
            foreach (Similarity sim in Similarity.All()) {
                bool ok = MeshRepairMetrics.VolumeIoUAtLeast(Invariance.Transformed(scene, sim), Invariance.Transformed(wrong, sim), 0.99, out double iou, samples: 20000);
                Assert.False(ok, sim.Name);
                Assert.False(double.IsNaN(iou), sim.Name);
                if (sim.IsExact)
                    Assert.Equal(BitConverter.DoubleToInt64Bits(iou0), BitConverter.DoubleToInt64Bits(iou));
                else
                    Assert.InRange(iou, 0.0, 0.2);
            }
        }

        [Fact]
        public void Fidelity_Decision_IsInvariantOverSimilarities()
        {
            DMesh3 scene = Parts(2, 40);
            DMesh3 wrong = ShrunkClosed(scene);
            var f0 = Fidelity(scene, wrong);
            Assert.True(f0.Compute());
            foreach (Similarity sim in Similarity.All().Where(s => s.IsExact)) {
                var f = Fidelity(Invariance.Transformed(scene, sim), Invariance.Transformed(wrong, sim));
                Assert.True(f.Compute(), sim.Name);
                Assert.Equal(BitConverter.DoubleToInt64Bits(f0.VolumeMissing), BitConverter.DoubleToInt64Bits(f.VolumeMissing));
                Assert.InRange(f.VolumeMissing, 0.8, 1.0);
            }
        }

        // ---- the sampling of the closed parts ----

        // the closed boxes of Parts(n, 40) as one mesh, and the same without its component i
        static DMesh3 WithoutComponent(DMesh3 m, int i)
        {
            var r = new DMesh3(m);
            foreach (int t in Components(r)[i]) r.RemoveTriangle(t, true, false);
            return new DMesh3(r, true);
        }

        [Fact]
        public void FarParts_DroppingAnyClosedBox_IsRefused()
        {
            // 24 closed boxes; each is 1 to 6 % of the solid. (Sampled in the expanded boxes of sample_region only 39 of 100000 samples were in
            // the solid, and the drops of boxes 4, 7, 12, 20 and 22 were accepted; on the PR before the strata took over where they hit the solid more often, 19 of
            // the 32 drops, among them the closed boxes 2, 3, 6, 9.) #1994: the open boxes are part of the scene's solid, so the result that is accepted closes
            // them (`whole`); the drops are those of its components: the 8 open boxes closed and closed boxes among them. One reference, shared (its winding
            // tree is built once: 14 calls took 12 s with one each, in parallel)
            DMesh3 scene = Parts(8, 40), whole = Parts(8, 40, false), closed = ClosedOnly(scene);
            Assert.Equal(24, Components(closed).Count);
            Assert.Equal(32, Components(whole).Count);
            var reference = new MeshRepairMetrics.SolidReference(scene);
            Func<DMesh3, bool> accepts = r => MeshRepairMetrics.VolumeIoUAtLeast(reference, MeshRepairMetrics.SolidReference.Unoriented(r), 0.99, out double iou, samples: 20000);
            Assert.True(accepts(whole));
            var sceneComps = Components(scene);
            var open = Enumerable.Range(0, 32).Where(i => !IsClosedComponent(scene, sceneComps[i])).ToList();
            Assert.Equal(8, open.Count);
            foreach (int i in open.Concat(new[] { 2, 3, 9 }))
                Assert.False(accepts(WithoutComponent(whole, i)), "dropped " + i);
            // (the IoU of such a drop is its share, not what an early answer estimates from a few samples: a closed box of 1 to 6 % of the solid, in 100000 samples)
            double share = MeshMeasurements.VolumeArea(whole, Components(whole)[2], whole.GetVertex).x / ResultChecks.Volume(whole);
            double iouDrop = MeshRepairMetrics.VolumeIoU(scene, WithoutComponent(whole, 2), out _, out _);
            Assert.InRange(iouDrop, 1 - share - 0.02, 1 - share + 0.02);
        }

        [Fact]
        public void ManyClosedParts_AnEmptyResultIsRefused_TheFullOneAccepted()
        {
            // 100 boxes 50 apart (more than MaxSampledComponents components) and a far sheet that turns the whole inside out
            var boxes = new List<DMesh3>();
            for (int i = 0; i < 100; ++i) boxes.Add(BoxAt(new Vector3d(50.0 * i, 0, 0), 0.5));
            DMesh3 all = Join(boxes.ToArray());
            DMesh3 scene = Join(all, Sheet(6000, false));
            Assert.True(WindingContouring.OrientedCopy(scene).TriangleCount == scene.TriangleCount);
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, new DMesh3(), 0.99, out double none, samples: 20000));
            Assert.False(double.IsNaN(none));
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(scene, all, 0.99, out double full, samples: 20000));
            Assert.InRange(full, 0.99, 1.0);
            // one box of 100 missing (1 %) is seen at 0.995
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, WithoutComponent(all, 37), 0.995, out double one, samples: 40000));
        }

        [Theory]
        [InlineData(4)]
        [InlineData(12)]
        public void Fidelity_FarParts_VolumeMissing_OfADroppedBox_IsItsVolumeShare(int dropped)
        {
            // (#1994: the share of the scene's solid, which includes the open boxes: the volume of the scene with them closed; the result lacks them as well)
            DMesh3 scene = Parts(8, 40), closed = ClosedOnly(scene);
            double whole = ResultChecks.Volume(Parts(8, 40, false));
            double share = MeshMeasurements.VolumeArea(closed, Components(closed)[dropped], closed.GetVertex).x / whole + (1 - ResultChecks.Volume(closed) / whole);
            // (60000 volume samples, not the 20000 of Fidelity(): the share is a quarter larger now, the open boxes are in it, and with 20000 samples it was off by 0.016)
            var f = new MeshFidelityMetrics(scene, WithoutComponent(closed, dropped)) { SurfaceSamples = 2000, EdgeSamples = 500, VolumeSamples = 60000 };
            Assert.True(f.Compute());
            Assert.InRange(Math.Abs(f.VolumeMissing - share), 0, 0.015);
        }

        // ---- the exclusion of closed parts that an open body encloses (|winding number| above 0.5), a documented limit, a tiny part ----

        internal static DMesh3 Sphere(double r, Vector3d c, bool inverted)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { EdgeVertices = 6, Radius = r }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, c);
            if (inverted) m.ReverseOrientation(false);
            return m;
        }

        // two perpendicular plates 4 x 4 meeting along an edge, in the quadrant x, y, z in [0, 4]: |winding number| inside it is 0.65 near the
        // fold and 0.18 far from it (the solid angles of the plates cancel)
        internal static DMesh3 LShape()
        {
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(4, 0, 0)), c = m.AppendVertex(new Vector3d(4, 4, 0)), d = m.AppendVertex(new Vector3d(0, 4, 0));
            int e = m.AppendVertex(new Vector3d(4, 0, 4)), f = m.AppendVertex(new Vector3d(0, 0, 4));
            m.AppendTriangle(a, b, d); m.AppendTriangle(b, c, d);
            m.AppendTriangle(a, f, b); m.AppendTriangle(b, f, e);
            return m;
        }

        // an inward closed shell (a cavity) inside an open body that is not nearly closed (|winding number| 0.56 at the cavity, below the 0.75 of
        // FindInvertedComponents), and a far sheet that flips the whole. A repair that keeps the cavity as a void must be accepted, as master did (the
        // reference has no solid, NaN); read as a lone inward shell the cavity became a solid ball, and the result was refused
        [Fact]
        public void CavityInAnOpenBodyBelowNearlyClosed_AndAFarSheet_TheCavityResultIsRefusedAsWithoutTheSheet()
        {
            DMesh3 cavity = Sphere(0.1, new Vector3d(2, 1.5, 0.5), true);
            DMesh3 scene = Join(LShape(), cavity, Sheet(-60, false));
            DMesh3 repaired = Join(BoxAt(new Vector3d(2, 2, 2), 3), cavity);
            // #1994: the far sheet no longer decides the sign of the whole, so the answer is that of the scene without the sheet: the cavity of a body that is
            // not nearly closed is read as a solid ball (the documented limit of the nesting reading) and the repair, which keeps it a void, is refused (IoU 0.04 of the
            // ball against the box). Before, the sheet turned the whole inside out, no solid was left and the answer was NaN, accepted
            bool ok = MeshRepairMetrics.VolumeIoUAtLeast(scene, repaired, 0.99, out double iou, samples: 20000);
            bool okNoSheet = MeshRepairMetrics.VolumeIoUAtLeast(Join(LShape(), cavity), repaired, 0.99, out double iouNoSheet, samples: 20000);
            Assert.False(ok);
            Assert.Equal(okNoSheet, ok);
            Assert.InRange(iou, 0.0, 0.1);
            Assert.InRange(iouNoSheet, 0.0, 0.1);      // (not bit for bit: the sheet widens the bounds the samples are drawn from)
        }

        [Fact]
        public void CavityInABowl_AndAFarSheet_TheCavityResultIsRefusedAsWithoutTheSheet()
        {
            // a sphere open at the top (1200 of 1452 triangles of its top removed) with a cavity at its bottom: |winding number| 0.52 to 0.61 there
            DMesh3 bowl = new Sphere3Generator_NormalizedCube() { EdgeVertices = 12, Radius = 1 }.Generate().MakeDMesh();
            foreach (int t in bowl.TriangleIndices().OrderByDescending(t => bowl.GetTriCentroid(t).z).ThenBy(t => t).Take(1200).ToArray())
                bowl.RemoveTriangle(t);
            DMesh3 cavity = Sphere(0.1, new Vector3d(0, 0, -0.75), true);
            DMesh3 scene = Join(bowl, cavity, Sheet(60, false));
            DMesh3 repaired = Join(ClosedSphere(1, false), cavity);
            // #1994: as above, the answer is that of the scene without the sheet (the cavity of a very open body read as a solid ball: refused, IoU 0.02)
            bool ok = MeshRepairMetrics.VolumeIoUAtLeast(scene, repaired, 0.99, out double iou, samples: 20000);
            bool okNoSheet = MeshRepairMetrics.VolumeIoUAtLeast(Join(bowl, cavity), repaired, 0.99, out double iouNoSheet, samples: 20000);
            Assert.False(ok);
            Assert.Equal(okNoSheet, ok);
            Assert.InRange(iou, 0.0, 0.1);
            Assert.InRange(iouNoSheet, 0.0, 0.1);      // (not bit for bit: the sheet widens the bounds the samples are drawn from)
        }

        // #1994: a blob that covers all the parts is refused now: the scene is oriented right, so there is no fallback and the extra volume of the blob is judged
        // (it was accepted as a documented limit of the fallback, which never judged extra volume; master accepted it too, NaN)
        [Fact]
        public void FarParts_ABlobCoveringEverything_IsRefused()
        {
            DMesh3 scene = Parts(2, 40);
            DMesh3 blob = BoxAt(new Vector3d(20, 0.5, 0.5), 25);
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, blob, 0.99, out double iou, samples: 20000));
            Assert.InRange(iou, 0.0, 0.05);
        }

        // a closed part so thin that no sample of the fallback hits it (a few samples), while has_solid finds it: refused with 0, not accepted
        [Fact]
        public void FarSheet_AndATinyClosedPartNoSampleHits_IsRefusedNotAccepted()
        {
            DMesh3 slab = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.5, 0.0005)) }.Generate().MakeDMesh();
            DMesh3 scene = Join(slab, Sheet(60, false));
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, new DMesh3(), 0.99, out double iou, samples: 8));
            Assert.Equal(0, iou);
        }

        // ---- determinism of the rounds of the fallback ----

        [Fact]
        public void Fallback_SerialOrdersEqualParallel()
        {
            DMesh3 scene = Parts(2, 40), closed = ClosedOnly(scene);
            // an early exit (the shrunk result) and a run through all rounds (one of six boxes missing, at the edge of its threshold)
            foreach (var (result, min) in new[] { (ShrunkClosed(scene), 0.99), (WithoutComponent(closed, 2), 0.83), (closed, 0.99) }) {
                bool okP = MeshRepairMetrics.VolumeIoUAtLeast(scene, result, min, out double iouP, samples: 20000);
                foreach (int order in new[] { 0, -1, 12345 }) {
                    gParallel.SerialOnThisThread = true;
                    gParallel.SerialOrderOnThisThread = order;
                    try {
                        bool ok = MeshRepairMetrics.VolumeIoUAtLeast(scene, result, min, out double iou, samples: 20000);
                        Assert.Equal(okP, ok);
                        Assert.Equal(BitConverter.DoubleToInt64Bits(iouP), BitConverter.DoubleToInt64Bits(iou));
                    } finally {
                        gParallel.SerialOnThisThread = false;
                        gParallel.SerialOrderOnThisThread = 0;
                    }
                }
            }
        }
    }
}
