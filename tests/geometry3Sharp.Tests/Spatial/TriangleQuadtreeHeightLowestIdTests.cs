using System;
using System.Collections.Generic;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// TriangleQuadtree2d.TryGetHeight with overlapping triangles: of several exact hits the lowest ID gives the height (the guide's claim, #1786). The
    /// search stopped at the first exact hit in the tree's order, which depends on the history of building and inserting: after Insert a newer,
    /// higher ID won over an older one at the same place.
    /// </summary>
    public class TriangleQuadtreeHeightLowestIdTests
    {
        static Triangle3d Tri(double x, double y, double size, double z) =>
            new Triangle3d(new Vector3d(x, y, z), new Vector3d(x + size, y, z), new Vector3d(x, y + size, z));

        // the overlapping triangle inserted after a bulk build has the higher ID: the older one gives the height, in every frame of the plane
        // Guide claim: analysis-and-queries#quadtree
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void Inserted_OverlappingTriangle_TheLowerIdGivesTheHeight(string name)
        {
            Similarity s = Similarity.ByName(name);
            Func<Triangle3d, Triangle3d> map = t => new Triangle3d(s.Apply(t.V0), s.Apply(t.V1), s.Apply(t.V2));
            var tree = new TriangleQuadtree2d(new[] { map(Tri(0, 0, 10, 5)) });
            int id = tree.Insert(map(Tri(0, 0, 10, 9)));
            Assert.Equal(1, id);
            Vector2d p = s.Apply2d(new Vector2d(2, 2));
            foreach (double tol in new[] { 0.0, s.ApplyLength(0.01) }) {
                Assert.True(tree.TryGetHeight(p, out double h, tol));
                Assert.Equal(s.Apply(new Vector3d(0, 0, 5)).z, h);
            }
            // inserted first, it is the lower ID: its height
            var other = new TriangleQuadtree2d();
            other.Insert(map(Tri(0, 0, 10, 9)));
            other.Insert(map(Tri(0, 0, 10, 5)));
            Assert.True(other.TryGetHeight(p, out double h2, 0));
            Assert.Equal(s.Apply(new Vector3d(0, 0, 9)).z, h2);
        }

        // a small triangle of the lower ID deep in the tree and a large one of a higher ID near the root (many small fillers force the depth),
        // in both orders of their IDs: the lower ID gives the height
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DifferentDepths_TheLowerIdGivesTheHeight(bool largeFirst)
        {
            var small = Tri(1.9, 1.9, 0.3, 5);
            var large = new Triangle3d(new Vector3d(-100, -100, 9), new Vector3d(300, -100, 9), new Vector3d(-100, 300, 9));      // (contains (2, 2))
            var tris = largeFirst ? new List<Triangle3d> { large, small } : new List<Triangle3d> { small, large };
            var rnd = new Random(1);
            for (int i = 0; i < 2000; ++i) {
                double x = rnd.NextDouble() * 200 - 100, y = rnd.NextDouble() * 200 - 100;
                if (Math.Abs(x - 2) < 1 && Math.Abs(y - 2) < 1) continue;
                tris.Add(Tri(x, y, 0.01, 0));
            }
            double expected = largeFirst ? 9 : 5;
            foreach (bool parallel in new[] { false, true }) {
                var tree = new TriangleQuadtree2d(tris, parallel);
                Assert.True(tree.TryGetHeight(new Vector2d(2, 2), out double h, 0));
                Assert.Equal(expected, h);
                // the same triangles inserted one by one, in reverse order: the IDs differ, the rule is the same
                var inserted = new TriangleQuadtree2d();
                for (int i = tris.Count - 1; i >= 0; --i) inserted.Insert(tris[i]);
                Assert.True(inserted.TryGetHeight(new Vector2d(2, 2), out double hi, 0));
                Assert.Equal(largeFirst ? 5 : 9, hi);      // (reversed: the other one has the lower ID)
            }
        }

        // an exact hit takes precedence over a tolerance hit of a lower ID (the lowest ID decides among exact hits only)
        [Fact]
        public void ExactHit_BeatsALowerIdToleranceHit()
        {
            var tree = new TriangleQuadtree2d(new[] { Tri(2.005, 2.005, 1, 5), Tri(0, 0, 10, 9) });
            Assert.True(tree.TryGetHeight(new Vector2d(2, 2), out double h, 0.01));
            Assert.Equal(9.0, h);
            Assert.True(tree.TryGetHeight(new Vector2d(2.5, 2.5), out double h0, 0.01));      // (both exact: the lower ID)
            Assert.Equal(5.0, h0);
        }

        // reuse: removing the lower ID gives the next one's height; the tree's queries do not keep state
        [Fact]
        public void Remove_TheNextLowestIdGivesTheHeight()
        {
            var tree = new TriangleQuadtree2d(new[] { Tri(0, 0, 10, 5), Tri(0, 0, 10, 7), Tri(0, 0, 10, 9) });
            Assert.True(tree.TryGetHeight(new Vector2d(2, 2), out double h0, 0)); Assert.Equal(5.0, h0);
            tree.Remove(0);
            Assert.True(tree.TryGetHeight(new Vector2d(2, 2), out double h1, 0)); Assert.Equal(7.0, h1);
            Assert.True(tree.TryGetHeight(new Vector2d(2, 2), out double h2, 0)); Assert.Equal(7.0, h2);
        }
    }
}
