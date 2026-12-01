using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
namespace geometry3Sharp.Tests
{
    // (#2062) The rule that classifies a lost rim corner (thin_rim_corner_lost) and its helpers, on synthetic data: every condition and both sides of every threshold pinned. These tests use
    // internal members of the library (the rule, the face counts, ThinBladeRefusal), so they are in a file of their own: the behaviour tests of the thin blade
    // (MeshMiteredOffsetThinBladeTests) use only the public API and run against the library of the base branch.
    public class MeshMiteredOffsetThinBladeRuleTests
    {
        // the test-local constants of the behaviour tests are the library's
        [Fact]
        public void TheConstantsOfTheBehaviourTests_AreTheLibrarys()
        {
            Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, MeshMiteredOffsetThinBladeTests.ThinBladeRefusalText);
            Assert.Equal(MeshMiteredOffset.CoplanarDotThreshold, MeshMiteredOffsetThinBladeTests.CoplanarDotThresholdValue);
        }

        // ---- the refusal rule itself, on synthetic data (thin_rim_corner_lost): every condition and both sides of every threshold pinned ----

        // vertex 0 at the origin; face 0 (top, normal +z) and face 1 (bottom, normal (s, 0, -1) normalized: |n0 + n1| about s); edges from vertex 0 to the vertices given, each between
        // faces 0 and 1; faces 2 and 3 are another pair (a second umbrella of the vertex when umbSet leaves them out)
        static bool Lost(double sum, Vector3d[] ends, bool merged = true, int[] umb = null, int nearEdges = -1, int[] patchFaces = null)
        {
            var verts = new List<Vector3d> { Vector3d.Zero };
            verts.AddRange(ends);
            var normals = new Vector3d[4];
            normals[0] = new Vector3d(0, 0, 1);
            normals[1] = new Vector3d(sum, 0, -1).Normalized;
            normals[2] = normals[0]; normals[3] = normals[1];
            var edges = new List<MeshMiteredOffset.ConvexEdgeInfo>();
            for (int e = 0; e < ends.Length; ++e)
            {
                bool second = umb != null && e >= (nearEdges < 0 ? ends.Length : nearEdges);
                edges.Add(new MeshMiteredOffset.ConvexEdgeInfo { triA = second ? 2 : 0, triB = second ? 3 : 1, endU = 0, endV = e + 1 });
            }
            patchFaces = patchFaces ?? (merged ? new[] { 2, 2, 2, 2 } : new[] { 1, 1, 1, 1 });
            var umbSet = new HashSet<int>(umb ?? new[] { 0, 1, 2, 3 });
            return MeshMiteredOffset.thin_rim_corner_lost(edges, 0, umbSet, verts.ToArray(), normals, patchFaces);
        }

        static readonly Vector3d East = new Vector3d(1, 0, 0), West = new Vector3d(-1, 0, 0), NorthWest = new Vector3d(-0.3, 1, 0);

        [Fact]
        public void Rule_TwoNonCollinearNearAntiparallelEdgesOfAMergedPatch_AreARimVertex()
        {
            Assert.True(Lost(1e-6, new[] { East, NorthWest }));
            Assert.True(Lost(1.15e-5, new[] { East, NorthWest }));      // the largest sum of a merged blade found in a search of 4000 (above 1e-5: pins the threshold from below)
            Assert.True(Lost(5e-5, new[] { East, NorthWest }));
            Assert.True(Lost(9.9e-5, new[] { East, NorthWest }));
        }

        [Fact]
        public void Rule_AboveTheNearRazorThreshold_IsNotARimVertex()
        {
            Assert.False(Lost(1.01e-4, new[] { East, NorthWest }));
            Assert.False(Lost(1e-3, new[] { East, NorthWest }));
            Assert.False(Lost(1e-2, new[] { East, NorthWest }));
        }

        [Fact]
        public void Rule_TheTwoHalvesOfAStraightTip_AreNotARimVertex()
        {
            Assert.False(Lost(5e-5, new[] { East, West }));
            Assert.False(Lost(1e-6, new[] { East, West }));
            // collinear within the coplanar threshold: the directions are opposite up to 1.41e-5 rad (1 - cos = 1e-10): 1e-5 is collinear, 2e-5 is not
            Vector3d Turned(double delta) => new Vector3d(-Math.Cos(delta), Math.Sin(delta), 0);
            Assert.False(Lost(5e-5, new[] { East, Turned(1e-5) }));
            Assert.True(Lost(5e-5, new[] { East, Turned(2e-5) }));
        }

        [Fact]
        public void Rule_NeedsAMergedPatch_AndTwoNearEdges()
        {
            Assert.False(Lost(5e-5, new[] { East, NorthWest }, merged: false));
            Assert.False(Lost(5e-5, new[] { East }));
            Assert.False(Lost(5e-5, new Vector3d[0]));
        }

        // a vertex with two umbrellas (a bowtie): only the edges of the umbrella of the corner count
        [Fact]
        public void Rule_OnlyTheEdgesOfTheUmbrellaCount()
        {
            // edges 0 (faces 0, 1) in the umbrella {0, 1}; edge 1 (faces 2, 3) of the other umbrella: one near edge in the umbrella, one outside
            Assert.False(Lost(5e-5, new[] { East, NorthWest }, umb: new[] { 0, 1 }, nearEdges: 1));
            // with both umbrellas in the set the same data is a rim vertex
            Assert.True(Lost(5e-5, new[] { East, NorthWest }, umb: new[] { 0, 1, 2, 3 }, nearEdges: 1));
        }

        // the counts of the faces of each patch (a mutant that counts one too many made every singleton patch count as merged)
        [Fact]
        public void PatchFaceCounts_AreTheSizesOfTheGroups()
        {
            Assert.Equal(new[] { 1, 2, 2, 3, 3, 3, 1 }, MeshMiteredOffset.patch_face_counts(new[] { 7, 4, 4, 0, 0, 0, 9 }));
            Assert.Empty(MeshMiteredOffset.patch_face_counts(new int[0]));
        }

        // the merged patch may be either face of the edge (a mutant looked at the second face only)
        [Fact]
        public void Rule_TheMergedFaceCanBeEitherOfTheEdge()
        {
            Assert.True(Lost(5e-5, new[] { East, NorthWest }, patchFaces: new[] { 2, 1, 1, 1 }));       // only the first face of each edge is merged
            Assert.True(Lost(5e-5, new[] { East, NorthWest }, patchFaces: new[] { 1, 2, 1, 1 }));       // only the second
            Assert.False(Lost(5e-5, new[] { East, NorthWest }, patchFaces: new[] { 1, 1, 2, 2 }));      // only the faces of another umbrella
        }
    }
}
