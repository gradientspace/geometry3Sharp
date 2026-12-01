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
    }
}
