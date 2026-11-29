using System;
using System.Collections.Concurrent;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// MarchingCubesPro.Generate with ParallelCompute (#1877): the z-slabs appended their vertices and triangles to the mesh under
    /// a lock, so ids and order followed the schedule (every parallel run differed; the triangle set did not). The slabs now
    /// record in their own indices and are appended in z order: the parallel path gives the serial mesh bit for bit, ids and
    /// order included, under every loop order of the schedule adversary, on repeated runs and in every frame.
    /// </summary>
    public class MarchingCubesProDeterminismTests
    {
        static readonly int[] Orders = { -1, 1, 2, 3 };

        static T Serial<T>(int order, Func<T> f)
        {
            bool serial = gParallel.SerialOnThisThread;
            int savedOrder = gParallel.SerialOrderOnThisThread;
            gParallel.SerialOnThisThread = true;
            gParallel.SerialOrderOnThisThread = order;
            try { return f(); }
            finally { gParallel.SerialOrderOnThisThread = savedOrder; gParallel.SerialOnThisThread = serial; }
        }

        // the parallel path needs a second core; without one the parallel runs prove nothing, so the test is skipped with a reason
        sealed class NeedsCoresFact : FactAttribute
        {
            public NeedsCoresFact() { if (Environment.ProcessorCount < 2) Skip = "the parallel path needs at least 2 processors"; }
        }

        // proof that the parallel path ran: the implicit function records the threads that call it
        sealed class Witness : BoundedImplicitFunction3d
        {
            readonly BoundedImplicitFunction3d inner;
            readonly ConcurrentDictionary<int, bool> threads = new ConcurrentDictionary<int, bool>();
            public Witness(BoundedImplicitFunction3d inner) { this.inner = inner; }
            public double Value(ref Vector3d pt) { threads[Environment.CurrentManagedThreadId] = true; return inner.Value(ref pt); }
            public AxisAlignedBox3d Bounds() => inner.Bounds();
            public int Threads => threads.Count;
        }

        static BoundedImplicitFunction3d Blob()
        {
            return new ImplicitUnion3d() {
                A = new ImplicitSphere3d() { Origin = new Vector3d(-0.3, 0, 0), Radius = 1 },
                B = new ImplicitSphere3d() { Origin = new Vector3d(0.4, 0.1, 0), Radius = 0.8 }
            };
        }

        static DMesh3 Run(BoundedImplicitFunction3d f, bool parallel, MarchingCubesPro.RootfindingModes mode = MarchingCubesPro.RootfindingModes.SingleLerp)
        {
            var g = new MarchingCubesPro() { Implicit = f, Bounds = f.Bounds().Expanded(0.2), CubeSize = 0.05, ParallelCompute = parallel, RootMode = mode };
            g.Generate();
            return g.Mesh;
        }

        static void AssertResult(DMesh3 m)
        {
            Assert.True(m.TriangleCount > 1000, $"{m.TriangleCount} triangles");
            Assert.True(m.CheckValidity());
            Assert.True(m.IsClosed());
            Assert.True(Invariance.AllFinite(m));
        }

        [NeedsCoresFact]
        public void Generate_ParallelEqualsSerial_LoopOrdersAndRepeatedRuns()
        {
            var w = new Witness(Blob());
            DMesh3 serial = Run(w, false);
            AssertResult(serial);
            foreach (int order in Orders)
                Assert.Equal("", Invariance.Difference(serial, Serial(order, () => Run(w, true))));
            for (int k = 0; k < 6; ++k)
                Assert.Equal("", Invariance.Difference(serial, Run(w, true)));
            Assert.True(w.Threads > 1, "the parallel path never ran on a second thread");
        }

        // the loop orders alone (one thread): they need no second core, so they also run where the test above is skipped
        [Theory]
        [InlineData(MarchingCubesPro.RootfindingModes.SingleLerp)]
        [InlineData(MarchingCubesPro.RootfindingModes.Bisection)]
        public void Generate_LoopOrders_GiveTheSerialMesh(MarchingCubesPro.RootfindingModes mode)
        {
            DMesh3 serial = Run(Blob(), false, mode);
            AssertResult(serial);
            foreach (int order in Orders)
                Assert.Equal("", Invariance.Difference(serial, Serial(order, () => Run(Blob(), true, mode))));
        }

        // more slabs than one batch of the parallel loop (4 per core, so on up to 16 cores): the batches are appended in order too
        [Fact]
        public void Generate_ManySlabs_GiveTheSerialMesh()
        {
            var f = new ImplicitSphere3d() { Origin = Vector3d.Zero, Radius = 1 };
            var g = new MarchingCubesPro() { Implicit = f, Bounds = f.Bounds().Expanded(0.1), CubeSize = 0.03, ParallelCompute = false };
            g.Generate();
            DMesh3 serial = g.Mesh;
            AssertResult(serial);
            Assert.True(g.CellDimensions.z > 64, $"{g.CellDimensions.z} slabs");
            foreach (int order in new[] { 0, -1, 2 }) {
                var p = new MarchingCubesPro() { Implicit = f, Bounds = f.Bounds().Expanded(0.1), CubeSize = 0.03 };
                DMesh3 par = order == 0 ? Generate(p) : Serial(order, () => Generate(p));
                Assert.Equal("", Invariance.Difference(serial, par));
            }
        }

        static DMesh3 Generate(MarchingCubesPro g) { g.Generate(); return g.Mesh; }

        [Fact]
        public void Generate_Reuse_TwiceOnOneInstance()
        {
            var g = new MarchingCubesPro() { Implicit = Blob(), Bounds = Blob().Bounds().Expanded(0.2), CubeSize = 0.05 };
            g.Generate();
            DMesh3 first = g.Mesh;
            g.Generate();
            Assert.Equal("", Invariance.Difference(first, g.Mesh));
        }

        // a sphere in every frame: the 2^k scales give the reference mesh, ids included, also on the parallel path
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Generate_Parallel_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 Sphere(Similarity t, bool parallel)
            {
                Vector3d c = t.Apply(Vector3d.Zero);
                var f = new ImplicitSphere3d() { Origin = c, Radius = t.Scale };
                var g = new MarchingCubesPro() { Implicit = f, Bounds = new AxisAlignedBox3d(c, 1.3 * t.Scale), CubeSize = 0.1 * t.Scale, ParallelCompute = parallel };
                g.Generate();
                return g.Mesh;
            }
            DMesh3 serial = Sphere(s, false), par = Sphere(s, true);
            AssertResult(serial);
            Assert.Equal("", Invariance.Difference(serial, par));
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(Sphere(Similarity.Identity, true), Invariance.MappedBack(par, s)));
        }
    }
}
