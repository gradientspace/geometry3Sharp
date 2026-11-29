using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1832: MeshOffset takes the sign of the distance from the ray parity of the input, which is the solid only where the winding
    /// number is 0 or 1. Two overlapping solids appended into one mesh (the usual way to build a "union") got a cavity in the
    /// overlap, with Status Success, SelfIntersectionFree and BandCertified. Now such an input (and a shell nested in one of the same
    /// orientation) is refused with Status InvalidInput; touching parts, cavities and separate parts are offset as before.
    /// </summary>
    public class MeshOffsetOverlapTests
    {
        static DMesh3 Box(Vector3d c, double h) =>
            new TrivialBox3Generator() { Box = new Box3d(c, Vector3d.One * h) }.Generate().MakeDMesh();

        static DMesh3 Append(DMesh3 a, DMesh3 b, bool reverseB = false)
        {
            var m = new DMesh3(a);
            var c = new DMesh3(b);
            if (reverseB)
                c.ReverseOrientation();
            new MeshEditor(m).AppendMesh(c);
            return m;
        }

        // the repro of #1832: two unit boxes overlapping in a 0.5 x 0.7 x 0.8 block
        static DMesh3 Overlapping() => Append(Box(Vector3d.Zero, 0.5), Box(new Vector3d(0.5, 0.3, 0.2), 0.5));

        static MeshOffset Run(DMesh3 m, double d)
        {
            var o = new MeshOffset(m, d);
            o.Compute();
            return o;
        }

        static void AssertSuccess(string label, MeshOffset o)
        {
            Assert.True(o.ResultStatus == MeshOffset.Status.Success, label + ": " + o.ResultStatus);
            Assert.True(o.SelfIntersectionFree, label);
            Assert.True(o.BandCertified, label);
            Assert.True(MeshRobustRepair.NotCleanReason(o.Result) == "", label + ": " + MeshRobustRepair.NotCleanReason(o.Result));
        }

        [Fact]
        public void OverlappingSolids_AreRefused()
        {
            DMesh3 m = Overlapping();
            Assert.True(m.IsClosed());
            foreach (double d in new[] { 0.1, -0.1 }) {
                MeshOffset o = Run(m, d);
                Assert.Equal(MeshOffset.Status.InvalidInput, o.ResultStatus);
                Assert.Null(o.Result);
            }
            // the resolved input (the union) is offset, and the overlap is inside the result (it was a cavity before)
            MeshOffset ok = Run(ExactMeshBoolean.Resolve(m), 0.1);
            AssertSuccess("resolved", ok);
            Assert.True(new DMeshAABBTree3(ok.Result, true).IsInside(new Vector3d(0.25, 0.15, 0.1)));
        }

        // a box inside a larger box, both facing outward: no self-intersection, but winding 2 in the inner one
        [Fact]
        public void NestedShellOfTheSameOrientation_IsRefused()
        {
            DMesh3 m = Append(Box(Vector3d.Zero, 2), Box(Vector3d.Zero, 1));
            Assert.False(MeshRepairMetrics.HasSelfIntersections(m));
            Assert.Equal(MeshOffset.Status.InvalidInput, Run(m, 0.2).ResultStatus);
        }

        // what stays accepted: a hollow part (the inner shell reversed: winding 0 in the cavity), two parts that touch along a
        // face (contacts: winding 0 and 1 only), two separate parts, and a part inside the cavity of another
        public static IEnumerable<object[]> Accepted() => new[] {
            new object[] { "hollow" }, new object[] { "touching" }, new object[] { "separate" }, new object[] { "part in cavity" },
            new object[] { "edge contact" }, new object[] { "vertex contact" } };

        static DMesh3 AcceptedInput(string name)
        {
            switch (name) {
                case "hollow": return Append(Box(Vector3d.Zero, 2), Box(Vector3d.Zero, 1), reverseB: true);
                case "touching": return Append(Box(Vector3d.Zero, 0.5), Box(new Vector3d(1, 0.25, 0.25), 0.5));
                case "separate": return Append(Box(Vector3d.Zero, 0.5), Box(new Vector3d(3, 0, 0), 0.5));
                case "edge contact": return Append(Box(Vector3d.Zero, 0.5), Box(new Vector3d(1, 1, 0), 0.5));
                case "vertex contact": return Append(Box(Vector3d.Zero, 0.5), Box(new Vector3d(1, 1, 1), 0.5));
                default: return Append(Append(Box(Vector3d.Zero, 3), Box(Vector3d.Zero, 2), reverseB: true), Box(Vector3d.Zero, 1));
            }
        }

        // the offset in proportion to the part (a cell of a quarter of it): 0.1 for the unit boxes, more for the larger ones (the
        // gap between the part in the cavity and the cavity wall is 1, so 0.3 leaves it open)
        static double Distance(string name) => name == "hollow" ? 0.4 : name == "part in cavity" ? 0.3 : 0.1;

        [Theory]
        [MemberData(nameof(Accepted))]
        public void TouchingHollowAndSeparateParts_AreOffset(string name)
        {
            DMesh3 m = AcceptedInput(name);
            MeshOffset o = Run(m, Distance(name));
            AssertSuccess(name, o);
            if (name == "hollow") {
                var tree = new DMeshAABBTree3(o.Result, true);
                Assert.False(tree.IsInside(Vector3d.Zero));                 // the cavity stays empty
                Assert.True(tree.IsInside(new Vector3d(1.5, 0, 0)));         // the wall is solid
            }
        }

        // the refusal and the acceptance are the same in every frame. (The hollow box's result in the frame rotated, scale 1e-3,
        // utm has degenerate triangles until #1802 is fixed (#1843): its cleanliness is checked in the other frames here)
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Refusal_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            Assert.Equal(MeshOffset.Status.InvalidInput, Run(Invariance.Transformed(Overlapping(), s), s.ApplyLength(0.1)).ResultStatus);
            Assert.Equal(MeshOffset.Status.InvalidInput, Run(Invariance.Transformed(Append(Box(Vector3d.Zero, 2), Box(Vector3d.Zero, 1)), s), s.ApplyLength(0.4)).ResultStatus);
            MeshOffset ok = Run(Invariance.Transformed(AcceptedInput("hollow"), s), s.ApplyLength(0.4));
            Assert.Equal(MeshOffset.Status.Success, ok.ResultStatus);
            if (s != Similarity.RotatedUtmMillimetre)
                Assert.True(MeshRobustRepair.NotCleanReason(ok.Result) == "", s.Name + ": " + MeshRobustRepair.NotCleanReason(ok.Result));
        }

        // one instance: refused, then a valid mesh, then the refused one again
        [Fact]
        public void Reuse_RefusedThenValidThenRefused()
        {
            var o = new MeshOffset(Overlapping(), 0.1);
            Assert.False(o.Compute());
            Assert.Equal(MeshOffset.Status.InvalidInput, o.ResultStatus);
            o.Mesh = Box(Vector3d.Zero, 0.5);
            Assert.True(o.Compute());
            AssertSuccess("valid", o);
            Assert.Equal("", Invariance.Difference(Run(Box(Vector3d.Zero, 0.5), 0.1).Result, o.Result));
            o.Mesh = Overlapping();
            Assert.False(o.Compute());
            Assert.Null(o.Result);
        }

        // a clean input is offset as before, bit for bit (the hashes of master 089d4a92 for the #1802 cylinder at the origin)
        [Theory]
        [InlineData(-1.5, 0x86CDB8A64DA906E4UL)]
        [InlineData(1.5, 0xBADB09C7BD1AFABDUL)]
        public void CleanInput_BitIdenticalToBefore(double d, ulong expected)
        {
            const int slices = 24;
            var m = new DMesh3();
            int bc = m.AppendVertex(Vector3d.Zero), tc = m.AppendVertex(new Vector3d(0, 0, 17));
            var lo = new int[slices];
            var hi = new int[slices];
            for (int i = 0; i < slices; ++i) {
                double a = 2 * Math.PI * i / slices;
                lo[i] = m.AppendVertex(new Vector3d(6 * Math.Cos(a), 6 * Math.Sin(a), 0));
                hi[i] = m.AppendVertex(new Vector3d(6 * Math.Cos(a), 6 * Math.Sin(a), 17));
            }
            for (int i = 0; i < slices; ++i) {
                int j = (i + 1) % slices;
                m.AppendTriangle(bc, lo[j], lo[i]);
                m.AppendTriangle(tc, hi[i], hi[j]);
                m.AppendTriangle(lo[i], lo[j], hi[j]);
                m.AppendTriangle(lo[i], hi[j], hi[i]);
            }
            MeshOffset o = Run(m, d);
            Assert.Equal(MeshOffset.Status.Success, o.ResultStatus);
            ulong h = 14695981039346656037UL;
            foreach (int v in o.Result.VertexIndices()) {
                Vector3d p = o.Result.GetVertex(v);
                foreach (double c in new[] { p.x, p.y, p.z }) {
                    h ^= (ulong)BitConverter.DoubleToInt64Bits(c);
                    h *= 1099511628211UL;
                }
            }
            foreach (int t in o.Result.TriangleIndices()) {
                Index3i tr = o.Result.GetTriangle(t);
                foreach (int c in new[] { tr.a, tr.b, tr.c }) {
                    h ^= (ulong)c;
                    h *= 1099511628211UL;
                }
            }
            Assert.Equal(expected, h);
        }
    
        // what else is refused: the #1832 repro with one triangle flipped (closed, inconsistently oriented: the arrangement
        // takes the orientation by area majority, it does not stop before the classification), two identical shells (winding 2
        // everywhere inside), and a component inside out next to a larger one (winding -1; the total volume is positive)
        [Fact]
        public void FlippedTriangle_IdenticalShells_AndInsideOutComponent_AreRefused()
        {
            DMesh3 flipped = Overlapping();
            Assert.Equal(MeshResult.Ok, flipped.ReverseTriOrientation(flipped.TriangleIndices().Last()));
            Assert.True(flipped.IsClosed());
            Assert.Equal(MeshOffset.Status.InvalidInput, Run(flipped, 0.1).ResultStatus);

            Assert.Equal(MeshOffset.Status.InvalidInput, Run(Append(Box(Vector3d.Zero, 0.5), Box(Vector3d.Zero, 0.5)), 0.1).ResultStatus);

            DMesh3 insideOut = Append(Box(Vector3d.Zero, 1), Box(new Vector3d(4, 0, 0), 0.5), reverseB: true);
            Assert.True(Invariance.Volume(insideOut) > 0);
            Assert.Equal(MeshOffset.Status.InvalidInput, Run(insideOut, 0.1).ResultStatus);
        }

        // many separate parts (a 4 x 4 grid of boxes, gaps of 2): no arrangement (no box contains another), offset as before
        [Fact]
        public void ManySeparateParts_AreOffset_WithoutTheArrangement()
        {
            DMesh3 m = new DMesh3();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    m = Append(m, Box(new Vector3d(3 * i, 3 * j, 0), 0.5));
            Assert.False(MeshRepairMetrics.HasSelfIntersections(m));
            MeshOffset o = Run(m, 0.5);
            AssertSuccess("16 parts", o);
            var parts = new MeshConnectedComponents(o.Result);
            parts.FindConnectedT();
            Assert.Equal(16, parts.Count);
        }
    
        // a valid input that reaches the arrangement and has a degenerate triangle: a hollow box (two components, one inside out:
        // the gate fires) whose outer shell has a zero-area sliver (a face poked, the new vertex moved onto an edge of the
        // poked triangle: three collinear vertices). The arrangement classifies it (winding 0 and 1): offset as on master
        [Fact]
        public void HollowWithADegenerateSliver_IsOffset()
        {
            DMesh3 outer = Box(Vector3d.Zero, 2);
            int t = outer.TriangleIndices().First();
            Index3i tri = outer.GetTriangle(t);
            Vector3d a = outer.GetVertex(tri.a), b = outer.GetVertex(tri.b);
            Assert.Equal(MeshResult.Ok, outer.PokeTriangle(t, out DMesh3.PokeTriangleInfo poke));
            outer.SetVertex(poke.new_vid, 0.5 * (a + b));                      // on the edge ab: the triangle (a, b, new) has no area
            Assert.True(outer.TriangleIndices().Any(k => outer.GetTriArea(k) == 0));
            DMesh3 m = Append(outer, Box(Vector3d.Zero, 1), reverseB: true);
            Assert.True(m.IsClosed());
            MeshOffset o = Run(m, 0.4);
            Assert.Equal(MeshOffset.Status.Success, o.ResultStatus);
            var tree = new DMeshAABBTree3(o.Result, true);
            Assert.False(tree.IsInside(Vector3d.Zero));
            Assert.True(tree.IsInside(new Vector3d(1.5, 0, 0)));
        }
    }
}
