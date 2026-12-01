using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
namespace geometry3Sharp.Tests
{
    // (#2051) The wedges of two collinear edges that meet at a vertex in the middle of a straight crease of two coplanar patches (the Outward or Inward offset of a
    // generic, rotated solid) must have the same cap there bit for bit: the miter point was computed from the first of the two face normals the edge listed, u . n1 or
    // u . n2, which differ in the last bit, and the two caps then differed by an ulp: the exact union kept the hair-thin membrane between them, a result vertex on the input
    // surface, and the verification refused the offset (Failed, "result vertex distance (0*d) is below offset distance bound (0.9*d)")
    public class MeshMiteredOffsetCreaseVertexTests
    {
        // the closed convex polytope of the issue (13 vertices, 22 triangles; one face is folded by 3e-6 rad)
        static DMesh3 FoldedPolytope()
        {
        var verts = new[] {
            new Vector3d(0.8175631216621253, -0.04290612257729198, 1.074156375608298),
            new Vector3d(1.4479659357653722, -0.4378703744198259, -0.46974349551397776),
            new Vector3d(1.2453629310049137, 0.9672451207967865, -0.9728792869160291),
            new Vector3d(-1.631433207198727, 1.0499895100359433, 1.1381103400626458),
            new Vector3d(-0.9549673825438222, 0.771536289379984, -1.2957824486435525),
            new Vector3d(-0.3961428989685145, -1.258730196612449, -0.06761970999901945),
            new Vector3d(-0.5175248610611488, -1.5088709747460012, 0.9090227475859498),
            new Vector3d(1.1556523673440062, 1.147734185844131, -1.062402032751322),
            new Vector3d(-0.2185835930248783, 0.8555396353132738, -1.5114197149847066),
            new Vector3d(-0.29352944230318156, 1.2720078874873384, 1.182625050170113),
            new Vector3d(1.15810475634852, -1.188373395870026, 0.9688906428693193),
            new Vector3d(0.8280425849623526, -0.8974631516956763, -0.573401232714005),
            new Vector3d(1.5028205241340573, -0.8183123317956102, -0.3335174554746944) };
        var tris = new[] { (0, 1, 2), (3, 4, 5), (3, 5, 6), (7, 8, 4), (7, 4, 3), (7, 3, 9), (10, 6, 5), (10, 5, 11), (10, 11, 12), (6, 10, 0), (6, 0, 9), (6, 9, 3), (8, 7, 2), (8, 2, 1), (8, 1, 12), (8, 12, 11), (5, 4, 8), (5, 8, 11), (9, 0, 2), (9, 2, 7), (12, 1, 0), (12, 0, 10) };
        var mesh = new DMesh3();
        foreach (var v in verts) mesh.AppendVertex(v);
        foreach (var (a, b, c) in tris) mesh.AppendTriangle(a, b, c);
            return mesh;
        }

        static MeshMiteredOffset Run(DMesh3 m, MeshMiteredOffset.OffsetModes mode, double d, double miterLimit = 4.0, bool safe = true)
        {
            var op = new MeshMiteredOffset { Mesh = m, Mode = mode, Distance = d, MiterLimit = miterLimit, SafeRounding = safe };
            op.Compute();
            return op;
        }

        static void AssertOffsetSucceeded(MeshMiteredOffset op, DMesh3 input, double d, string label, bool clean = true)
        {
            Assert.True(op.Status == MeshMiteredOffset.OffsetStatus.Success, label + ": " + op.Status + " " + op.Error);
            if (clean) Assert.Equal("", MeshRobustRepair.NotCleanReason(op.Result, checkSelfIntersections: true));
            // the outer offset contains the input and its surface lies at least 0.9 d from it everywhere (the verification's bound, re-checked here on every vertex)
            Assert.True(Invariance.Volume(op.Result) > Invariance.Volume(input), label);
            var tree = new DMeshAABBTree3(input, true);
            foreach (int v in op.Result.VertexIndices())
            {
                tree.FindNearestTriangleByClosestPoint(op.Result.GetVertex(v), out double dist);
                Assert.True(dist >= 0.9 * d, label + ": vertex at " + dist / d + " d");
            }
        }

        [Theory]
        [InlineData(0.05)]
        [InlineData(0.09)]
        [InlineData(0.12)]
        public void FoldedPolytope_Outward_Succeeds(double d)
        {
            DMesh3 mesh = FoldedPolytope();
            AssertOffsetSucceeded(Run(mesh, MeshMiteredOffset.OffsetModes.Outward, d), mesh, d, "d " + d);
            // without the rounding repair as well (the same boolean, no snapping)
            AssertOffsetSucceeded(Run(mesh, MeshMiteredOffset.OffsetModes.Outward, d, safe: false), mesh, d, "d " + d + " unrounded", clean: false);
        }

        // a box with a vertex in the middle of one straight edge (the two triangles next to it split), a random rotation and a shuffled triangle order: generic normals, so the two
        // collinear wedges list their faces in either order. (seed, variant, d, miter limit): each failed on master
        static DMesh3 BoxWithCreaseVertex(int seed, int variant)
        {
            var rng = new Random(seed);
            var m = new DMesh3();
            var v = new int[8];
            for (int i = 0; i < 8; ++i) v[i] = m.AppendVertex(new Vector3d((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1.3 : 1.3, (i & 4) == 0 ? -0.9 : 0.9));
            int mid = m.AppendVertex(new Vector3d(0.1 * variant, -1.3, -0.9));
            m.AppendTriangle(v[0], v[2], v[3]); m.AppendTriangle(v[0], v[3], mid); m.AppendTriangle(mid, v[3], v[1]);
            m.AppendTriangle(v[4], v[5], v[7]); m.AppendTriangle(v[4], v[7], v[6]);
            m.AppendTriangle(v[0], mid, v[5]); m.AppendTriangle(mid, v[1], v[5]); m.AppendTriangle(v[0], v[5], v[4]);
            m.AppendTriangle(v[2], v[6], v[7]); m.AppendTriangle(v[2], v[7], v[3]);
            m.AppendTriangle(v[0], v[4], v[6]); m.AppendTriangle(v[0], v[6], v[2]);
            m.AppendTriangle(v[1], v[3], v[7]); m.AppendTriangle(v[1], v[7], v[5]);
            Vector3d ax = new Vector3d(rng.NextDouble() - .5, rng.NextDouble() - .5, rng.NextDouble() - .5).Normalized;
            var q = new Quaterniond(ax, 360.0 * rng.NextDouble());
            foreach (int vid in m.VertexIndices().ToList()) m.SetVertex(vid, q * m.GetVertex(vid));
            var rr = new Random(seed * 7 + variant);
            var tl = m.TriangleIndices().Select(t => m.GetTriangle(t)).OrderBy(_ => rr.Next()).ToList();
            var r = new DMesh3();
            foreach (int vid in m.VertexIndices()) r.AppendVertex(m.GetVertex(vid));
            foreach (var f in tl)
            {
                int k = rr.Next(3);
                r.AppendTriangle(k == 0 ? f.a : k == 1 ? f.b : f.c, k == 0 ? f.b : k == 1 ? f.c : f.a, k == 0 ? f.c : k == 1 ? f.a : f.b);
            }
            return r;
        }

        [Theory]
        [InlineData(4, 0, 0.11, 4.0)]
        [InlineData(8, 2, 0.11, 4.0)]
        [InlineData(14, 0, 0.11, 4.0)]
        [InlineData(15, 2, 0.05, 4.0)]
        [InlineData(1, 2, 0.05, 1.0)]
        [InlineData(4, 0, 0.11, 1.0)]
        [InlineData(5, 2, 0.05, 1.0)]
        [InlineData(1, 2, 0.05, 1.2)]
        [InlineData(4, 0, 0.05, 1.2)]
        [InlineData(6, 2, 0.05, 1.2)]
        public void CreaseVertex_Outward_Succeeds(int seed, int variant, double d, double miterLimit)
        {
            DMesh3 mesh = BoxWithCreaseVertex(seed, variant);
            Assert.True(mesh.IsClosed());
            AssertOffsetSucceeded(Run(mesh, MeshMiteredOffset.OffsetModes.Outward, d, miterLimit), mesh, d, $"seed {seed} variant {variant} d {d} miter {miterLimit}");
        }

        // the result does not depend on the order in which the faces are listed: two orders of the same mesh give one volume within 1e-6 (the two caps of the vertex are the same
        // either way), for six seeds (on master the order decides whether the offset succeeds at all)
        [Fact]
        public void CreaseVertex_Outward_VolumeDoesNotDependOnTheTriangleOrder()
        {
            for (int seed = 40; seed < 46; ++seed)
            {
                DMesh3 a = BoxWithCreaseVertex(seed, 1);
                var b = new DMesh3();
                foreach (int vid in a.VertexIndices()) b.AppendVertex(a.GetVertex(vid));
                foreach (int t in a.TriangleIndices().Reverse()) { Index3i f = a.GetTriangle(t); b.AppendTriangle(f.a, f.b, f.c); }
                var oa = Run(a, MeshMiteredOffset.OffsetModes.Outward, 0.08);
                var ob = Run(b, MeshMiteredOffset.OffsetModes.Outward, 0.08);
                AssertOffsetSucceeded(oa, a, 0.08, "seed " + seed);
                AssertOffsetSucceeded(ob, b, 0.08, "seed " + seed + " reversed");
                double va = Invariance.Volume(oa.Result), vb = Invariance.Volume(ob.Result);
                Assert.InRange(vb, va * (1 - 1e-6), va * (1 + 1e-6));   // (the rounding repair snaps the two orders' vertices differently, by far less than 1e-6 of the volume)
            }
        }

        // invariance over Similarity.All(): the 2^k frames give the scaled result bit for bit, every other frame (rotated, translated, UTM) a clean offset with every
        // vertex at least 0.9 d from the input
        [Theory]
        [InlineData(-1, 0, 0.09, 4.0)]      // the folded polytope of the issue
        [InlineData(4, 0, 0.11, 4.0)]
        [InlineData(1, 2, 0.05, 1.0)]       // the bevel branch
        public void CreaseVertex_Outward_EveryFrameSucceeds_Pow2FramesBitForBit(int seed, int variant, double d, double miterLimit)
        {
            DMesh3 input = seed < 0 ? FoldedPolytope() : BoxWithCreaseVertex(seed, variant);
            var reference = Run(input, MeshMiteredOffset.OffsetModes.Outward, d, miterLimit);
            AssertOffsetSucceeded(reference, input, d, "reference");
            int exactFrames = 0;
            foreach (Similarity s in Similarity.All())
            {
                DMesh3 framed = Invariance.Transformed(input, s);
                double ds = s.ApplyLength(d);
                var op = Run(framed, MeshMiteredOffset.OffsetModes.Outward, ds, miterLimit);
                AssertOffsetSucceeded(op, framed, ds, s.Name);
                if (s.IsExact && s.Scale != 1 && s.IsRotated == false && s.Translation == Vector3d.Zero)
                {
                    ++exactFrames;
                    Assert.Equal("", Invariance.Difference(reference.Result, Invariance.MappedBack(op.Result, s)));
                }
            }
            Assert.True(exactFrames > 0);
        }
    }
}
