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
        // boxes); the open box of a part has its full volume but is outvoted by the closed ones (the sum of the capped volumes of the part is positive after their
        // reversal), so the whole is not reversed again and the open box stays as given (the same in every frame)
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

        // ---- closed by position: soups and meshes split along their creases (#1994 review) ----

        static DMesh3 BoxSplit(bool soup)
        {
            DMesh3 box = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(1, 2, 3)), NoSharedVertices = true }.Generate().MakeDMesh();
            if (!soup)
                return box;
            var m = new DMesh3();
            foreach (int t in box.TriangleIndices()) {
                Index3i tv = box.GetTriangle(t);
                m.AppendTriangle(m.AppendVertex(box.GetVertex(tv.a)), m.AppendVertex(box.GetVertex(tv.b)), m.AppendVertex(box.GetVertex(tv.c)));
            }
            return m;
        }

        public static IEnumerable<object[]> SplitBoxCases()
        {
            foreach (bool soup in new[] { false, true })
                foreach (var s in Similarity.All())
                    yield return new object[] { soup, s.Name };
        }

        // a closed box with a vertex per face, or a soup of its 12 triangles: closed by position, so no cap is needed and an inside-out one is reversed, as on master
        [Theory]
        [MemberData(nameof(SplitBoxCases))]
        public void ClosedByPosition_Soup_AndCreaseSplitBox_InsideOutIsReversed_OutwardIsKept(bool soup, string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 outward = Invariance.Transformed(BoxSplit(soup), s);
            Assert.Equal(0, Reversed(outward, WindingContouring.OrientedCopy(outward)));
            DMesh3 inside = new DMesh3(outward);
            inside.ReverseOrientation(false);
            Assert.Equal(inside.TriangleCount, Reversed(inside, WindingContouring.OrientedCopy(inside)));
            // (the winding number at the center is +1 after it, as for a welded box)
            Assert.True(new DMeshAABBTree3(WindingContouring.OrientedCopy(inside), true).WindingNumber(outward.GetBounds().Center) > 0.5);
        }

        // a soup that is open by position still gets its cap: the box with a triangle missing, as a soup, at 0 and +-300, outward kept, inward reversed
        [Theory]
        [InlineData(0)]
        [InlineData(300)]
        [InlineData(-300)]
        public void OpenByPosition_Soup_StillCaps(double x)
        {
            DMesh3 soup = BoxSplit(true);
            soup.RemoveTriangle(3, true, false);
            MeshTransforms.Translate(soup, new Vector3d(x, 0, 0));
            Assert.Equal(0, Reversed(soup, WindingContouring.OrientedCopy(soup)));
            DMesh3 inside = new DMesh3(soup);
            inside.ReverseOrientation(false);
            Assert.Equal(inside.TriangleCount, Reversed(inside, WindingContouring.OrientedCopy(inside)));
        }

        static DMesh3 Octahedron(double r, bool inward)
        {
            var m = new DMesh3();
            var v = new[] { new Vector3d(r, 0, 0), new Vector3d(-r, 0, 0), new Vector3d(0, r, 0), new Vector3d(0, -r, 0), new Vector3d(0, 0, r), new Vector3d(0, 0, -r) };
            int[] id = v.Select(p => m.AppendVertex(p)).ToArray();
            foreach (var (a, b, c) in new[] { (0, 2, 4), (2, 1, 4), (1, 3, 4), (3, 0, 4), (2, 0, 5), (1, 2, 5), (3, 1, 5), (0, 3, 5) })
                m.AppendTriangle(id[a], id[inward ? c : b], id[inward ? b : c]);
            return m;
        }

        // the summation term of the bound is needed: an outward octahedron r = 1 (4/3), 20 outward ones of r = 2^-17 (each term below half an ulp of the
        // running sum, all lost one by one), an inward one r = 1 and an inward one r = 5 2^-18, all centered at 0 (so the center is exactly 0). The exact
        // volume is positive, 20 (4/3) 2^-51 - (4/3) 125 2^-54 > 0, the computed one is about -9.3e-15: with the term it is a tie, without it the mesh is
        // reversed although it is outward
        [Fact]
        public void SummationTerm_IsNeeded()
        {
            var m = new DMesh3();
            MeshEditor.Append(m, Octahedron(1, false));
            for (int i = 0; i < 20; ++i) MeshEditor.Append(m, Octahedron(Math.Pow(2, -17), false));
            MeshEditor.Append(m, Octahedron(1, true));
            MeshEditor.Append(m, Octahedron(5 * Math.Pow(2, -18), true));
            Assert.False(WindingContouring.InsideOutAsAWhole(m));
        }

        // the arithmetic runs in a power-of-two frame: a box of half-size 1e103 or 1e150 (volumes of 1e309 and 1e450 overflow a double), 2^600, 2^-600 and 1e-300 (volumes that
        // underflow) is decided like a unit box: inward reversed, outward kept
        [Theory]
        [InlineData(1e103)]
        [InlineData(1e150)]
        [InlineData(1.0e300)]
        [InlineData(1e-300)]
        [InlineData(2.0e-150)]
        public void ExtremeScales_DecideLikeAUnitBox(double s)
        {
            DMesh3 outward = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(s, 2 * s, 3 * s)) }.Generate().MakeDMesh();
            DMesh3 inward = new DMesh3(outward);
            inward.ReverseOrientation(false);
            Assert.False(WindingContouring.InsideOutAsAWhole(outward));
            Assert.True(WindingContouring.InsideOutAsAWhole(inward));
        }

        [Theory]
        [InlineData(600)]
        [InlineData(-600)]
        public void ExtremePowersOfTwo_DecideLikeAUnitBox(int k)
        {
            double s = Math.Pow(2, k);
            DMesh3 outward = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(s, 2 * s, 3 * s)) }.Generate().MakeDMesh();
            DMesh3 inward = new DMesh3(outward);
            inward.ReverseOrientation(false);
            Assert.False(WindingContouring.InsideOutAsAWhole(outward));
            Assert.True(WindingContouring.InsideOutAsAWhole(inward));
        }
    }
}
