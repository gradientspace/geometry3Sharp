using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1975: Reducer with PreventSelfIntersections took 726 s on the 71,708-triangle inset of a box (2 s without the check). The inset is a regular lattice
    /// on the coordinate planes: every collapse has zero error, they pile up on the same vertices and build stars of 150 triangles and more, and the check of a
    /// collapse costs in proportion to the valence of the kept vertex. A collapse that would leave a vertex with more than 64 triangles (and more than either
    /// end had) is skipped now: the same reduction takes 8 s and the stars stop at 64. Meshes that stay below the limit are reduced as before, bit for bit.
    /// </summary>
    public class ReducerSelfIntersectionValenceTests
    {
        readonly ITestOutputHelper output;
        public ReducerSelfIntersectionValenceTests(ITestOutputHelper output) { this.output = output; }

        // the inset of the box 1 x 1 x 0.6 by 0.04 (cell 0.02): a regular lattice of 18,032 triangles (on master: a star of 110 triangles after
        // the reduction to two thirds, 1.2 s; the inset of 0.0209 has 71,708 triangles and took 726 s)
        static DMesh3 Lattice()
        {
            DMesh3 box = ScenarioParts.Box(new Vector3d(0, 0, 0), new Vector3d(1, 1, 0.6));
            var offset = new MeshOffset(box, -0.04) { RelativeCellSize = 0.5 };
            offset.Compute();
            Assert.Equal(MeshOffset.Status.Success, offset.ResultStatus);
            return offset.Result;
        }

        static int MaxValence(DMesh3 m) => m.VertexIndices().Max(v => m.GetVtxTriangleCount(v));

        static DMesh3 Reduce(DMesh3 m, int target, bool fixBoundary = false)
        {
            var copy = new DMesh3(m);
            var r = new Reducer(copy) { PreventSelfIntersections = true };
            if (fixBoundary) {
                var c = new MeshConstraints();
                MeshConstraintUtil.FixAllBoundaryEdges(c, copy);
                r.SetExternalConstraints(c);
            }
            r.ReduceToTriangleCount(target);
            return new DMesh3(copy, true);
        }

        [Fact]
        public void Lattice_NoStarAboveTheLimit_AndTheTargetIsReached()
        {
            DMesh3 lattice = Lattice();
            Assert.True(MaxValence(lattice) <= 12);
            int target = lattice.TriangleCount * 2 / 3 / 2 * 2;      // (a collapse removes two triangles)
            var timer = System.Diagnostics.Stopwatch.StartNew();
            DMesh3 reduced = Reduce(lattice, target);
            Assert.True(MaxValence(reduced) <= 64, "max valence " + MaxValence(reduced));
            Assert.Equal(target, reduced.TriangleCount);
            Assert.True(reduced.IsClosed());
            output.WriteLine($"{lattice.TriangleCount} -> {reduced.TriangleCount} triangles in {timer.Elapsed.TotalSeconds:F1} s, max valence {MaxValence(reduced)}");
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        [Theory]
        [MemberData(nameof(Frames))]
        public void Lattice_IsInvariantUnderSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 lattice = Lattice();
            int target = lattice.TriangleCount * 2 / 3 / 2 * 2;      // (a collapse removes two triangles)
            DMesh3 reduced = Reduce(lattice, target);
            DMesh3 moved = Reduce(Invariance.Transformed(lattice, s), target);
            Assert.Equal(target, moved.TriangleCount);
            Assert.True(MaxValence(moved) <= 64, name + ": max valence " + MaxValence(moved));
            if (s.IsExact)      // a power of two: the same mesh bit for bit
                Assert.Equal("", Invariance.Difference(reduced, Invariance.MappedBack(moved, s)));
        }

        internal static string HashOf(DMesh3 m) => Hash(m);

        static string Hash(DMesh3 m)
        {
            var sb = new StringBuilder();
            foreach (int v in m.VertexIndices()) { Vector3d p = m.GetVertex(v); sb.Append(BitConverter.DoubleToInt64Bits(p.x)).Append(',').Append(BitConverter.DoubleToInt64Bits(p.y)).Append(',').Append(BitConverter.DoubleToInt64Bits(p.z)).Append(';'); }
            foreach (int t in m.TriangleIndices()) { Index3i tri = m.GetTriangle(t); sb.Append(tri.a).Append(',').Append(tri.b).Append(',').Append(tri.c).Append(';'); }
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(sb.ToString()))).Replace("-", "").Substring(0, 16);
        }

        public static IEnumerable<object[]> Meshes()
        {
            yield return new object[] { "sphere" };
            yield return new object[] { "noisy sphere" };
            yield return new object[] { "torus" };
            yield return new object[] { "flat plate (open)" };
            yield return new object[] { "wavy plate (open)" };
            yield return new object[] { "cylinder" };
        }

        static DMesh3 Procedural(string name)
        {
            switch (name) {
                case "sphere": return ScenarioInputs.BumpySphere(16, 0);
                case "noisy sphere": {
                    DMesh3 m = ScenarioInputs.BumpySphere(16, 0.04);
                    var rnd = new Random(7);
                    foreach (int v in m.VertexIndices().ToList()) m.SetVertex(v, m.GetVertex(v) * (1 + 0.01 * (rnd.NextDouble() - 0.5)));
                    return m;
                }
                case "torus": return ScenarioInputs.ContouredTorus(new ScenarioInputs.TorusImplicit { R = 1, r = 0.4 }, 0.08);
                case "flat plate (open)": return ScenarioInputs.HeightGridMesh(40, 1, (x, y) => 0);
                case "wavy plate (open)": return ScenarioInputs.HeightGridMesh(40, 1, (x, y) => 0.1 * Math.Sin(5 * x) * Math.Cos(4 * y));
                case "cylinder": return ScenarioParts.Cylinder(0, 0, 0, 1.5, 0.5, 40);
                default: throw new ArgumentException(name);
            }
        }

        // the hashes of the reduction to half, recorded on master (before the limit): the result of a mesh that stays below the limit does not change, bit for bit
        static readonly Dictionary<string, string> Pinned = new Dictionary<string, string> {
            { "sphere", "A8FC019A3667DE80" }, { "noisy sphere", "DF17AFC5430991C7" }, { "torus", "C647B556027F6BDE" }, { "flat plate (open)", "E6DE2FB1D8E4464C" },
            { "wavy plate (open)", "FC0ACE150E44B1F7" }, { "cylinder", "3E22C8D2A7307642" },
        };

        // a disc with 160 fixed boundary vertices reduced to 160 triangles: 158 is the polygon without interior vertices, which only stars around a few vertices reach
        // (master: 160 triangles with a star of 142; the limit stops the stars at 64 and the reduction at 164, and StabilisationScenarioS5Tests takes that into account)
        [Fact]
        public void FixedBoundaryDisc_ReducedToThePolygonLimit_StopsAtTheStarLimit()
        {
            DMesh3 m = ScenarioInputs.HeightGridMesh(40, 2.0, (x, y) => 0.15 * Math.Sin(3 * x) * Math.Cos(2 * y));
            ScenarioInputs.Remesh(m, 0.04, 10, fixBoundary: true);
            DMesh3 disc = ScenarioInputs.Reduce(new DMesh3(m, true), 160, fixBoundary: true);
            Assert.InRange(disc.TriangleCount, 158, 170);
            Assert.True(MaxValence(disc) <= 64, "max valence " + MaxValence(disc));
        }

        // an input that already has a vertex above 64 triangles (the cap centres of a cylinder of 128 slices) can reduce differently: the hash of master is
        // 523718BFF973E17A, with the limit 9C352775C6512587; the target is reached, closed, and no valence is raised above its own (the caps keep their 67 to 128)
        [Fact]
        public void Cylinder128_WithCapCentresAboveTheLimit_ReducesDifferentlyFromMaster()
        {
            DMesh3 cyl = ScenarioParts.Cylinder(0, 0, 0, 1.5, 0.5, 128);
            DMesh3 reduced = Reduce(cyl, cyl.TriangleCount / 2);
            Assert.Equal(cyl.TriangleCount / 2, reduced.TriangleCount);
            Assert.True(reduced.IsClosed());
            Assert.True(MaxValence(reduced) <= MaxValence(cyl));
            Assert.Equal("9C352775C6512587", Hash(reduced));
        }

        [Theory]
        [MemberData(nameof(Meshes))]
        public void Output_IsTheOneOfMaster_WhereNoStarForms(string name)
        {
            DMesh3 m = Procedural(name);
            DMesh3 reduced = Reduce(m, Math.Max(8, m.TriangleCount / 2), !m.IsClosed());
            Assert.Equal(Pinned[name], Hash(reduced));
        }
    }
}
