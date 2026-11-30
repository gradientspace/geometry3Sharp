using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Fourth part of the value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-5 in SolidBooleanPipeline: the repair of an open
    /// input by ThickenOpenSheet (the thickness from the sheet's diagonal, the words of its refusal, a closed part kept), the reduction of an empty
    /// result and of a mesh with triangle groups, and the small mesh predicates. Procedural inputs only; the name contains
    /// "SolidBooleanPipelineVerificationTests" so that the test-case-filter of the solid-pipeline shards selects it.
    /// </summary>
    public class SolidBooleanPipelineVerificationTestsSurvivors4
    {
        const ExactMeshBoolean.Operations U = ExactMeshBoolean.Operations.Union;
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
        const BindingFlags NS = BindingFlags.NonPublic | BindingFlags.Static;

        static DMesh3 Box(Vector3d lo, Vector3d hi) => RoundingThinVolumeTests.Box(lo, hi);
        static DMesh3 Cube(double s) => Box(Vector3d.Zero, new Vector3d(s, s, s));
        static Vector3d P(double x, double y, double z) => new Vector3d(x, y, z);

        static DMesh3 Triangle(Vector3d a, Vector3d b, Vector3d c)
        {
            var m = new DMesh3();
            m.AppendTriangle(m.AppendVertex(a), m.AppendVertex(b), m.AppendVertex(c));
            return m;
        }

        static SolidBooleanPipeline Thick(DMesh3 input, double half, double relative)
        {
            return new SolidBooleanPipeline(new List<DMesh3> { Cube(20), input }, U) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = half,
                RelativeOpenSheetHalfThickness = relative
            };
        }

        static SolidBooleanInputRepair Repair(SolidBooleanPipeline p, DMesh3 input, out DMesh3 repaired)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("repair", NP);
            Assert.NotNull(m);
            object[] args = { 1, input, null };
            var r = (SolidBooleanInputRepair)m.Invoke(p, args);
            repaired = (DMesh3)args[2];
            return r;
        }

        // ---- ThickenOpenSheet ----

        [Fact]
        public void ThickenOpenSheet_TheThicknessIsAShareOfTheDiagonalOfTheTriangles_OfTheOpenPart()
        {
            // the box of the triangle is 10 x 10 x 0 (each corner counts: the box of two of them is smaller)
            DMesh3 tri = Triangle(P(0, 0, 0), P(10, 5, 0), P(4, 10, 0));
            SolidBooleanPipeline p = Thick(tri, 0, 0.05);
            DMesh3 repaired;
            SolidBooleanInputRepair r = Repair(p, tri, out repaired);
            Assert.NotNull(r);
            Assert.Equal("MeshMiteredOffset", r.Method);
            double half = 0.05 * Math.Sqrt(200);
            Assert.Equal(2 * half, repaired.GetBounds().Depth, 9);
            Assert.True(ExactMeshBoolean.IsWindingClosed(repaired));
            // an explicit half thickness is used as it is
            SolidBooleanPipeline q = Thick(tri, 0.25, 0.05);
            Assert.NotNull(Repair(q, tri, out repaired));
            Assert.Equal(0.5, repaired.GetBounds().Depth, 9);
        }

        [Fact]
        public void ThickenOpenSheet_ARefusal_NamesTheStatusAndTheErrorOfTheOffset()
        {
            var sliver = Triangle(P(0, 0, 0), P(0.5, 0, 0), P(1, 0, 0));
            var p = Thick(sliver, 0, 0.05);
            var miter = new MeshMiteredOffset { Mesh = sliver, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.05, MiterLimit = p.OpenSheetMiterLimit, SafeRounding = true };
            Assert.False(miter.Compute());
            DMesh3 repaired;
            Assert.Null(Repair(p, sliver, out repaired));
            Assert.Null(repaired);
            string refusal = "MeshMiteredOffset " + miter.Status + (string.IsNullOrEmpty(miter.Error) ? "" : ": " + miter.Error);
            Assert.False(p.Compute());
            Assert.Contains(": " + refusal, p.Error);
        }

        [Fact]
        public void ThickenOpenSheet_AClosedPartOfTheInput_IsKeptBesideTheThickenedSheet()
        {
            DMesh3 mixed = Cube(2);
            DMesh3 sheet = Triangle(P(5, 5, 5), P(9, 6, 5), P(6, 9, 5));
            new MeshEditor(mixed).AppendMesh(sheet);
            SolidBooleanPipeline p = Thick(mixed, 0.25, 0.05);
            DMesh3 repaired;
            Assert.NotNull(Repair(p, mixed, out repaired));
            Assert.True(ExactMeshBoolean.IsWindingClosed(repaired));
            Assert.Equal(12 + Repaired(sheet, 0.25, p.OpenSheetMiterLimit), repaired.TriangleCount);
            Assert.Equal(0.0, repaired.GetBounds().Min.x);
            Assert.Equal(0.25, repaired.GetBounds().Max.z - 5, 9);
        }

        static int Repaired(DMesh3 sheet, double half, double miterLimit)
        {
            var miter = new MeshMiteredOffset { Mesh = sheet, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = half, MiterLimit = miterLimit, SafeRounding = true };
            Assert.True(miter.Compute());
            return miter.Result.TriangleCount;
        }

        // ---- the small predicates ----

        [Fact]
        public void IsClosedMesh_IsTrueOnlyForAMeshWithTrianglesAndNoBoundaryEdge()
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("isClosedMesh", NS);
            Assert.NotNull(m);
            Func<DMesh3, bool> f = x => (bool)m.Invoke(null, new object[] { x });
            Assert.False(f(null));
            Assert.False(f(new DMesh3()));
            Assert.True(f(Cube(1)));
            DMesh3 open = Cube(1);
            open.RemoveTriangle(open.TriangleIndices().First(), true);
            Assert.False(f(open));
        }

        [Fact]
        public void HasGroupBoundaries_NeedsGroupsThatMeetAtAnEdge()
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("hasGroupBoundaries", NS);
            Assert.NotNull(m);
            Func<DMesh3, bool> f = x => (bool)m.Invoke(null, new object[] { x });
            DMesh3 plain = Cube(1);
            Assert.False(f(plain));
            DMesh3 one = Cube(1);
            one.EnableTriangleGroups(7);
            Assert.False(f(one));
            DMesh3 two = Cube(1);
            two.EnableTriangleGroups(1);
            two.SetTriangleGroup(two.TriangleIndices().First(), 2);
            Assert.True(f(two));
        }

        // ---- reduce ----

        static void Reduce(SolidBooleanPipeline p, DMesh3 mesh, bool pair = false)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("reduce", NP);
            Assert.NotNull(m);
            m.Invoke(p, new object[] { mesh, pair });
        }

        [Fact]
        public void Reduce_OfAnEmptyMesh_SaysWhetherMinThicknessRemovedTheSolids()
        {
            SolidBooleanPipeline none = new SolidBooleanPipeline(Cube(1), Cube(2), U);
            Reduce(none, new DMesh3());
            Assert.Equal(SolidBooleanStopReason.EmptyResult, none.Report.StopReason);
            Assert.Equal("the boolean result has no triangles", none.Report.StopDetail);

            // thin solids removed and the boolean made triangles: MinThickness removed everything
            SolidBooleanPipeline removed = new SolidBooleanPipeline(Cube(1), Cube(2), U);
            removed.Report.RemovedThinSolids.Add(new SolidBooleanThinSolid { Shells = 1 });
            removed.Report.BooleanTriangles = 12;
            Reduce(removed, new DMesh3());
            Assert.Equal("MinThickness removed every solid of the boolean result", removed.Report.StopDetail);

            // the boolean made none (a removed solid is then not what emptied it), or nothing was removed
            SolidBooleanPipeline noTri = new SolidBooleanPipeline(Cube(1), Cube(2), U);
            noTri.Report.RemovedThinSolids.Add(new SolidBooleanThinSolid { Shells = 1 });
            Reduce(noTri, new DMesh3());
            Assert.Equal("the boolean result has no triangles", noTri.Report.StopDetail);
            SolidBooleanPipeline noneRemoved = new SolidBooleanPipeline(Cube(1), Cube(2), U);
            noneRemoved.Report.BooleanTriangles = 12;
            Reduce(noneRemoved, new DMesh3());
            Assert.Equal("the boolean result has no triangles", noneRemoved.Report.StopDetail);
        }

        // a closed mesh of two groups (the halves of a sphere by the sign of x)
        static DMesh3 TwoGroupSphere()
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            m.EnableTriangleGroups(1);
            foreach (int t in m.TriangleIndices()) {
                Index3i tv = m.GetTriangle(t);
                double x = (m.GetVertex(tv.a).x + m.GetVertex(tv.b).x + m.GetVertex(tv.c).x) / 3;
                m.SetTriangleGroup(t, x > 0 ? 2 : 1);
            }
            return m;
        }

        static SortedSet<string> BoundaryPositions(DMesh3 m)
        {
            var set = new SortedSet<string>(StringComparer.Ordinal);
            foreach (int e in m.EdgeIndices()) {
                if (!m.IsGroupBoundaryEdge(e)) continue;
                Index2i ev = m.GetEdgeV(e);
                foreach (int v in new[] { ev.a, ev.b }) {
                    Vector3d p = m.GetVertex(v);
                    set.Add(p.x.ToString("R", CultureInfo.InvariantCulture) + "," + p.y.ToString("R", CultureInfo.InvariantCulture) + "," + p.z.ToString("R", CultureInfo.InvariantCulture));
                }
            }
            return set;
        }

        [Fact]
        public void Reduce_KeepsTheBoundariesBetweenTriangleGroups_OnlyWhereAskedTo()
        {
            DMesh3 before = TwoGroupSphere();
            SortedSet<string> boundary = BoundaryPositions(before);
            Assert.True(boundary.Count > 8, "boundary " + boundary.Count);

            DMesh3 kept = TwoGroupSphere();
            var keep = new SolidBooleanPipeline(Cube(1), Cube(2), U) { TargetFraction = 0.1, PreserveTriangleGroups = true };
            Reduce(keep, kept);
            Assert.True(kept.TriangleCount < before.TriangleCount / 2, "kept " + kept.TriangleCount + " of " + before.TriangleCount);
            Assert.Equal(boundary, BoundaryPositions(kept));

            DMesh3 free = TwoGroupSphere();
            var loose = new SolidBooleanPipeline(Cube(1), Cube(2), U) { TargetFraction = 0.1, PreserveTriangleGroups = false };
            Reduce(loose, free);
            Assert.NotEqual(boundary, BoundaryPositions(free));

            // a mesh without groups with the option on: reduced as any
            DMesh3 plain = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            var q = new SolidBooleanPipeline(Cube(1), Cube(2), U) { TargetFraction = 0.1, PreserveTriangleGroups = true };
            Reduce(q, plain);
            Assert.True(plain.TriangleCount < before.TriangleCount / 2, "plain " + plain.TriangleCount);
        }
    }
}
