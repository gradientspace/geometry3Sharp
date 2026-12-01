using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using g3.Examples;
using gs;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2064, resolved as by design: the Difference of the solid of docs/examples/ProfileToSolidExample.cs and a box that is flush
    /// with its front wall and top, placed in a rotated frame, has two vertices at one position. They are two copies of ONE exact
    /// point (an input vertex of the box): the exact result touches itself there (two umbrellas at one point), which is the
    /// documented duplicated vertex of ExactMeshBoolean.Contacts, not a false contact the rounding made (Rounding.InitialFalseContacts
    /// and RemainingFalseContacts are 0 and rightly so). MeshRobustRepair.NotCleanReason is stricter than RoundingClean: it counts
    /// a point touch as "self-intersections". The axis-aligned frames have no such touch.
    /// These tests pin that structure, and that the independent certifying checker (BooleanCertificate) accepts the result.
    /// </summary>
    public class ExactBooleanFlushTouchTests : IClassFixture<ExactBooleanFlushTouchTests.Fixture>
    {
        /// <summary> builds the inputs once per class, before its tests (their cost is not charged to the first test) </summary>
        public sealed class Fixture
        {
            public Fixture() { _ = Inputs.Value; }
        }

        static readonly Lazy<(DMesh3 solid, DMesh3 flush)> Inputs = new Lazy<(DMesh3, DMesh3)>(() =>
            (ProfileToSolidExample.Extrude(ProfileToSolidExample.MeshProfile(ProfileToSolidExample.Profile()).Mesh, 2), ProfileToSolidExample.FlushCutter()));

        // one computation per frame, shared by the tests (the 3D frames of the harness)
        static readonly Dictionary<string, ExactMeshBoolean> Computed = new Dictionary<string, ExactMeshBoolean>();

        static ExactMeshBoolean Run(Similarity s, bool serial = false)
        {
            var eb = new ExactMeshBoolean(Invariance.Transformed(Inputs.Value.solid, s), Invariance.Transformed(Inputs.Value.flush, s), Ops.Difference) { ComputeExactVertices = true };
            gParallel.SerialOnThisThread = serial;
            try { Assert.True(eb.Compute()); }
            finally { gParallel.SerialOnThisThread = false; }
            Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, eb.Status);
            return eb;
        }

        static ExactMeshBoolean Get(Similarity s)
        {
            lock (Computed) {
                if (Computed.TryGetValue(s.Name, out ExactMeshBoolean eb) == false)
                    Computed[s.Name] = eb = Run(s);
                return eb;
            }
        }

        public static IEnumerable<object[]> AxisAligned() => Similarity.All().Where(s => s.IsRotated == false).Select(s => new object[] { s.Name });
        public static IEnumerable<object[]> Rotated() => Similarity.All().Where(s => s.IsRotated).Select(s => new object[] { s.Name });

        // the positions with two or more vertices
        static List<List<int>> CoincidentGroups(DMesh3 m) =>
            m.VertexIndices().GroupBy(m.GetVertex).Where(g => g.Count() > 1).Select(g => g.ToList()).ToList();

        [Theory, MemberData(nameof(AxisAligned))]
        public void AxisAlignedFrames_AreCleanWithoutAnyContact(string name)
        {
            ExactMeshBoolean eb = Get(Similarity.ByName(name));
            Assert.True(eb.RoundingClean, name);
            Assert.Equal(0, eb.Contacts);
            Assert.Empty(CoincidentGroups(eb.Result));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(eb.Result));
            Assert.True(Invariance.AllFinite(eb.Result));
        }

        [Theory, MemberData(nameof(Rotated))]
        public void RotatedFrames_TouchAtOneExactPoint_AndAreRoundingClean(string name)
        {
            ExactMeshBoolean eb = Get(Similarity.ByName(name));
            DMesh3 r = eb.Result;
            Assert.True(eb.RoundingClean, name);
            Assert.Equal(0, eb.Rounding.InitialFalseContacts);
            Assert.Equal(0, eb.Rounding.RemainingFalseContacts);
            List<List<int>> groups = CoincidentGroups(r);
            Assert.True(eb.Contacts >= 1, name);
            Assert.Equal(eb.Contacts, groups.Count);
            Assert.Single(groups);
            // every coincident position is one exact point: its vertices are copies of it, each a closed fan of its own (a pinch)
            ExactPoint3[] exact = eb.ResultExactVertices;
            foreach (List<int> g in groups) {
                Assert.True(g.Count >= 2);
                foreach (int v in g)
                    Assert.True(exact[v].Equals(exact[g[0]]), $"{name}: vertices {g[0]} and {v} are at one position but not one exact point");
                // no other vertex has that exact point (the copies are all of them)
                Assert.Equal(g.Count, r.VertexIndices().Count(v => exact[v].Equals(exact[g[0]])));
                Assert.All(g, v => Assert.False(r.IsBoundaryVertex(v)));
            }
            // NotCleanReason counts the point touch, and nothing else: every reported pair meets at that point
            Assert.Equal("self-intersections", MeshRobustRepair.NotCleanReason(r));
            Assert.Equal(MeshRobustRepair.Defects.SelfIntersections, MeshRobustRepair.FindDefects(r));
            Vector3d p = r.GetVertex(groups[0][0]);
            List<Index2i> pairs = MeshRepairMetrics.SelfIntersectionPairs(r);
            Assert.NotEmpty(pairs);
            foreach (Index2i pair in pairs) {
                Index3i a = r.GetTriangle(pair.a), b = r.GetTriangle(pair.b);
                Assert.True(new[] { a.a, a.b, a.c }.Any(u => r.GetVertex(u) == p) && new[] { b.a, b.b, b.c }.Any(u => r.GetVertex(u) == p),
                    $"{name}: a self-intersecting pair that does not meet at the touch point");
            }
            Assert.True(Invariance.AllFinite(r));
        }

        // the independent checker (winding witness, selection, pieces, result) accepts the result: the touch is the exact solid's
        [Theory, MemberData(nameof(Rotated))]
        public void RotatedFrames_ResultIsCertified(string name)
        {
            Similarity s = Similarity.ByName(name);
            BooleanCertificate c = BooleanCertificate.Run(Invariance.Transformed(Inputs.Value.solid, s), Invariance.Transformed(Inputs.Value.flush, s), Ops.Difference, out ExactMeshBoolean eb, null);
            string reason = c.Check();
            Assert.True(reason == "", $"{name}: {reason}");
            Assert.True(c.Anchors >= 1);
            Assert.Equal(0, c.Uncovered);
            Assert.True(eb.Contacts >= 1);
        }

        [Fact]
        public void Rotated_SerialEqualsParallel_AndReuseKeepsTheResult()
        {
            Similarity s = Similarity.Rotated;
            ExactMeshBoolean parallel = Get(s), serial = Run(s, serial: true);
            Assert.Equal("", Invariance.Difference(parallel.Result, serial.Result));
            Assert.Equal(parallel.Contacts, serial.Contacts);
            // reuse: a second Compute() on one instance
            var eb = new ExactMeshBoolean(Invariance.Transformed(Inputs.Value.solid, s), Invariance.Transformed(Inputs.Value.flush, s), Ops.Difference);
            Assert.True(eb.Compute());
            DMesh3 first = new DMesh3(eb.Result);
            Assert.True(eb.Compute());
            Assert.Equal("", Invariance.Difference(first, eb.Result));
            Assert.Equal("", Invariance.Difference(parallel.Result, eb.Result));
            Assert.Equal(parallel.Contacts, eb.Contacts);
        }
    }
}
