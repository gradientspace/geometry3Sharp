using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
namespace geometry3Sharp.Tests
{
    // (#2062) The Outward offset of a thin blade: a closed tetrahedron whose tip is two faces that fold back onto each other. Where its bottom faces are within CoplanarDotThreshold of each
    // other (1 - dot < 1e-10: a tip thinner than about 1.8e-6 of its length) they become one patch with the mean normal, which is no longer perpendicular to the creases of its own
    // faces; for the top face against that patch (normals antiparallel within a few 1e-6) the bevel direction of the wedge is the direction of the tilt, the corner polyhedra of the rim
    // vertices are dropped and the offset has a notch at each. That was refused late, by the verification of the result ("result vertex distance (0*d) ..."); it is now refused
    // when the lost rim corner is detected, with a message that names the limit (MeshMiteredOffset.ThinBladeRefusal). The redesign of the sheet-rim corner that would
    // make it succeed is left to #2062.
    public class MeshMiteredOffsetThinBladeTests
    {
        // thin tetrahedron: the edge (a, b), a third vertex c in the plane of the top face, and a fourth c2 a distance t below that plane (on the line b - c, so its side face is a sliver)
        static DMesh3 Blade(double t)
        {
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(-1, 0, 0)), b = m.AppendVertex(new Vector3d(1.3, 0, 0));
            int c = m.AppendVertex(new Vector3d(0.2, 1.1, 0)), c2 = m.AppendVertex(new Vector3d(0.3, 1.0, -t));
            m.AppendTriangle(a, b, c); m.AppendTriangle(b, a, c2); m.AppendTriangle(b, c2, c); m.AppendTriangle(a, c, c2);
            return m;
        }

        static MeshMiteredOffset Run(DMesh3 m, double d)
        {
            var op = new MeshMiteredOffset { Mesh = m, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d };
            op.Compute();
            return op;
        }

        static void AssertSucceeded(MeshMiteredOffset op, DMesh3 input, double d, string label)
        {
            Assert.True(op.Status == MeshMiteredOffset.OffsetStatus.Success, label + ": " + op.Status + " " + op.Error);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(op.Result, checkSelfIntersections: true));
            Assert.True(Invariance.Volume(op.Result) > Invariance.Volume(input), label);
            var tree = new DMeshAABBTree3(input, true);
            foreach (int v in op.Result.VertexIndices())
            {
                tree.FindNearestTriangleByClosestPoint(op.Result.GetVertex(v), out double dist);
                Assert.True(dist >= 0.9 * d, label + ": vertex at " + dist / d + " d");
            }
        }

        static void AssertRefused(MeshMiteredOffset op, string label)
        {
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, op.Status);
            Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, op.Error);
            Assert.True(op.Result == null, label);
        }

        // thickness sweep: from 1e-5 on the offset succeeds with the whole contract, below it is refused with the documented reason, never a Success
        [Theory]
        [InlineData(1e-2, true)]
        [InlineData(1e-3, true)]
        [InlineData(1e-4, true)]
        [InlineData(1e-5, true)]
        [InlineData(1e-6, false)]
        [InlineData(1e-7, false)]
        [InlineData(1e-8, false)]
        [InlineData(1e-9, false)]
        [InlineData(1e-10, false)]
        [InlineData(1e-11, false)]
        public void ThicknessSweep_SucceedsFromOneE5_BelowIsTheDocumentedRefusal(double t, bool succeeds)
        {
            DMesh3 blade = Blade(t);
            Assert.True(blade.IsClosed());
            var op = Run(blade, 0.05);
            if (succeeds) AssertSucceeded(op, blade, 0.05, "t " + t);
            else AssertRefused(op, "t " + t);
        }

        // the boundary is the coplanar threshold: the two bottom faces are one patch where 1 - dot(n1, n2) <= 1 - CoplanarDotThreshold; find the thickness by bisection and
        // test 5 % below and above it (the faces' normals differ by 1.4e-5 rad there)
        [Fact]
        public void TheBoundaryIsTheCoplanarThreshold_JustAboveSucceeds_JustBelowIsRefused()
        {
            bool Merged(double t)
            {
                DMesh3 m = Blade(t);
                var ids = m.TriangleIndices().ToList();
                return m.GetTriNormal(ids[1]).Dot(m.GetTriNormal(ids[3])) > MeshMiteredOffset.CoplanarDotThreshold;
            }
            double lo = 1e-7, hi = 1e-4;       // merged at lo, not at hi
            Assert.True(Merged(lo) && !Merged(hi));
            for (int i = 0; i < 80; ++i) { double mid = Math.Sqrt(lo * hi); if (Merged(mid)) lo = mid; else hi = mid; }
            double tStar = Math.Sqrt(lo * hi);
            Assert.InRange(tStar, 1e-6, 3e-6);
            DMesh3 above = Blade(1.05 * tStar), below = Blade(0.95 * tStar);
            AssertSucceeded(Run(above, 0.05), above, 0.05, "above");
            AssertRefused(Run(below, 0.05), "below");
        }

        // the limit does not depend on the frame: the 2^k scalings give the same outcome bit for bit (success) or the same refusal, every other frame (rotated, translated, UTM) either
        // a clean offset or a refusal, never a wrong success
        [Theory]
        [InlineData(1e-3)]
        [InlineData(1e-7)]
        public void Similarities_BothOutcomesAreInvariant(double t)
        {
            DMesh3 blade = Blade(t);
            var reference = Run(blade, 0.05);
            bool succeeds = reference.Status == MeshMiteredOffset.OffsetStatus.Success;
            Assert.Equal(t >= 1e-5, succeeds);
            foreach (Similarity s in Similarity.All())
            {
                DMesh3 framed = Invariance.Transformed(blade, s);
                double ds = s.ApplyLength(0.05);
                var op = Run(framed, ds);
                bool exact = s.IsExact && s.Scale != 1 && s.IsRotated == false && s.Translation == Vector3d.Zero;
                if (succeeds)
                {
                    AssertSucceeded(op, framed, ds, s.Name);
                    if (exact) Assert.Equal("", Invariance.Difference(reference.Result, Invariance.MappedBack(op.Result, s)));
                }
                else
                {
                    if (exact) AssertRefused(op, s.Name);
                    else Assert.True(op.Status != MeshMiteredOffset.OffsetStatus.Success, s.Name + ": " + op.Status);
                }
            }
        }

        // a reused instance follows its input: the refusal does not stick
        [Fact]
        public void Reuse_ARefusalDoesNotStick()
        {
            var op = new MeshMiteredOffset { Mesh = Blade(1e-7), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.05 };
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, op.Error);
            op.Mesh = Blade(1e-3);
            Assert.True(op.Compute(), op.Error);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            op.Mesh = Blade(1e-7);
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, op.Error);
        }

        // the same blade as a cavity of a solid (a box with the reversed blade inside it): the Inward and the DoubleSided offset meet the thin tip on their negative side (isNegSide)
        static DMesh3 BoxWithBladeCavity(double t)
        {
            DMesh3 m = DegenerateFamilies.Box(new Vector3d(-3, -3, -3), new Vector3d(3, 3, 3));
            int a = m.AppendVertex(new Vector3d(-1, 0, 0)), b = m.AppendVertex(new Vector3d(1.3, 0, 0));
            int c = m.AppendVertex(new Vector3d(0.2, 1.1, 0)), c2 = m.AppendVertex(new Vector3d(0.3, 1.0, -t));
            m.AppendTriangle(a, c, b); m.AppendTriangle(b, c2, a); m.AppendTriangle(b, c, c2); m.AppendTriangle(a, c2, c);
            return m;
        }

        [Theory]
        [InlineData(MeshMiteredOffset.OffsetModes.Inward)]
        [InlineData(MeshMiteredOffset.OffsetModes.DoubleSided)]
        public void BladeCavity_NegativeSide_ThinIsRefused_ThickSucceeds(MeshMiteredOffset.OffsetModes mode)
        {
            DMesh3 thick = BoxWithBladeCavity(1e-3), thin = BoxWithBladeCavity(1e-7);
            var ok = new MeshMiteredOffset { Mesh = thick, Mode = mode, Distance = 0.05, ConvexInsetEnabled = false };
            Assert.True(ok.Compute(), ok.Error);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(ok.Result, checkSelfIntersections: true));
            var refused = new MeshMiteredOffset { Mesh = thin, Mode = mode, Distance = 0.05, ConvexInsetEnabled = false };
            Assert.False(refused.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, refused.Status);
            Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, refused.Error);
        }

        // a wedge prism whose straight tip has an extra vertex in its middle (a subdivided knife edge, common in CAD tessellation): the tip edge from (0,0,0) to (0,0,1) with a vertex at
        // (0,0,0.5), back edges at (1, +-tan(alpha / 2), z), the two long faces as fans of exactly coplanar triangles (each a merged patch). The two near-antiparallel edges at the middle vertex
        // are the two halves of one straight tip, its missing corner is correct (the collinear wedges share their cap, #2051): it must be offset as before the refusal existed
        // bend: the middle vertex of the tip moved by bend along the bisector of the wedge (the tip bent in the blade plane); kink: the -y side as two planes that meet along the line from
        // the middle vertex to the middle of the back edge, the middle of the back edge moved by kink in y (negative: outwards, a convex kink)
        static DMesh3 WedgePrism(double alpha, int rotationSeed, double bend = 0, double kink = 0)
        {
            double h = Math.Tan(alpha / 2);
            var m = new DMesh3();
            int t0 = m.AppendVertex(new Vector3d(0, 0, 0)), tm = m.AppendVertex(new Vector3d(bend, 0, 0.5)), t1 = m.AppendVertex(new Vector3d(0, 0, 1));
            int p0 = m.AppendVertex(new Vector3d(1, h, 0)), p1 = m.AppendVertex(new Vector3d(1, h, 1));
            int q0 = m.AppendVertex(new Vector3d(1, -h, 0)), q1 = m.AppendVertex(new Vector3d(1, -h, 1));
            var tris = new List<Index3i> {
                new Index3i(tm, t0, p0), new Index3i(tm, p0, p1), new Index3i(tm, p1, t1),         // the +y face, a fan around the middle vertex
                new Index3i(p0, q0, q1), new Index3i(p0, q1, p1),                                  // the back
                new Index3i(t0, q0, p0), new Index3i(t1, p1, q1) };                                // the two ends
            if (kink == 0)
            {
                tris.Add(new Index3i(tm, q0, t0)); tris.Add(new Index3i(tm, q1, q0)); tris.Add(new Index3i(tm, t1, q1));       // the -y face
            }
            else
            {
                // the back edge gets a middle vertex, the -y side two quads (each split in two triangles): lower (t0, q0, qm, tm), upper (tm, qm, q1, t1)
                int qm = m.AppendVertex(new Vector3d(1, -h + kink, 0.5));
                tris.RemoveAt(3); tris.RemoveAt(3);
                tris.Add(new Index3i(p0, q0, qm)); tris.Add(new Index3i(p0, qm, p1)); tris.Add(new Index3i(p1, qm, q1));        // the back with the middle vertex of the edge q0-q1
                tris.Add(new Index3i(t0, q0, qm)); tris.Add(new Index3i(t0, qm, tm));
                tris.Add(new Index3i(tm, qm, q1)); tris.Add(new Index3i(tm, q1, t1));
            }
            Vector3d c = new Vector3d(0.6, 0, 0.5);
            foreach (var f in tris)
            {
                Vector3d a = m.GetVertex(f.a), b = m.GetVertex(f.b), cc = m.GetVertex(f.c);
                bool outward = (b - a).Cross(cc - a).Dot((a + b + cc) / 3 - c) > 0;
                if (outward) m.AppendTriangle(f.a, f.b, f.c); else m.AppendTriangle(f.a, f.c, f.b);
            }
            if (rotationSeed > 0)
            {
                var rng = new Random(rotationSeed);
                Vector3d ax = new Vector3d(rng.NextDouble() - .5, rng.NextDouble() - .5, rng.NextDouble() - .5).Normalized;
                var q = new Quaterniond(ax, 360.0 * rng.NextDouble());
                foreach (int v in m.VertexIndices().ToList()) m.SetVertex(v, q * m.GetVertex(v));
            }
            return m;
        }

        // the full contract of a clean offset, with the upper bound of the verification (MiterLimit * sqrt(3) * 1.05 d)
        static void AssertCleanOffset(MeshMiteredOffset op, DMesh3 input, double d, string label)
        {
            Assert.True(op.Status == MeshMiteredOffset.OffsetStatus.Success, label + ": " + op.Status + " " + op.Error);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(op.Result, checkSelfIntersections: true));
            Assert.True(Invariance.AllFinite(op.Result), label);
            Assert.True(Invariance.Volume(op.Result) > Invariance.Volume(input), label);
            var tree = new DMeshAABBTree3(input, true);
            double upper = op.MiterLimit * Math.Sqrt(3.0) * 1.05;
            foreach (int v in op.Result.VertexIndices())
            {
                tree.FindNearestTriangleByClosestPoint(op.Result.GetVertex(v), out double dist);
                Assert.True(dist >= 0.9 * d && dist <= upper * d, label + ": vertex at " + dist / d + " d");
            }
        }

        [Theory]
        [InlineData(9e-5, 0, MeshMiteredOffset.OffsetModes.Outward)]
        [InlineData(5e-5, 1, MeshMiteredOffset.OffsetModes.Outward)]
        [InlineData(3e-5, 2, MeshMiteredOffset.OffsetModes.Outward)]
        [InlineData(2e-5, 1, MeshMiteredOffset.OffsetModes.Outward)]
        [InlineData(9e-5, 2, MeshMiteredOffset.OffsetModes.DoubleSided)]
        [InlineData(5e-5, 0, MeshMiteredOffset.OffsetModes.DoubleSided)]
        [InlineData(3e-5, 1, MeshMiteredOffset.OffsetModes.DoubleSided)]
        [InlineData(2e-5, 2, MeshMiteredOffset.OffsetModes.DoubleSided)]
        public void SubdividedStraightTip_IsOffsetAsBefore(double alpha, int rotationSeed, MeshMiteredOffset.OffsetModes mode)
        {
            DMesh3 wedge = WedgePrism(alpha, rotationSeed);
            Assert.True(wedge.IsClosed());
            Assert.True(Invariance.Volume(wedge) > 0);
            var op = new MeshMiteredOffset { Mesh = wedge, Mode = mode, Distance = 0.05 };
            Assert.True(op.Compute(), op.Status + " " + op.Error);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(op.Result, checkSelfIntersections: true));
            Assert.True(Invariance.Volume(op.Result) > Invariance.Volume(wedge));
            var tree = new DMeshAABBTree3(wedge, true);
            foreach (int v in op.Result.VertexIndices())
            {
                tree.FindNearestTriangleByClosestPoint(op.Result.GetVertex(v), out double dist);
                Assert.True(dist >= 0.9 * 0.05, "vertex at " + dist / 0.05 + " d");
            }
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

        // a slightly BENT tip (the middle vertex moved by eps along the bisector): the fan faces are merged, the rim vertices of the tip have near-antiparallel non-collinear edges, but the
        // neighbouring wedges cover the dropped corner and the offset is clean (review of #2072): it must not be refused
        [Theory]
        [InlineData(MeshMiteredOffset.OffsetModes.Outward)]
        [InlineData(MeshMiteredOffset.OffsetModes.DoubleSided)]
        public void BentTip_IsOffsetAsBefore(MeshMiteredOffset.OffsetModes mode)
        {
            foreach (double alpha in new[] { 2e-5, 5e-5, 9e-5 })
                foreach (double eps in new[] { 4e-6, 1e-4, 1e-3, 1e-2 })
                    foreach (int rotation in new[] { 0, 1 })
                    {
                        DMesh3 wedge = WedgePrism(alpha, rotation, bend: eps);
                        Assert.True(wedge.IsClosed());
                        var op = new MeshMiteredOffset { Mesh = wedge, Mode = mode, Distance = 0.05 };
                        op.Compute();
                        AssertCleanOffset(op, wedge, 0.05, $"alpha {alpha} eps {eps} rotation {rotation} {mode}");
                    }
        }

        // a bend that is too large for the neighbouring wedges: where the offset fails, it fails with the documented reason (the lost rim corner), never with the opaque
        // distance message; and the refusal is only ever the reason of a failure (a Success is never replaced)
        [Theory]
        [InlineData(MeshMiteredOffset.OffsetModes.Outward)]
        [InlineData(MeshMiteredOffset.OffsetModes.DoubleSided)]
        public void BentTipOfOneTenth_SucceedsOrFailsWithTheDocumentedReason(MeshMiteredOffset.OffsetModes mode)
        {
            int refused = 0, succeeded = 0;
            foreach (double alpha in new[] { 2e-5, 5e-5, 9e-5 })
                foreach (int rotation in new[] { 0, 1 })
                {
                    DMesh3 wedge = WedgePrism(alpha, rotation, bend: 0.1);
                    var op = new MeshMiteredOffset { Mesh = wedge, Mode = mode, Distance = 0.05 };
                    op.Compute();
                    if (op.Status == MeshMiteredOffset.OffsetStatus.Success) { AssertCleanOffset(op, wedge, 0.05, $"alpha {alpha} rotation {rotation}"); ++succeeded; }
                    else
                    {
                        Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, op.Status);
                        Assert.False(op.Error.StartsWith("result vertex distance"), $"alpha {alpha} rotation {rotation}: {op.Error}");
                        Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, op.Error);
                        ++refused;
                    }
                }
            Assert.Equal(6, refused + succeeded);
        }

        // a kinked dihedral (the -y side as two planes that meet at the middle vertex): clean, or the documented reason
        [Theory]
        [InlineData(5e-5, -2e-5)]
        [InlineData(5.5e-5, -3e-5)]
        [InlineData(5e-5, -1e-3)]
        public void KinkedSide_SucceedsOrFailsWithTheDocumentedReason(double alpha, double kink)
        {
            DMesh3 wedge = WedgePrism(alpha, 1, bend: 1e-3, kink: kink);
            Assert.True(wedge.IsClosed());
            var op = new MeshMiteredOffset { Mesh = wedge, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.05 };
            op.Compute();
            if (op.Status == MeshMiteredOffset.OffsetStatus.Success) AssertCleanOffset(op, wedge, 0.05, "kink " + kink);
            else Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, op.Error);
        }

        // invariance over Similarity.All() for the bent tip: the 2^k scalings give the scaled result bit for bit, every other frame a clean offset; and the reuse of one instance
        // across a refused blade, the bent tip and the refused blade again (the lost-corner flag does not stick)
        [Fact]
        public void BentTip_Similarities_AndReuse()
        {
            DMesh3 wedge = WedgePrism(5e-5, 0, bend: 1e-3);
            var reference = Run(wedge, 0.05);
            AssertCleanOffset(reference, wedge, 0.05, "reference");
            foreach (Similarity s in Similarity.All())
            {
                DMesh3 framed = Invariance.Transformed(wedge, s);
                double ds = s.ApplyLength(0.05);
                var op = Run(framed, ds);
                AssertCleanOffset(op, framed, ds, s.Name);
                if (s.IsExact && s.Scale != 1 && s.IsRotated == false && s.Translation == Vector3d.Zero)
                    Assert.Equal("", Invariance.Difference(reference.Result, Invariance.MappedBack(op.Result, s)));
            }
            var instance = new MeshMiteredOffset { Mesh = Blade(1e-7), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.05 };
            Assert.False(instance.Compute());
            Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, instance.Error);
            instance.Mesh = wedge;
            Assert.True(instance.Compute(), instance.Error);
            AssertCleanOffset(instance, wedge, 0.05, "reused");
            instance.Mesh = Blade(1e-7);
            Assert.False(instance.Compute());
            Assert.Equal(MeshMiteredOffset.ThinBladeRefusal, instance.Error);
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
