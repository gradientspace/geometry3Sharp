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
    public class ScenarioS3ProfileSolidTests : IClassFixture<ScenarioS3ProfileSolidTests.Inputs>
    {
        /// <summary> builds the identity chain once per class, before its tests (its cost is not charged to the first test that needs it) </summary>
        public sealed class Inputs
        {
            public Inputs() { _ = Identity.Value; }
        }

        const double Height = 2;
        // the exact volumes: the profile is 10 x 6 minus the 2 x 3 notch minus the 24-gon of radius 1; the box takes 1.5 x 2 x 1.5
        // out of the solid, and adds its 10.5 outside it; the flush box (2 x 2 x 1, faces on the solid's front wall and top) is inside
        static readonly double ProfileArea = 54 - 12 * Math.Sin(Math.PI / 12);
        static readonly double SolidVolume = Height * ProfileArea, DifferenceVolume = SolidVolume - 4.5, UnionVolume = SolidVolume + 10.5,
            FlushVolume = SolidVolume - 4;

        sealed class Chain
        {
            public ConstrainedMesh2 Mesh2;
            public DMesh3 Solid, Difference, Union, Flush, DifferenceImproved, UnionImproved, FlushImproved;

            public IEnumerable<(string step, DMesh3 mesh)> Steps()
            {
                yield return ("solid", Solid);
                yield return ("difference", Difference);
                yield return ("union", Union);
                yield return ("flush difference", Flush);
                yield return ("difference improved", DifferenceImproved);
                yield return ("union improved", UnionImproved);
                yield return ("flush difference improved", FlushImproved);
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
            Assert.True(Math.Abs(area - expected) <= Tolerance(s) * expected, $"area {area} vs {expected}");
            return m;
        }

        // the relative tolerance of a volume or area in frame s: exact in the 2^k frames, else a multiple of the frame's rounding of
        // the profile's coordinates (12 units across)
        static double Tolerance(Similarity s) => s.IsExact ? 1e-12 : 100 * s.Resolution(12) / 12;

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
            // every point within the band: the volume changes by at most the band times the area
            Vector2d va = MeshMeasurements.VolumeArea(reference, reference.TriangleIndices(), reference.GetVertex);
            Assert.True(Math.Abs(Invariance.Volume(improved) - va.x) <= band * va.y, $"{step}: volume {Invariance.Volume(improved)} vs {va.x}");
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

        // #2064 (by design, ExactBooleanFlushTouchTests): in the rotated frames the exact result of the flush difference touches
        // itself at the flush box's corner (an input vertex): two vertices of ONE exact point, ExactMeshBoolean.Contacts, not a false
        // contact. MeshRobustRepair.NotCleanReason counts the point touch as a self-intersection. Allowed here, and only that:
        // closed, finite, the volume, exactly one position with coincident vertices, and every self-intersecting pair meets at it
        static void AssertOnlyTheFlushTouch(DMesh3 m, double expectedVolume, double tolerance, string step)
        {
            Assert.Equal(MeshRobustRepair.Defects.SelfIntersections, MeshRobustRepair.FindDefects(m));
            Assert.True(ScenarioInputs.Finite(m), step + ": not finite");
            double v = Invariance.Volume(m);
            Assert.True(Math.Abs(v - expectedVolume) <= tolerance * expectedVolume, $"{step}: volume {v:R} vs {expectedVolume:R}");
            var coincident = new HashSet<Vector3d>(m.VertexIndices().GroupBy(m.GetVertex).Where(g => g.Count() > 1).Select(g => g.Key));
            Assert.Single(coincident);
            foreach (Index2i pair in MeshRepairMetrics.SelfIntersectionPairs(m)) {
                Index3i a = m.GetTriangle(pair.a), b = m.GetTriangle(pair.b);
                bool atTheContact = new[] { a.a, a.b, a.c }.Any(u => coincident.Contains(m.GetVertex(u))) && new[] { b.a, b.b, b.c }.Any(u => coincident.Contains(m.GetVertex(u)));
                Assert.True(atTheContact, $"{step}: a self-intersection that is not the flush box's touch point");
            }
        }

        static DMesh3 Boolean(DMesh3 solid, DMesh3 cutter, ExactMeshBoolean.Operations op, string step)
        {
            DMesh3 r = ProfileToSolidExample.Boolean(solid, cutter, op, out string error);
            Assert.True(r != null && error == null, step + ": " + error);
            return r;
        }

        static DMesh3 Improved(DMesh3 reference, string step)
        {
            DMesh3 before = new DMesh3(reference);
            RemeshQualityResult q = ProfileToSolidExample.Improve(reference, out DMesh3 improved);
            AssertImproved(reference, before, improved, q, step);
            return improved;
        }

        // the 3D chain in frame s: the identity's extruded solid placed in the frame (the extrusion's own frames: the 2D test), the
        // boxes too
        static Chain Run(Similarity s)
        {
            var c = new Chain();
            c.Mesh2 = MeshProfile(Similarity.Identity);
            DMesh3 solid = ProfileToSolidExample.Extrude(c.Mesh2, Height);
            c.Solid = Invariance.Transformed(solid, s);
            DMesh3 cutter = Invariance.Transformed(ProfileToSolidExample.Cutter(), s), flush = Invariance.Transformed(ProfileToSolidExample.FlushCutter(), s);
            double s3 = s.Scale * s.Scale * s.Scale, tol = Tolerance(s);
            AssertSolid(c.Solid, SolidVolume * s3, tol, s.Name + " solid");
            DMesh3 solidBefore = new DMesh3(c.Solid), cutterBefore = new DMesh3(cutter);
            c.Difference = Boolean(c.Solid, cutter, ExactMeshBoolean.Operations.Difference, s.Name + " difference");
            AssertSolid(c.Difference, DifferenceVolume * s3, tol, s.Name + " difference");
            c.Union = Boolean(c.Solid, cutter, ExactMeshBoolean.Operations.Union, s.Name + " union");
            AssertSolid(c.Union, UnionVolume * s3, tol, s.Name + " union");
            // coplanar faces: the flush box shares the planes of the front wall and the top
            c.Flush = Boolean(c.Solid, flush, ExactMeshBoolean.Operations.Difference, s.Name + " flush difference");
            bool flushTouch = s.IsRotated && MeshRobustRepair.NotCleanReason(c.Flush) != "";
            if (flushTouch)
                AssertOnlyTheFlushTouch(c.Flush, FlushVolume * s3, tol, s.Name + " flush difference");
            else
                AssertSolid(c.Flush, FlushVolume * s3, tol, s.Name + " flush difference");
            Assert.Equal("", Invariance.Difference(solidBefore, c.Solid));          // the Booleans leave their inputs as they were
            Assert.Equal("", Invariance.Difference(cutterBefore, cutter));
            c.DifferenceImproved = Improved(c.Difference, s.Name + " difference improved");
            c.UnionImproved = Improved(c.Union, s.Name + " union improved");
            // (the quality pass needs a clean reference: not on the self-touching result)
            c.FlushImproved = flushTouch ? null : Improved(c.Flush, s.Name + " flush difference improved");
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
            Assert.NotNull(solid);
            double tol = Tolerance(s);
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

        // the Booleans forced serial give the parallel results, ids and order included, and so do three parallel runs (the
        // quality pass and the 2D mesher have no parallel path; the extrusion's parallel normals are not used by its positions)
        [Fact]
        public void Booleans_SerialEqualsParallel()
        {
            Chain p = Identity.Value;
            foreach (var (op, cutter, expected) in new[] {
                (ExactMeshBoolean.Operations.Difference, ProfileToSolidExample.Cutter(), p.Difference),
                (ExactMeshBoolean.Operations.Union, ProfileToSolidExample.Cutter(), p.Union),
                (ExactMeshBoolean.Operations.Difference, ProfileToSolidExample.FlushCutter(), p.Flush) }) {
                DMesh3 serial = ScenarioParts.Serial(() => Boolean(p.Solid, cutter, op, "serial"));
                Assert.Equal("", Invariance.Difference(expected, serial));
                for (int i = 0; i < 3; ++i)
                    Assert.Equal("", Invariance.Difference(expected, Boolean(p.Solid, cutter, op, "parallel")));
            }
        }
    }
}
