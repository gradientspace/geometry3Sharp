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
    /// #1994: WindingContouring.OrientedCopy of far-apart scenes with open plates. The scenes are outward oriented, so nothing may be reversed
    /// (as the input is given), in every frame of Similarity.All().
    /// </summary>
    public class WindingContouringOrientedCopyFrameTests
    {
        readonly ITestOutputHelper output;
        public WindingContouringOrientedCopyFrameTests(ITestOutputHelper output) { this.output = output; }

        // the scenes of #1930 / #1985: each part 3 closed thin boxes and one with a triangle missing, the parts 40 apart along x
        static DMesh3 PlatePart(int seed, Vector3d at)
        {
            var rnd = new Random(seed);
            DMesh3 m = new DMesh3();
            for (int i = 0; i < 4; ++i) {
                var c = new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble());
                var e = new Vector3d(0.3 + 0.2 * rnd.NextDouble(), 0.02 + 0.03 * rnd.NextDouble(), 0.3);
                var b = new TrivialBox3Generator() { Box = new Box3d(c, e) }.Generate().MakeDMesh();
                var axis = new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5).Normalized;
                MeshTransforms.Rotate(b, c, PortableMath.AxisAngleD(axis, 360 * rnd.NextDouble()));
                if (i == 0)
                    b.RemoveTriangle(3, true, false);
                MeshTransforms.Translate(b, at);
                MeshEditor.Append(m, b);
            }
            return m;
        }

        static DMesh3 PlateScene(int parts)
        {
            DMesh3 m = new DMesh3();
            for (int p = 0; p < parts; ++p)
                MeshEditor.Append(m, PlatePart(100 + p, new Vector3d(40 * p, 0, 0)));
            return m;
        }

        // the number of triangles of the copy that run the other way round than the same triangle of the input (the copy is compacted in order)
        static int Reversed(DMesh3 input, DMesh3 copy)
        {
            Assert.Equal(input.TriangleCount, copy.TriangleCount);
            int n = 0;
            var ct = copy.TriangleIndices().GetEnumerator();
            foreach (int t in input.TriangleIndices()) {
                ct.MoveNext();
                Index3i a = input.GetTriangle(t), b = copy.GetTriangle(ct.Current);
                Vector3d[] pa = { input.GetVertex(a.a), input.GetVertex(a.b), input.GetVertex(a.c) };
                Vector3d[] pb = { copy.GetVertex(b.a), copy.GetVertex(b.b), copy.GetVertex(b.c) };
                bool same = false;
                for (int s = 0; s < 3 && !same; ++s)
                    same = pa[0] == pb[s] && pa[1] == pb[(s + 1) % 3] && pa[2] == pb[(s + 2) % 3];
                if (!same) n++;
            }
            return n;
        }

        public static IEnumerable<object[]> Cases()
        {
            foreach (int parts in new[] { 16, 32 })
                foreach (var s in Similarity.All())
                    yield return new object[] { parts, s.Name };
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void OpenPlateScene_IsNotTurnedInsideOut_InAnyFrame(int parts, string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 scene = Invariance.Transformed(PlateScene(parts), s);
            DMesh3 copy = WindingContouring.OrientedCopy(scene);
            int rev = Reversed(scene, copy);
            output.WriteLine($"{parts} parts, {name}: {rev} of {scene.TriangleCount} triangles reversed");
            Assert.Equal(0, rev);
        }

        // the copy is the scene's, scaled, in the 2^k frames: bit for bit, as the decision does not depend on the frame
        [Theory]
        [InlineData(16)]
        [InlineData(32)]
        public void OpenPlateScene_Pow2Frames_GiveTheSameCopy_BitForBit(int parts)
        {
            DMesh3 scene = PlateScene(parts), reference = WindingContouring.OrientedCopy(scene);
            foreach (var s in Similarity.All().Where(f => f.IsExact)) {
                DMesh3 copy = WindingContouring.OrientedCopy(Invariance.Transformed(scene, s));
                Assert.Equal("", Invariance.Difference(reference, Invariance.MappedBack(copy, s)));
            }
        }

        // the whole scene inside out: its closed components are inside out for themselves and are reversed in every frame (36 triangles per part: three
        // boxes); the open box of a part has no volume of its own and stays as given (the same in every frame)
        [Theory]
        [MemberData(nameof(Cases))]
        public void InsideOutOpenPlateScene_IsReversedAsAWhole_InAnyFrame(int parts, string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 outward = Invariance.Transformed(PlateScene(parts), s);
            DMesh3 inside = new DMesh3(outward);
            inside.ReverseOrientation(false);
            DMesh3 copy = WindingContouring.OrientedCopy(inside);
            Assert.Equal(36 * parts, Reversed(inside, copy));
        }

        static DMesh3 OpenBox(Vector3d at)
        {
            DMesh3 box = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(1, 2, 3)) }.Generate().MakeDMesh();
            box.RemoveTriangle(3, true, false);
            MeshTransforms.Translate(box, at);
            return box;
        }

        static DMesh3 Sheet(Vector3d at)
        {
            DMesh3 sheet = new GridBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(2, 1, 0.0)), EdgeVertices = 4 }.Generate().MakeDMesh();
            // (the generator's box is flat in z, with a top and a bottom face of the same positions, a closed solid of no thickness: keep the top face only)
            foreach (int t in sheet.TriangleIndices().ToArray())
                if (sheet.GetTriNormal(t).z < 0.5) sheet.RemoveTriangle(t, true, false);
            MeshTransforms.Translate(sheet, at);
            return sheet;
        }

        // a nearly closed open box is outward whatever its offset from the origin (its hole flux there is 0.1 x 300 against a volume of 48 for
        // the box: the old rule decided by the offset), an inside-out one is reversed, in every offset
        [Theory]
        [InlineData(0, 0, 0)]
        [InlineData(300, 0, 0)]
        [InlineData(-300, 0, 0)]
        [InlineData(0, 3e5, -2e4)]
        [InlineData(5.6e6, 3.5e5, 100)]
        public void NearlyClosedOpenBox_IsOutward_AtAnyOffset(double x, double y, double z)
        {
            DMesh3 box = OpenBox(new Vector3d(x, y, z));
            Assert.Equal(0, Reversed(box, WindingContouring.OrientedCopy(box)));
            DMesh3 inside = new DMesh3(box);
            inside.ReverseOrientation(false);
            Assert.Equal(inside.TriangleCount, Reversed(inside, WindingContouring.OrientedCopy(inside)));
        }

        // a flat sheet has no volume: it keeps the orientation it has, in either direction, at any offset and in every frame
        [Theory]
        [MemberData(nameof(SheetCases))]
        public void FlatSheet_KeepsItsOrientation(double x, bool down, string name)
        {
            DMesh3 sheet = Invariance.Transformed(Sheet(new Vector3d(x, 0, 0)), Similarity.ByName(name));
            Assert.True(sheet.TriangleCount > 0);
            if (down) sheet.ReverseOrientation(false);
            Assert.Equal(0, Reversed(sheet, WindingContouring.OrientedCopy(sheet)));
        }

        public static IEnumerable<object[]> SheetCases()
        {
            foreach (double x in new[] { 0.0, 300, -300 })
                foreach (bool down in new[] { false, true })
                    foreach (var s in Similarity.All())
                        yield return new object[] { x, down, s.Name };
        }
    }
}
