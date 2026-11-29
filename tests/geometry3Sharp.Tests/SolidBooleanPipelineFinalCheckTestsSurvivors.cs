using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-5 in the reduction of SolidBooleanPipeline (its stop reasons and
    /// their texts, the counts of the blocked edges), shortestEdgeAtLeast and countContacts (the contacts of the final check). The numbers of the
    /// reductions were measured on procedural inputs (the reduction is serial: they are the same on every run). The name contains
    /// "SolidBooleanPipelineFinalCheckTests" so that the test-case-filter of the five solid-pipeline shards selects it.
    /// </summary>
    public class SolidBooleanPipelineFinalCheckTestsSurvivors
    {
        const ExactMeshBoolean.Operations U = ExactMeshBoolean.Operations.Union, I = ExactMeshBoolean.Operations.Intersection, D = ExactMeshBoolean.Operations.Difference;

        static DMesh3 Soup(DMesh3 m)
        {
            var s = new DMesh3();
            foreach (int t in m.TriangleIndices()) {
                Index3i tv = m.GetTriangle(t);
                s.AppendTriangle(s.AppendVertex(m.GetVertex(tv.a)), s.AppendVertex(m.GetVertex(tv.b)), s.AppendVertex(m.GetVertex(tv.c)));
            }
            return s;
        }

        static DMesh3 Sphere(Vector3d c, double r, int n)
        {
            var m = new Sphere3Generator_NormalizedCube() { Radius = r, EdgeVertices = n }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, c);
            return m;
        }

        static DMesh3 Box(Vector3d c, double half, int n) =>
            new GridBox3Generator() { Box = new Box3d(c, new Vector3d(half, half, half)), EdgeVertices = n }.Generate().MakeDMesh();

        static List<DMesh3> TwoSpheres() => new List<DMesh3> { Soup(Sphere(Vector3d.Zero, 1, 12)), Soup(Sphere(new Vector3d(1.2, 0.1, 0.05), 1, 12)) };

        // two boxes that touch along an edge (the contact), n vertices per box edge
        static List<DMesh3> Touching(int n) => new List<DMesh3> { Soup(Box(Vector3d.Zero, 1, n)), Soup(Box(new Vector3d(2, 2, 0), 1, n)) };

        static SolidBooleanReport Run(SolidBooleanPipeline p)
        {
            Assert.True(p.Compute(), p.Error);
            return p.Report;
        }

        // ---- the stop reasons and their texts ----

        [Fact]
        public void TargetNotReached_ByTheGuard_TheDetailNamesEveryCount()
        {
            // two minimal boxes that touch along an edge: 24 triangles, 28 edges left that the guard blocks (12 of them at the 2 contacts), 8 by quality;
            // the guard blocks most edges away from the contacts (2 * 12 < 28): the guard, not the contacts, is the reason
            var p = new SolidBooleanPipeline(Touching(2), U) { TargetTriangleCount = 6 };
            SolidBooleanReport r = Run(p);
            Assert.Equal(SolidBooleanStopReason.SelfIntersectionGuard, r.StopReason);
            Assert.Equal(24, r.ResultTriangles);
            Assert.Equal(6, r.TargetTriangles);
            Assert.Equal(28, r.BlockedByGuard);
            Assert.Equal(0, r.BlockedByDeviation);
            Assert.Equal(8, r.BlockedByQuality);
            Assert.Equal(0, r.BlockedByTopology);
            Assert.Equal(16, r.BlockedAtContacts);       // (the blocked edges at a contact: 12 by the guard, 4 by quality)
            Assert.Equal(2, r.ContactsResult);
            Assert.Equal("stopped at 24 triangles (target 6 triangles); edges left and blocked: 28 by the self-intersection guard (12 at contacts), 0 by MaxDeviation, "
                + "8 by flip / fold-over / quality, 0 by the topology; 2 contacts left, 16 blocked edges at them", r.StopDetail);
        }

        [Fact]
        public void TargetNotReached_ByEdgeLength_TheDetailNamesTheLength()
        {
            var p = new SolidBooleanPipeline(Touching(2), U) { MinEdgeLength = 5 };
            SolidBooleanReport r = Run(p);
            Assert.Equal(SolidBooleanStopReason.SelfIntersectionGuard, r.StopReason);
            Assert.Equal(0, r.TargetTriangles);
            Assert.Equal(24, r.ResultTriangles);
            Assert.Equal(16, r.BlockedAtContacts);
            Assert.Equal("stopped at 24 triangles (edge length 5); edges left and blocked: 28 by the self-intersection guard (12 at contacts), 0 by MaxDeviation, "
                + "8 by flip / fold-over / quality, 0 by the topology; 2 contacts left, 16 blocked edges at them", r.StopDetail);
        }

        [Fact]
        public void TargetNotReached_WhereTheGuardBlocksMostlyAtContacts_IsContacts()
        {
            // 8 contacts; 117 guard-blocked edges, 63 of them at contacts (2 * 63 >= 117)
            var p = new SolidBooleanPipeline(Touching(8), U) { TargetTriangleCount = 4 };
            SolidBooleanReport r = Run(p);
            Assert.Equal(SolidBooleanStopReason.Contacts, r.StopReason);
            Assert.Equal(96, r.ResultTriangles);
            Assert.Equal(117, r.BlockedByGuard);
            Assert.Equal(27, r.BlockedByQuality);
            Assert.Equal(76, r.BlockedAtContacts);
            Assert.Equal(8, r.ContactsResult);
            Assert.Equal("stopped at 96 triangles (target 4 triangles); edges left and blocked: 117 by the self-intersection guard (63 at contacts), 0 by MaxDeviation, "
                + "27 by flip / fold-over / quality, 0 by the topology; 8 contacts left, 76 blocked edges at them", r.StopDetail);
        }

        [Fact]
        public void TargetNotReached_ByTheGuardAwayFromContacts_IsTheGuard_NotContacts()
        {
            // two shells (a sphere with a cavity of 0.95): no contact; the guard blocks 128 of the edges left
            var p = new SolidBooleanPipeline(Sphere(Vector3d.Zero, 1, 3), Sphere(Vector3d.Zero, 0.95, 3), D) { TargetTriangleCount = 4 };
            SolidBooleanReport r = Run(p);
            Assert.Equal(SolidBooleanStopReason.SelfIntersectionGuard, r.StopReason);
            Assert.Equal(0, r.ContactsResult);
            Assert.Equal(96, r.ResultTriangles);
            Assert.Equal(128, r.BlockedByGuard);
            Assert.Equal(16, r.BlockedByQuality);
            Assert.Equal(0, r.BlockedAtContacts);
            Assert.Equal("stopped at 96 triangles (target 4 triangles); edges left and blocked: 128 by the self-intersection guard (0 at contacts), 0 by MaxDeviation, "
                + "16 by flip / fold-over / quality, 0 by the topology; 0 contacts left, 0 blocked edges at them", r.StopDetail);
        }

        [Fact]
        public void TargetNotReached_WhereExactlyHalfOfTheGuardBlockedEdgesAreAtContacts_IsContacts()
        {
            // a box (3 vertices per edge) and a smaller one (2, half-size 0.7) that touch along an edge: 26 guard-blocked edges, 13 of them at contacts
            // (2 * 13 >= 26: the boundary is in)
            var inputs = new List<DMesh3> { Soup(Box(Vector3d.Zero, 1, 3)), Soup(Box(new Vector3d(1.7, 1.7, 0), 0.7, 2)) };
            SolidBooleanReport r = Run(new SolidBooleanPipeline(inputs, U) { TargetTriangleCount = 4 });
            Assert.Equal(26, r.BlockedByGuard);
            Assert.StartsWith("stopped at ", r.StopDetail);
            Assert.Contains(" by the self-intersection guard (13 at contacts), ", r.StopDetail);
            Assert.True(r.ContactsResult > 0);
            Assert.Equal(SolidBooleanStopReason.Contacts, r.StopReason);
        }

        // ---- reached, empty, not reduced ----

        [Fact]
        public void TargetReached_ByCount_NamesTheCounts()
        {
            var p = new SolidBooleanPipeline(TwoSpheres(), U) { TargetTriangleCount = 40 };
            SolidBooleanReport r = Run(p);
            Assert.Equal(SolidBooleanStopReason.TargetReached, r.StopReason);
            Assert.Equal(40, r.TargetTriangles);
            Assert.Equal(40, r.ResultTriangles);
            Assert.Equal("reached 40 triangles (target 40)", r.StopDetail);
        }

        [Fact]
        public void TargetReached_ByEdgeLengthOrQuadricError_ReducesOnlyAsFarAsTheCriterion()
        {
            // the reduction runs to the criterion (target 0: not to the fewest triangles)
            var byLength = new SolidBooleanPipeline(TwoSpheres(), U) { MinEdgeLength = 0.3 };
            SolidBooleanReport r = Run(byLength);
            Assert.Equal(SolidBooleanStopReason.TargetReached, r.StopReason);
            Assert.Equal(0, r.TargetTriangles);
            Assert.Equal(226, r.ResultTriangles);
            Assert.Equal("criterion reached", r.StopDetail);

            var byError = new SolidBooleanPipeline(TwoSpheres(), U) { MaxQuadricError = 1e-6 };
            SolidBooleanReport q = Run(byError);
            Assert.Equal(SolidBooleanStopReason.TargetReached, q.StopReason);
            Assert.Equal(0, q.TargetTriangles);
            Assert.Equal(2220, q.ResultTriangles);
            Assert.Equal("criterion reached", q.StopDetail);
        }

        [Fact]
        public void AnEmptyBooleanResult_IsEmptyResult_WithItsText()
        {
            var p = new SolidBooleanPipeline(Sphere(Vector3d.Zero, 1, 8), Sphere(new Vector3d(5, 0, 0), 1, 8), I) { TargetTriangleCount = 4 };
            SolidBooleanReport r = Run(p);
            Assert.Equal(SolidBooleanStopReason.EmptyResult, r.StopReason);
            Assert.Equal("the boolean result has no triangles", r.StopDetail);
            Assert.Equal(0, r.BooleanTriangles);
            Assert.Empty(r.RemovedThinSolids);
        }

        [Fact]
        public void AResultThatMinThicknessEmptied_IsEmptyResult_WithItsOwnText()
        {
            var thin = new GridBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(5, 5, 0.0005)), EdgeVertices = 2 }.Generate().MakeDMesh();
            var p = new SolidBooleanPipeline(thin, new DMesh3(thin), U) { MinThickness = 0.01, TargetFraction = 0.5 };
            SolidBooleanReport r = Run(p);
            Assert.Equal(SolidBooleanStopReason.EmptyResult, r.StopReason);
            Assert.NotEmpty(r.RemovedThinSolids);
            Assert.Equal(12, r.BooleanTriangles);
            Assert.Equal("MinThickness removed every solid of the boolean result", r.StopDetail);
        }

        [Fact]
        public void NoCriterion_IsNotReduced_WithItsText()
        {
            var p = new SolidBooleanPipeline(TwoSpheres(), U);
            SolidBooleanReport r = Run(p);
            Assert.Equal(SolidBooleanStopReason.NotReduced, r.StopReason);
            Assert.Equal("no reduction criterion set", r.StopDetail);
            Assert.Equal(r.BooleanTriangles, r.ResultTriangles);
        }

        [Fact]
        public void MaxDeviationTwoSided_IsPassedToTheReducer()
        {
            // two-sided: the reduction stops at 694 triangles, one-sided at 684 (another bound on the deviation)
            SolidBooleanReport two = Run(new SolidBooleanPipeline(TwoSpheres(), U) { TargetFraction = 0.1, MaxDeviation = 0.01, MaxDeviationTwoSided = true });
            SolidBooleanReport one = Run(new SolidBooleanPipeline(TwoSpheres(), U) { TargetFraction = 0.1, MaxDeviation = 0.01, MaxDeviationTwoSided = false });
            Assert.Equal(694, two.ResultTriangles);
            Assert.Equal(684, one.ResultTriangles);
            Assert.Equal(SolidBooleanStopReason.DeviationBound, two.StopReason);
            Assert.Equal(1030, two.BlockedByDeviation);
            Assert.Equal(1013, one.BlockedByDeviation);
        }

        [Fact]
        public void MaxDeviationTwoSided_WithoutAMaxDeviation_ChangesNothing()
        {
            // without a MaxDeviation the two-sided flag has no effect: the same reduction as without it
            SolidBooleanReport off = Run(new SolidBooleanPipeline(TwoSpheres(), U) { TargetFraction = 0.1, MaxDeviation = 0, MaxDeviationTwoSided = true });
            SolidBooleanReport plain = Run(new SolidBooleanPipeline(TwoSpheres(), U) { TargetFraction = 0.1 });
            Assert.Equal(plain.ResultTriangles, off.ResultTriangles);
            Assert.Equal(268, off.ResultTriangles);
        }

        // ---- the refusal of an open input ----

        [Fact]
        public void AnOpenInputThatNoAllowedRepairCloses_IsRefused_WithoutASuffixWhenRobustRepairWasNotAsked()
        {
            // the open bucket: MeshAutoRepair is skipped and MeshRobustRepair is not allowed, so nothing closes it; no refusal of the robust repair to name
            var bucket = new DMesh3();
            var v = new int[8];
            for (int k = 0; k < 8; ++k)
                v[k] = bucket.AppendVertex(new Vector3d((k & 1) == 0 ? 1 : 3, (k & 2) == 0 ? 1 : 3, (k & 4) == 0 ? 1 : 3));
            Action<int, int, int, int> quad = (a, b, c, d) => { bucket.AppendTriangle(v[a], v[b], v[c]); bucket.AppendTriangle(v[a], v[c], v[d]); };
            quad(0, 2, 3, 1); quad(0, 1, 5, 4); quad(2, 6, 7, 3); quad(0, 4, 6, 2); quad(1, 3, 7, 5);
            var p = new SolidBooleanPipeline(new List<DMesh3> { Box(Vector3d.Zero, 2, 2), bucket }, U) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepair, SkipAutoRepairForTests = true
            };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, p.Status);
            Assert.Equal("input 1 is not closed and no allowed repair closed it", p.Error);
            SolidBooleanRouteStep step = p.Report.Route.Last();
            Assert.Equal("Refused", step.Name);
            Assert.Equal("input 1 is not closed and no allowed repair closed it (InputRepair = AutoRepair)", step.Reason);
        }

        // ---- shortestEdgeAtLeast, countContacts ----

        static bool ShortestEdgeAtLeast(DMesh3 mesh, double length)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("shortestEdgeAtLeast", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(m);
            return (bool)m.Invoke(null, new object[] { mesh, length });
        }

        static int CountContacts(DMesh3 mesh, HashSet<int> vertices)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("countContacts", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(m);
            return (int)m.Invoke(null, new object[] { mesh, vertices });
        }

        [Fact]
        public void ShortestEdgeAtLeast_AnEdgeOfExactlyTheLength_IsLongEnough()
        {
            DMesh3 cube = Box(Vector3d.Zero, 0.5, 2);      // (a cube of the edge 1, 2 vertices per edge: the edges are 1 and sqrt 2)
            Assert.True(ShortestEdgeAtLeast(cube, 1));
            Assert.True(ShortestEdgeAtLeast(cube, 0.5));
            Assert.False(ShortestEdgeAtLeast(cube, 1.0000001));
            Assert.False(ShortestEdgeAtLeast(cube, 2));
        }

        [Fact]
        public void CountContacts_IsThePositionsWithTwoOrMoreVertices_AndNamesTheirVertices()
        {
            var m = new DMesh3();
            int a0 = m.AppendVertex(new Vector3d(1, 2, 3)), a1 = m.AppendVertex(new Vector3d(1, 2, 3)), a2 = m.AppendVertex(new Vector3d(1, 2, 3));
            int c = m.AppendVertex(new Vector3d(7, 7, 7));
            int b0 = m.AppendVertex(new Vector3d(4, 5, 6)), b1 = m.AppendVertex(new Vector3d(4, 5, 6));
            int d = m.AppendVertex(new Vector3d(1, 2, 4));
            Assert.Equal(2, CountContacts(m, null));
            var set = new HashSet<int>();
            Assert.Equal(2, CountContacts(m, set));
            Assert.True(set.SetEquals(new[] { a0, a1, a2, b0, b1 }), string.Join(",", set));
            Assert.DoesNotContain(c, set);
            Assert.DoesNotContain(d, set);
            // no contact: the set stays empty
            var single = new DMesh3();
            single.AppendVertex(new Vector3d(0, 0, 0)); single.AppendVertex(new Vector3d(1, 0, 0));
            var none = new HashSet<int>();
            Assert.Equal(0, CountContacts(single, none));
            Assert.Empty(none);
        }

        [Fact]
        public void CountContacts_PositiveAndNegativeZeroAreOnePosition()
        {
            // The normalisation of -0 in countContacts is not observable: ValueTuple / double equality and hashing already treat -0 and +0 as one key (net10.0 and
            // net48; a mutant without it passes). This test pins the observable behaviour only: -0 and +0 vertices are one contact position.
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(0.0, 0.0, 0.0));
            int v1 = m.AppendVertex(new Vector3d(-0.0, 0.0, 0.0));
            int v2 = m.AppendVertex(new Vector3d(0.0, -0.0, -0.0));
            int v3 = m.AppendVertex(new Vector3d(-0.0, -0.0, -0.0));
            Assert.True(1.0 / m.GetVertex(v3).x < 0 && 1.0 / m.GetVertex(v3).z < 0);      // (a negative zero: 1 / -0 is -infinity)
            var set = new HashSet<int>();
            Assert.Equal(1, CountContacts(m, set));
            Assert.True(set.SetEquals(new[] { v0, v1, v2, v3 }));
            // a second position with a negative zero in it
            m.AppendVertex(new Vector3d(-0.0, 1, 0)); m.AppendVertex(new Vector3d(0.0, 1, -0.0));
            Assert.Equal(2, CountContacts(m, null));
        }

        [Fact]
        public void FinalCheck_CountsTheContactsOfTheResult()
        {
            // two welded boxes that touch along an edge: the 2 end points of the edge are contacts (two vertices each)
            DMesh3 m = Box(Vector3d.Zero, 1, 2);
            new MeshEditor(m).AppendMesh(Box(new Vector3d(2, 2, 0), 1, 2));
            var report = new SolidBooleanReport();
            SolidBooleanPipeline.FinalCheck(m, report);
            Assert.Equal(2, report.ContactsResult);
            var clean = new SolidBooleanReport();
            SolidBooleanPipeline.FinalCheck(Box(Vector3d.Zero, 1, 2), clean);
            Assert.Equal(0, clean.ContactsResult);
        }
    }
}
