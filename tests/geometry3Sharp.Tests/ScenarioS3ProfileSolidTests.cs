using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using g3.Examples;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stabilisation scenario S3 (#1786): a 2D profile to a solid, the chain of docs/examples/ProfileToSolidExample.cs. A profile
    /// with a hole and a concave notch is quality-meshed (QualityMesh2), extruded to a closed solid (MeshExtrudeMesh), cut and joined
    /// with a box through a side wall (ExactMeshBoolean difference and union), and each Boolean result improved by the crease-keeping
    /// RemeshQualityPass. After every step: the expected status, finite coordinates, a clean solid where one is promised
    /// (MeshRobustRepair.NotCleanReason), the volumes against their exact values, and the step's own guarantees.
    /// The 2D steps are checked over the plane's frames (Similarity.All2D: a profile lies in its plane), the 3D steps over
    /// Similarity.All() with the extruded solid placed in the frame; the 2^k scales give the same results bit for bit.
    /// </summary>
    public class ScenarioS3ProfileSolidTests
    {
        const double Height = 2;
        // the exact volumes: the profile is 10 x 6 minus the 2 x 3 notch minus the 24-gon of radius 1; the box takes 1.5 x 2 x 1.5
        // out of the solid, and adds its 10.5 outside it
        static readonly double ProfileArea = 54 - 12 * Math.Sin(Math.PI / 12);
        static readonly double SolidVolume = Height * ProfileArea, DifferenceVolume = SolidVolume - 4.5, UnionVolume = SolidVolume + 10.5;

        sealed class Chain
        {
            public ConstrainedMesh2 Mesh2;
            public DMesh3 Solid, Difference, Union, DifferenceImproved, UnionImproved;
            public RemeshQualityResult DifferenceQuality, UnionQuality;

            public IEnumerable<(string step, DMesh3 mesh)> Steps()
            {
                yield return ("solid", Solid);
                yield return ("difference", Difference);
                yield return ("union", Union);
                yield return ("difference improved", DifferenceImproved);
                yield return ("union improved", UnionImproved);
            }
        }

        static ConstrainedMesh2Input Transformed(ConstrainedMesh2Input input, Similarity s)
        {
            var t = new ConstrainedMesh2Input();
            t.Points.AddRange(input.Points.Select(s.Apply2d));
            t.Rings.AddRange(input.Rings);
            return t;
        }

        // the 2D mesh: success, every angle at least 25 degrees (the profile's corners are 90 degrees and more), every area at most
        // maxArea, nothing in BadTriangles, finite, and the triangles cover the profile's area
        static ConstrainedMesh2 MeshProfile(Similarity s)
        {
            double maxArea = 0.5 * s.Scale * s.Scale;
            ConstrainedTriangulation2Result r = ProfileToSolidExample.MeshProfile(Transformed(ProfileToSolidExample.Profile(), s), maxArea);
            Assert.Equal(Triangulation2Status.Success, r.Status);
            ConstrainedMesh2 m = r.Mesh;
            Assert.Empty(m.BadTriangles);
            Assert.False(m.SteinerLimitReached);
            double area = 0;
            foreach (Index3i t in m.Triangles) {
                Vector2d a = m.Vertices[t.a], b = m.Vertices[t.b], c = m.Vertices[t.c];
                Assert.True(ScenarioInputs.IsFinite(a.x) && ScenarioInputs.IsFinite(a.y));
                double ta = 0.5 * ((b - a).x * (c - a).y - (b - a).y * (c - a).x);
                Assert.True(ta > 0, "a triangle is not counter-clockwise");
                Assert.True(ta <= maxArea * (1 + 1e-12), $"area {ta} above {maxArea}");
                double minAngle = Math.Min(Angle(b - a, c - a), Math.Min(Angle(a - b, c - b), Angle(a - c, b - c)));
                Assert.True(minAngle >= 25 - 1e-9, $"angle {minAngle}");
                area += ta;
            }
            double expected = ProfileArea * s.Scale * s.Scale;
            // (in a rotated or translated frame the profile's points are rounded: the area matches within that rounding)
            double tol = s.IsExact || s == Similarity.Identity ? 1e-12 : 1e-6;
            Assert.True(Math.Abs(area - expected) <= tol * expected, $"area {area} vs {expected}");
            return m;
        }

        static double Angle(Vector2d u, Vector2d v) => Math.Atan2(Math.Abs(u.x * v.y - u.y * v.x), u.Dot(v)) * 180 / Math.PI;

        static void AssertSolid(DMesh3 m, double expectedVolume, double tolerance, string step)
        {
            Assert.NotNull(m);
            Assert.True(ScenarioInputs.Finite(m), step + ": not finite");
            Assert.True(MeshRobustRepair.NotCleanReason(m) == "", step + ": " + MeshRobustRepair.NotCleanReason(m));
            double v = Invariance.Volume(m);
            Assert.True(Math.Abs(v - expectedVolume) <= tolerance * expectedVolume, $"{step}: volume {v:R} vs {expectedVolume:R}");
        }

        // the sharp edges (30 degrees) of a mesh, and the largest distance of samples of one set to the other
        static List<Segment3d> SharpEdges(DMesh3 m)
        {
            double cos = Math.Cos(30 * MathUtil.Deg2Rad);
            var l = new List<Segment3d>();
            foreach (int e in m.EdgeIndices()) {
                Index2i et = m.GetEdgeT(e), ev = m.GetEdgeV(e);
                if (m.GetTriNormal(et.a).Dot(m.GetTriNormal(et.b)) < cos) l.Add(new Segment3d(m.GetVertex(ev.a), m.GetVertex(ev.b)));
            }
            return l;
        }

        static double CurveDistance(List<Segment3d> from, List<Segment3d> to)
        {
            double worst = 0;
            foreach (Segment3d s in from)
                for (int i = 0; i <= 8; ++i) {
                    Vector3d p = s.PointBetween(i / 8.0);
                    worst = Math.Max(worst, to.Min(t => t.DistanceSquared(p)));
                }
            return Math.Sqrt(worst);
        }

        // the quality pass: Improved or Unchanged, the smallest angle not lower, the whole result in the band, a clean solid, and the
        // creases kept both ways within the band; the reference (the Boolean result) unchanged
        static void AssertImproved(DMesh3 reference, DMesh3 referenceBefore, DMesh3 improved, RemeshQualityResult r, string step)
        {
            Assert.True(r.Status == RemeshQualityStatus.Improved || r.Status == RemeshQualityStatus.Unchanged, $"{step}: {r.Status} {r.Error}");
            Assert.True(r.MinAngleAfter >= r.MinAngleBefore, $"{step}: smallest angle {r.MinAngleBefore} -> {r.MinAngleAfter}");
            Assert.True(r.StartWithinBand && r.ResultWithinBand, step + ": not within the band");
            Assert.True(MeshRobustRepair.NotCleanReason(improved) == "", step + ": " + MeshRobustRepair.NotCleanReason(improved));
            Assert.True(ScenarioInputs.Finite(improved));
            double band = 1e-3 * reference.CachedBounds.DiagonalLength;
            List<Segment3d> a = SharpEdges(reference), b = SharpEdges(improved);
            Assert.True(CurveDistance(b, a) <= band * (1 + 1e-9), step + ": a crease of the result is off the reference's creases");
            Assert.True(CurveDistance(a, b) <= band * (1 + 1e-9), step + ": a crease of the reference was lost");
            // the crease corners (three or more sharp edges) keep their position exactly (PinCreaseCorners, the default)
            var positions = new HashSet<Vector3d>(improved.VertexIndices().Select(improved.GetVertex));
            int corners = 0;
            double cos = Math.Cos(30 * MathUtil.Deg2Rad);
            foreach (int v in reference.VertexIndices()) {
                int sharp = reference.VtxEdgesItr(v).Count(e => { Index2i et = reference.GetEdgeT(e); return reference.GetTriNormal(et.a).Dot(reference.GetTriNormal(et.b)) < cos; });
                if (sharp < 3) continue;
                ++corners;
                Assert.True(positions.Contains(reference.GetVertex(v)), $"{step}: the crease corner {reference.GetVertex(v)} moved");
            }
            Assert.True(corners >= 16, $"{step}: {corners} crease corners");
            Assert.Equal("", Invariance.Difference(referenceBefore, reference));
        }

        // the 3D chain in frame s: the identity's extruded solid placed in the frame, the box too
        static Chain Run(Similarity s)
        {
            var c = new Chain();
            c.Mesh2 = MeshProfile(Similarity.Identity);
            DMesh3 solid = ProfileToSolidExample.Extrude(c.Mesh2, Height);
            c.Solid = Invariance.Transformed(solid, s);
            DMesh3 cutter = Invariance.Transformed(ProfileToSolidExample.Cutter(), s);
            double s3 = s.Scale * s.Scale * s.Scale, tol = s.IsExact || s == Similarity.Identity ? 1e-12 : 1e-6;
            AssertSolid(c.Solid, SolidVolume * s3, tol, s.Name + " solid");
            DMesh3 solidBefore = new DMesh3(c.Solid), cutterBefore = new DMesh3(cutter);
            c.Difference = ProfileToSolidExample.Boolean(c.Solid, cutter, ExactMeshBoolean.Operations.Difference);
            AssertSolid(c.Difference, DifferenceVolume * s3, tol, s.Name + " difference");
            c.Union = ProfileToSolidExample.Boolean(c.Solid, cutter, ExactMeshBoolean.Operations.Union);
            AssertSolid(c.Union, UnionVolume * s3, tol, s.Name + " union");
            Assert.Equal("", Invariance.Difference(solidBefore, c.Solid));          // the Booleans leave their inputs as they were
            Assert.Equal("", Invariance.Difference(cutterBefore, cutter));
            DMesh3 dBefore = new DMesh3(c.Difference), uBefore = new DMesh3(c.Union);
            c.DifferenceQuality = ProfileToSolidExample.Improve(c.Difference, out c.DifferenceImproved);
            AssertImproved(c.Difference, dBefore, c.DifferenceImproved, c.DifferenceQuality, s.Name + " difference improved");
            c.UnionQuality = ProfileToSolidExample.Improve(c.Union, out c.UnionImproved);
            AssertImproved(c.Union, uBefore, c.UnionImproved, c.UnionQuality, s.Name + " union improved");
            return c;
        }

        static readonly Lazy<Chain> Identity = new Lazy<Chain>(() => Run(Similarity.Identity));

        // the chain in every 3D frame meets the contract (in Run), with the exact volumes scaled
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Chain_MeetsTheContract_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            Chain c = s == Similarity.Identity ? Identity.Value : Run(s);
            Assert.True(c.DifferenceImproved.TriangleCount > 0 && c.UnionImproved.TriangleCount > 0);
        }

        public static IEnumerable<object[]> Pow2Frames() => Similarity.All().Where(f => f.IsExact && f != Similarity.Identity).Select(f => new object[] { f.Name });

        // in the 2^k frames every 3D step is the identity's, scaled, bit for bit
        [Theory]
        [MemberData(nameof(Pow2Frames))]
        public void Pow2Frames_BitForBit(string name)
        {
            Similarity s = Similarity.ByName(name);
            Chain c = Run(s);
            foreach (var ((step, a), (_, b)) in Identity.Value.Steps().Zip(c.Steps(), (x, y) => (x, y)))
                Assert.True(Invariance.GeometricDifference(a, Invariance.MappedBack(b, s)) == "", $"{s.Name} {step}: not bit for bit");
        }

        // the 2D steps in every frame of the plane: the 2D mesh and its extrusion meet the contract (in MeshProfile and here); in the
        // 2^k frames they are the identity's, scaled, bit for bit
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void Profile_MeshAndExtrusion_UnderEvery2DFrame(string name)
        {
            Similarity s = Similarity.ByName(name);
            ConstrainedMesh2 m = MeshProfile(s);
            // the solid in the frame's plane (z of the frame's translation), Height scaled
            DMesh3 solid = ProfileToSolidExample.Extrude(m, Height * s.Scale, s.Translation.z);
            double tol = s.IsExact || s == Similarity.Identity ? 1e-12 : 1e-6;
            AssertSolid(solid, SolidVolume * s.Scale * s.Scale * s.Scale, tol, s.Name + " extruded");
            if (s.IsExact) {
                ConstrainedMesh2 id = Identity.Value.Mesh2;
                Assert.Equal(id.Triangles, m.Triangles);
                Assert.Equal(id.Vertices, m.Vertices.Select(p => s.Inverse2d(p)).ToList());
                DMesh3 idSolid = ProfileToSolidExample.Extrude(id, Height);
                Assert.Equal("", Invariance.GeometricDifference(idSolid, Invariance.MappedBack(solid, s)));
            }
        }

        // repeated runs give the same bits; the 2D mesher computes twice on one instance with the same result
        [Fact]
        public void Chain_RepeatedRun_IsBitIdentical()
        {
            Chain a = Identity.Value, b = Run(Similarity.Identity);
            foreach (var ((step, x), (_, y)) in a.Steps().Zip(b.Steps(), (p, q) => (p, q)))
                Assert.True(Invariance.Difference(x, y) == "", step + ": " + Invariance.Difference(x, y));
            var mesher = new QualityMesh2 { MinAngle = 25, MaxArea = 0.5 };
            ConstrainedMesh2Input profile = ProfileToSolidExample.Profile();
            ConstrainedMesh2 first = mesher.Compute(profile).Mesh, second = mesher.Compute(profile).Mesh;
            Assert.Equal(first.Vertices, second.Vertices);
            Assert.Equal(first.Triangles, second.Triangles);
            Assert.Equal(a.Mesh2.Triangles, first.Triangles);
        }

        // the Booleans and the quality pass forced serial give the parallel results (the 2D mesher and the extrusion are serial)
        [Fact]
        public void Chain_SerialEqualsParallel()
        {
            Chain p = Identity.Value;
            DMesh3 cutter = ProfileToSolidExample.Cutter();
            DMesh3 d = ScenarioParts.Serial(() => ProfileToSolidExample.Boolean(p.Solid, cutter, ExactMeshBoolean.Operations.Difference));
            DMesh3 u = ScenarioParts.Serial(() => ProfileToSolidExample.Boolean(p.Solid, cutter, ExactMeshBoolean.Operations.Union));
            Assert.Equal("", Invariance.GeometricDifference(p.Difference, d));
            Assert.Equal("", Invariance.GeometricDifference(p.Union, u));
            DMesh3 improved = ScenarioParts.Serial(() => { ProfileToSolidExample.Improve(p.Difference, out DMesh3 m); return m; });
            Assert.Equal("", Invariance.GeometricDifference(p.DifferenceImproved, improved));
        }
    }
}
