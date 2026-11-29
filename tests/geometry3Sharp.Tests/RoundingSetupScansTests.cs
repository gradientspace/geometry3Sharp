using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using g3;
using gs;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The rounding's setup scans (lever 1a, step 2, docs/research/EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md): the measurement before
    /// the edits is lazy (taken when the removal asks, from a record of the mesh before its first change).
    /// MeshRoundingRepair.EagerSetupOnThisThread is the reference (the measurement at once):
    /// every result must be the same, bit for bit (ids, coordinates, the removed components and their reasons,
    /// ScaleDisparity), and with CheckOnThisThread the lazy measurement is compared with one taken at once
    /// </summary>
    public class RoundingSetupScansTests
    {
        // a closed tube around the x axis, x in [-half, half], with k segments around and rings a cell apart, the radius
        // wobbling along and around it (no coplanar neighbours on the wall; flat end caps), oriented outward (the seam
        // inputs of the speed study, benchmarks/BooleanComparison/SeamLevers.cs)
        internal static DMesh3 Tube(int k, double half, double radius)
        {
            double h = 2 * Math.PI * radius / k;
            int rings = Math.Max(2, (int)Math.Ceiling(2 * half / h));
            var m = new DMesh3();
            for (int i = 0; i <= rings; ++i) {
                double x = -half + 2 * half * i / rings;
                for (int j = 0; j < k; ++j) {
                    double phi = 2 * Math.PI * j / k;
                    double r = radius * (1 + 0.06 * Math.Sin(1.3 * x + 0.5) * Math.Cos(3 * phi + 0.2) + 0.04 * Math.Cos(0.7 * x + 2 * phi));
                    m.AppendVertex(new Vector3d(x, r * Math.Cos(phi), r * Math.Sin(phi)));
                }
            }
            for (int i = 0; i < rings; ++i)
                for (int j = 0; j < k; ++j) {
                    int a = i * k + j, b = (i + 1) * k + j, c = (i + 1) * k + (j + 1) % k, d = i * k + (j + 1) % k;
                    m.AppendTriangle(a, c, b);
                    m.AppendTriangle(a, d, c);
                }
            int c0 = m.AppendVertex(new Vector3d(-half, 0, 0)), c1 = m.AppendVertex(new Vector3d(half, 0, 0));
            for (int j = 0; j < k; ++j) {
                m.AppendTriangle(c0, (j + 1) % k, j);
                m.AppendTriangle(c1, rings * k + j, rings * k + (j + 1) % k);
            }
            return m;
        }

        // two tubes that cross near the origin under about 69 degrees: a small seam on large operands (one degenerate triangle
        // at the seam that an edit repairs, so the lazy record is taken)
        internal static void Tubes(out DMesh3 a, out DMesh3 b)
        {
            a = Tube(64, 2, 1.0);
            b = Tube(64, 2, 0.8);
            MeshTransforms.Rotate(b, Vector3d.Zero, Quaterniond.AxisAngleD(new Vector3d(0.3, 0.5, 0.8).Normalized, 73));
            MeshTransforms.Translate(b, new Vector3d(0.11, 0.23, 0.37));
        }

        static DMesh3 Box(Vector3d min, Vector3d max)
        {
            var m = new DMesh3();
            for (int i = 0; i < 8; ++i)
                m.AppendVertex(new Vector3d((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z));
            int[][] quads = { new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 } };
            foreach (int[] q in quads) {
                m.AppendTriangle(q[0], q[1], q[2]);
                m.AppendTriangle(q[0], q[2], q[3]);
            }
            return m;
        }

        // a sphere and, beside it, a thin slab of n x n cells per face (thickness 2e-5, thin by the bound: 2 |V| < maxLength
        // area) with a needle (an edge split 1e-12 from its end, a degenerate triangle): the repair contracts the needle, so
        // the slab is an edited thin component, and the removal asks for its measurement before the edits (lazy: from the
        // record)
        internal static DMesh3 SphereAndThinSlab(int n)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 6 }.Generate().MakeDMesh();
            m = new DMesh3(m, false, MeshComponents.None);
            DMesh3 slab = new GridBox3Generator() { Box = new Box3d(new Vector3d(3, 0, 0), new Vector3d(0.5, 0.5, 1e-5)), EdgeVertices = n }.Generate().MakeDMesh();
            int eid = slab.EdgeIndices().First(e => slab.IsBoundaryEdge(e) == false);
            Index2i ev = slab.GetEdgeV(eid);
            Vector3d p = slab.GetVertex(ev.a), q = slab.GetVertex(ev.b);
            Assert.Equal(MeshResult.Ok, slab.SplitEdge(eid, out DMesh3.EdgeSplitInfo split));
            slab.SetVertex(split.vNew, p + 1e-12 * (q - p).Normalized);
            new MeshEditor(m).AppendMesh(slab);
            return m;
        }

        // a sphere and a cube of edge 1e-3 with a needle, with a bound so wide (MaxDisplacement 0.01) that the cube counts as
        // thin though it holds real volume: kept and counted as ScaleDisparity (ExactBooleanScaleDisparityTests)
        internal static DMesh3 SphereAndDisparateCube()
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 10 }.Generate().MakeDMesh();
            DMesh3 cube = new TrivialBox3Generator() { Box = new Box3d(new Vector3d(3, 0, 0), 0.5e-3 * Vector3d.One) }.Generate().MakeDMesh();
            int eid = cube.EdgeIndices().First();
            Index2i ev = cube.GetEdgeV(eid);
            Vector3d p = cube.GetVertex(ev.a), q = cube.GetVertex(ev.b);
            Assert.Equal(MeshResult.Ok, cube.SplitEdge(eid, out DMesh3.EdgeSplitInfo split));
            cube.SetVertex(split.vNew, p + 1e-12 * (q - p).Normalized);
            new MeshEditor(m).AppendMesh(cube);
            return m;
        }

        static string Bits(double x) => BitConverter.DoubleToInt64Bits(x).ToString("X16", CultureInfo.InvariantCulture);

        // the mesh with its ids (every vertex and triangle id up to the largest, with its coordinates' bits and corners)
        internal static string MeshKey(DMesh3 m)
        {
            var sb = new StringBuilder();
            sb.Append(m.MaxVertexID).Append('/').Append(m.MaxTriangleID).Append(';');
            for (int v = 0; v < m.MaxVertexID; ++v) {
                if (m.IsVertex(v) == false) { sb.Append('-'); continue; }
                Vector3d p = m.GetVertex(v);
                sb.Append(Bits(p.x)).Append(Bits(p.y)).Append(Bits(p.z));
            }
            sb.Append(';');
            for (int t = 0; t < m.MaxTriangleID; ++t) {
                if (m.IsTriangle(t) == false) { sb.Append('-'); continue; }
                Index3i tv = m.GetTriangle(t);
                sb.Append(tv.a).Append(',').Append(tv.b).Append(',').Append(tv.c).Append(' ');
            }
            return sb.ToString();
        }

        // what the repair reports, with the removed components and their measurements
        internal static string RepairKey(MeshRoundingRepair r)
        {
            var sb = new StringBuilder();
            sb.Append(string.Join(",", new object[] { r.IsClean, r.InitialIntersections, r.InitialDegenerate, r.InitialFalseContacts, r.RemainingIntersections,
                r.RemainingDegenerate, r.RemainingFalseContacts, r.Collapses, r.Flips, r.Moves, r.Zips, r.StripZips, r.VertexRemovals, r.RemovedComponents,
                r.RemovedTriangles, r.RemovedResolvable, r.KeptWhenEmptied, r.ScaleDisparity, r.ScaleNotFinite, r.OutsideRange, Bits(r.MaxDrift) }));
            foreach (MeshRoundingRepair.RemovedComponentInfo i in r.RemovedComponentInfos)
                sb.Append(';').Append(i.Reason).Append(',').Append(i.Resolvable).Append(',').Append(i.Triangles).Append(',').Append(Bits(i.Area))
                    .Append(',').Append(Bits(i.Volume)).Append(',').Append(Bits(i.Thickness)).Append(',').Append(Bits(i.ThicknessUlps));
            return sb.ToString();
        }

        sealed class Outcome
        {
            public string Mesh, Repair;
            public bool Due;
            public int Measured;
        }

        static Outcome Boolean(DMesh3 a, DMesh3 b, Ops op, bool eager, bool check = false)
        {
            MeshRoundingRepair.EagerSetupOnThisThread = eager;
            MeshRoundingRepair.CheckOnThisThread = check;
            try {
                var boolean = new ExactMeshBoolean(a, b, op) { AllowOpenMeshes = true };
                Assert.True(boolean.Compute(), boolean.Error);
                Assert.True(Invariance.AllFinite(boolean.Result));
                return new Outcome() { Mesh = MeshKey(boolean.Result), Repair = RepairKey(boolean.Rounding), Due = boolean.Rounding.MeasurementDue,
                    Measured = boolean.Rounding.MeasuredBefore };
            } finally {
                MeshRoundingRepair.EagerSetupOnThisThread = false;
                MeshRoundingRepair.CheckOnThisThread = false;
            }
        }

        static Outcome Repair(DMesh3 input, bool eager, bool check = false, double maxDisplacement = 1e-5)
        {
            MeshRoundingRepair.EagerSetupOnThisThread = eager;
            MeshRoundingRepair.CheckOnThisThread = check;
            try {
                var m = new DMesh3(input);
                var r = new MeshRoundingRepair(m) { MaxDisplacement = maxDisplacement };
                r.Apply();
                return new Outcome() { Mesh = MeshKey(m), Repair = RepairKey(r), Due = r.MeasurementDue, Measured = r.MeasuredBefore };
            } finally {
                MeshRoundingRepair.EagerSetupOnThisThread = false;
                MeshRoundingRepair.CheckOnThisThread = false;
            }
        }

        static void AssertSame(Outcome x, Outcome y)
        {
            Assert.Equal(x.Repair, y.Repair);
            Assert.True(x.Mesh == y.Mesh, "the meshes differ");
        }

        /// <summary>
        /// the seam union and difference of two long tubes (one large component, edited, neither tiny nor thin): the same
        /// results with the lazy measurement as with the reference (and with CheckOnThisThread, which compares the lazy
        /// measurement with one taken at once); the measurement is due and never asked for (the large results of a boolean are
        /// where it is saved), the reference takes it at once
        /// </summary>
        [Theory]
        [InlineData(Ops.Union)]
        [InlineData(Ops.Difference)]
        public void SeamBoolean_SameAsTheReference(Ops op)
        {
            Tubes(out DMesh3 a, out DMesh3 b);
            Outcome eager = Boolean(a, b, op, true), lazy = Boolean(a, b, op, false), check = Boolean(a, b, op, false, true);
            AssertSame(eager, lazy);
            AssertSame(eager, check);
            Assert.True(lazy.Due && eager.Due);
            Assert.Equal(-1, lazy.Measured);
            Assert.True(eager.Measured >= 0);
            // (a valid solid: the success path checks the result)
            var boolean = new ExactMeshBoolean(a, b, op) { AllowOpenMeshes = true };
            Assert.True(boolean.Compute(), boolean.Error);
            Assert.True(boolean.Rounding.Collapses + boolean.Rounding.Flips + boolean.Rounding.Moves > 0, "the tubes' seam needs no edit any more: the case does not reach the lazy record");
            Assert.True(boolean.Result.TriangleCount > 4096);
            Assert.True(boolean.Result.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(boolean.Result));
        }

        /// <summary>
        /// an edited thin slab of more than 4096 triangles: the removal asks for its measurement before the edits, which the lazy
        /// path takes from the record of the mesh before the first change (rebuilt with its ids). The same results and the same
        /// measurement as the reference, and with CheckOnThisThread the lazy measurement equals one taken at once (it throws
        /// otherwise). A measurement of the edited mesh instead of the record differs there (the contracted needle)
        /// </summary>
        [Fact]
        public void EditedThinSlab_MeasuredFromTheRecord_SameAsTheReference()
        {
            DMesh3 input = SphereAndThinSlab(30);
            Outcome eager = Repair(input, true), lazy = Repair(input, false), check = Repair(input, false, true);
            AssertSame(eager, lazy);
            AssertSame(eager, check);
            Assert.True(lazy.Due);
            // (asked for by the removal: the slab is edited and thin)
            Assert.Equal(1, lazy.Measured);
            Assert.Equal(eager.Measured, lazy.Measured);
            var m = new DMesh3(input);
            var r = new MeshRoundingRepair(m);
            r.Apply();
            Assert.True(r.Collapses + r.Moves >= 1);
            Assert.Equal(0, r.RemovedComponents);
            Assert.True(r.IsClean);
            Assert.True(m.IsClosed());
            Assert.Equal(2, MeshConnectedComponents.Separate(m).Length);        }

        /// <summary>
        /// the record of a mesh with gaps in its ids: a component removed in the middle of the ids, and the last vertex and
        /// triangle ids removed (a DMesh3 keeps MaxVertexID and MaxTriangleID there, the rebuilt record ends at the last live id),
        /// and an isolated vertex: the same results as the reference, the lazy measurement equal to one taken at once
        /// </summary>
        [Fact]
        public void RecordWithGapsInTheIds_SameAsTheReference()
        {
            DMesh3 input = new DMesh3(SphereAndThinSlab(30), false, MeshComponents.None);
            DMesh3 extra = Box(new Vector3d(-5, 0, 0), new Vector3d(-4.5, 0.5, 0.5));
            // (a box in the middle of the ids, another box after it, an isolated vertex and a last box; then the last box and the
            // middle box removed with their vertices: removed last so that no freed id is handed out again)
            int boxFirst = input.MaxTriangleID;
            new MeshEditor(input).AppendMesh(extra);
            int boxEnd = input.MaxTriangleID;
            new MeshEditor(input).AppendMesh(Box(new Vector3d(-5, 2, 0), new Vector3d(-4.5, 2.5, 0.5)));
            input.AppendVertex(new Vector3d(7, 7, 7));
            int lastFirst = input.MaxTriangleID;
            new MeshEditor(input).AppendMesh(Box(new Vector3d(-5, 4, 0), new Vector3d(-4.5, 4.5, 0.5)));
            int maxV = input.MaxVertexID, maxT = input.MaxTriangleID;
            for (int t = lastFirst; t < maxT; ++t)
                Assert.Equal(MeshResult.Ok, input.RemoveTriangle(t, true, false));
            for (int t = boxFirst; t < boxEnd; ++t)
                Assert.Equal(MeshResult.Ok, input.RemoveTriangle(t, true, false));
            Assert.Equal(maxV, input.MaxVertexID);
            Assert.Equal(maxT, input.MaxTriangleID);
            Assert.False(input.IsVertex(maxV - 1) || input.IsTriangle(maxT - 1));
            Outcome eager = Repair(input, true), lazy = Repair(input, false), check = Repair(input, false, true);
            AssertSame(eager, lazy);
            AssertSame(eager, check);
            Assert.Equal(1, lazy.Measured);
            var m = new DMesh3(input);
            var r = new MeshRoundingRepair(m);
            r.Apply();
            Assert.True(r.IsClean);
            Assert.Equal(0, r.RemovedComponents);
        }

        /// <summary>
        /// a component that the bound takes as thin but that holds real volume, edited: kept and counted (ScaleDisparity), the same
        /// with the lazy path; and an untouched tiny cube beside a large box that the boolean leaves as it is, removed (its faces
        /// are below the degenerate area of the whole result, the audit finding of the speed study, section 8b): the lazy path
        /// removes exactly what the reference removes, no more
        /// </summary>
        [Fact]
        public void ScaleDisparityAndRemovedComponents_SameAsTheReference()
        {
            DMesh3 input = SphereAndDisparateCube();
            Outcome eager = Repair(input, true, maxDisplacement: 0.01), lazy = Repair(input, false, maxDisplacement: 0.01),
                check = Repair(input, false, true, maxDisplacement: 0.01);
            AssertSame(eager, lazy);
            AssertSame(eager, check);
            var r = new MeshRoundingRepair(new DMesh3(input)) { MaxDisplacement = 0.01 };
            r.Apply();
            Assert.Equal(1, r.ScaleDisparity);
            Assert.Equal(0, r.RemovedComponents);

            DMesh3 big = Box(Vector3d.Zero, new Vector3d(1024, 1024, 1024));
            DMesh3 small = Box(new Vector3d(1100, 0, 0), new Vector3d(1100 + Math.Pow(2, -9), Math.Pow(2, -9), Math.Pow(2, -9)));
            Outcome e2 = Boolean(big, small, Ops.Union, true), l2 = Boolean(big, small, Ops.Union, false), c2 = Boolean(big, small, Ops.Union, false, true);
            AssertSame(e2, l2);
            AssertSame(e2, c2);
            var boolean = new ExactMeshBoolean(big, small, Ops.Union) { AllowOpenMeshes = true };
            Assert.True(boolean.Compute(), boolean.Error);
            Assert.Equal(1, boolean.Rounding.RemovedComponents);
            Assert.Equal(12, boolean.Result.TriangleCount);
            Assert.True(boolean.Result.IsClosed());
        }

        /// <summary>
        /// the lazy path in every frame of Similarity.All(): the same results as the reference in each; under the 2^k scales the
        /// result is the identity's, scaled, bit for bit, and the removal and ScaleDisparity are the same
        /// </summary>
        [Fact]
        public void Invariance_AllFrames()
        {
            DMesh3 input = SphereAndThinSlab(12);
            Outcome identity = null;
            DMesh3 identityMesh = null;
            foreach (Similarity s in Similarity.All()) {
                DMesh3 t = Invariance.Transformed(input, s);
                Outcome eager = Repair(t, true), lazy = Repair(t, false);
                AssertSame(eager, lazy);
                var m = new DMesh3(t);
                var r = new MeshRoundingRepair(m);
                r.Apply();
                Assert.True(m.IsClosed() && Invariance.AllFinite(m), s.Name);
                Assert.Equal(0, r.RemovedComponents);
                Assert.Equal(0, r.ScaleDisparity);
                if (s == Similarity.Identity) {
                    identity = lazy;
                    identityMesh = m;
                } else if (s.IsExact) {
                    Assert.Equal(identity.Repair.Split(',').Take(20), lazy.Repair.Split(',').Take(20));
                    Assert.Equal(MeshKey(identityMesh), MeshKey(Invariance.MappedBack(m, s)));
                }
            }
        }

        /// <summary>
        /// reuse: one boolean computed twice and one repair applied twice to fresh copies of its input give the same results (the
        /// lazy measurement and its record are reset by Apply)
        /// </summary>
        [Fact]
        public void Reuse_SameResultsTwice()
        {
            Tubes(out DMesh3 a, out DMesh3 b);
            var boolean = new ExactMeshBoolean(a, b, Ops.Union) { AllowOpenMeshes = true };
            Assert.True(boolean.Compute(), boolean.Error);
            string first = MeshKey(boolean.Result) + RepairKey(boolean.Rounding);
            Assert.True(boolean.Compute(), boolean.Error);
            Assert.Equal(first, MeshKey(boolean.Result) + RepairKey(boolean.Rounding));

            DMesh3 input = SphereAndThinSlab(30);
            var r = new MeshRoundingRepair(new DMesh3(input));
            r.Apply();
            string once = MeshKey(r.Mesh) + RepairKey(r);
            int measured = r.MeasuredBefore;
            r.Mesh = new DMesh3(input);
            r.Apply();
            Assert.Equal(once, MeshKey(r.Mesh) + RepairKey(r));
            Assert.Equal(measured, r.MeasuredBefore);
        }

        /// <summary>
        /// determinism: the record is taken in parallel loops; run serially in the given order, backwards and in a
        /// shuffled order, the results equal the parallel run's
        /// </summary>
        [Fact]
        public void Determinism_ParallelEqualsSerialInAnyOrder()
        {
            DMesh3 input = SphereAndThinSlab(30);
            Outcome parallel = Repair(input, false);
            foreach (int order in new[] { 0, -1, 7 }) {
                gParallel.SerialOnThisThread = true;
                gParallel.SerialOrderOnThisThread = order;
                try {
                    AssertSame(parallel, Repair(input, false));
                } finally {
                    gParallel.SerialOnThisThread = false;
                    gParallel.SerialOrderOnThisThread = 0;
                }
            }
            for (int i = 0; i < 3; ++i)
                AssertSame(parallel, Repair(input, false));
        }
    }
}
