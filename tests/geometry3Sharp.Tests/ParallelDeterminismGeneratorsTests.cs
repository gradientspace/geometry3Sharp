using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Parallel == serial for the contouring generators that had no bit-for-bit check (docs/qa/parallel-determinism-matrix.md):
    /// every loop order of the schedule adversary (SerialOrderOnThisThread -1, 1, 2, 3), the serial switch and repeated
    /// parallel runs give the same mesh, ids and order included.
    /// </summary>
    public class ParallelDeterminismGeneratorsTests
    {
        static readonly int[] Orders = { -1, 1, 2, 3 };

        static T WithOrder<T>(int order, Func<T> f)
        {
            bool serial = gParallel.SerialOnThisThread;
            int savedOrder = gParallel.SerialOrderOnThisThread;
            gParallel.SerialOnThisThread = true;
            gParallel.SerialOrderOnThisThread = order;
            try { return f(); }
            finally { gParallel.SerialOrderOnThisThread = savedOrder; gParallel.SerialOnThisThread = serial; }
        }

        // the parallel path needs a second core; without one these tests prove nothing, so they are skipped with a reason
        sealed class NeedsCoresFact : FactAttribute
        {
            public NeedsCoresFact() { if (Environment.ProcessorCount < 2) Skip = "the parallel path needs at least 2 processors"; }
        }
        sealed class NeedsCoresTheory : TheoryAttribute
        {
            public NeedsCoresTheory() { if (Environment.ProcessorCount < 2) Skip = "the parallel path needs at least 2 processors"; }
        }

        // proof that the parallel path ran: the implicit function records the threads that call it. The serial runs add only the
        // test thread, so more than one thread over all runs means the parallel runs used the pool (forcing the serial path fails)
        sealed class Witness : ImplicitFunction3d
        {
            readonly ImplicitFunction3d inner;
            readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> threads = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
            public Witness(ImplicitFunction3d inner) { this.inner = inner; }
            public double Value(ref Vector3d pt) { threads[Environment.CurrentManagedThreadId] = true; return inner.Value(ref pt); }
            public int Threads { get { return threads.Count; } }
        }

        // the same for an operation without a callback: the pool executed work items while the parallel runs went on
        // (other tests add to the counter too; a serial-only path would not, in a run of this class alone)
        #if NETCOREAPP
        static long PoolItems() { return System.Threading.ThreadPool.CompletedWorkItemCount; }
#else
        // (no such counter on .NET Framework: the check passes there, the thread witness and the bit comparison remain)
        static long poolFake;
        static long PoolItems() { return ++poolFake; }
#endif

        static ImplicitUnion3d Blob()
        {
            return new ImplicitUnion3d() {
                A = new ImplicitSphere3d() { Origin = new Vector3d(-0.3, 0, 0), Radius = 1 },
                B = new ImplicitSphere3d() { Origin = new Vector3d(0.4, 0.1, 0), Radius = 0.8 }
            };
        }

        static void AssertSame(DMesh3 expected, DMesh3 actual, string what)
        {
            Assert.True(actual != null && actual.TriangleCount > 100, what + ": empty result");
            string d = Invariance.Difference(expected, actual);
            Assert.True(d == "", what + ": " + d);
        }

        static void AssertClosed(DMesh3 m)
        {
            Assert.True(Invariance.AllFinite(m));
            Assert.True(m.IsClosed());
        }

        // run: ParallelCompute-like switch -> mesh. reference = the switch off; then the adversary orders, then parallel runs
        static void Check(Func<bool, DMesh3> run, Witness witness, int repeats = 6)
        {
            DMesh3 serial = run(false);
            AssertClosed(serial);
            foreach (int order in Orders)
                AssertSame(serial, WithOrder(order, () => run(true)), "loop order " + order);
            for (int k = 0; k < repeats; ++k)
                AssertSame(serial, run(true), "parallel run " + k);
            Assert.True(witness.Threads > 1, "the parallel path never ran on a second thread");
        }

        [NeedsCoresFact]
        public void MarchingCubes_SerialOrdersAndParallel_BitIdentical()
        {
            var w = new Witness(Blob());
            Check(par => {
                var mc = new MarchingCubes() { Implicit = w, Bounds = Blob().Bounds().Expanded(0.2), CubeSize = 0.07, ParallelCompute = par };
                mc.Generate();
                return mc.Mesh;
            }, w);
        }

        [NeedsCoresFact]
        public void MarchingCubes_Reuse_ComputeTwiceOnOneInstance()
        {
            var mc = new MarchingCubes() { Implicit = Blob(), Bounds = Blob().Bounds().Expanded(0.2), CubeSize = 0.07 };
            mc.Generate();
            DMesh3 first = new DMesh3(mc.Mesh);
            mc.Generate();
            AssertSame(first, mc.Mesh, "second Generate");
        }

        // MarchingCubesPro: ids and order follow the thread schedule (#1877), so the check is the triangle set; the bit-for-bit
        // check (Invariance.Difference, as in the test above) comes with the fix of #1877
        [NeedsCoresFact]
        public void MarchingCubesPro_SerialOrdersAndParallel_SameTriangleSet()
        {
            var w = new Witness(Blob());
            Func<bool, DMesh3> run = par => {
                var g = new MarchingCubesPro() { Implicit = w, Bounds = Blob().Bounds().Expanded(0.2), CubeSize = 0.07, ParallelCompute = par };
                g.Generate();
                return g.Mesh;
            };
            DMesh3 serial = run(false);
            AssertClosed(serial);
            Assert.True(serial.TriangleCount > 100);
            foreach (int order in Orders) {
                DMesh3 o = WithOrder(order, () => run(true));
                AssertClosed(o);
                Assert.Equal("", Invariance.GeometricDifference(serial, o));
            }
            for (int k = 0; k < 6; ++k) {
                DMesh3 p = run(true);
                AssertClosed(p);
                Assert.Equal("", Invariance.GeometricDifference(serial, p));
            }
            Assert.True(w.Threads > 1, "the parallel path never ran on a second thread");
        }

        [NeedsCoresFact]
        public void AdaptiveDualContouring_SerialOrdersAndParallel_BitIdentical()
        {
            var w = new Witness(Blob());
            Check(par => {
                var a = new AdaptiveDualContouring() {
                    Implicit = w, Bounds = Blob().Bounds().Expanded(0.2), CellSize = 0.12, MaxLevel = 3, ParallelCompute = par
                };
                a.Generate();
                return a.Mesh;
            }, w);
        }

        static List<Vector3d> TerrainPoints(int n, int seed)
        {
            var rnd = new Random(seed);
            var l = new List<Vector3d>();
            for (int i = 0; i < n; ++i) {
                double x = rnd.NextDouble() * 40, y = rnd.NextDouble() * 40;
                l.Add(new Vector3d(x, y, 2 * Math.Sin(x / 5) + Math.Cos(y / 4) + (rnd.NextDouble() < 0.1 ? 3 : 0)));
            }
            return l;
        }

        // TerrainDualContouring has no switch: serial is gParallel.SerialOnThisThread. The terrain mesh is open, so the check is
        // finite, with triangles, and bit-equal
        [NeedsCoresTheory]
        [InlineData(true)]
        [InlineData(false)]
        public void TerrainDualContouring_SerialOrdersAndParallel_BitIdentical(bool adaptive)
        {
            List<Vector3d> pts = TerrainPoints(4000, 7);
            Func<DMesh3> run = () => {
                var t = new TerrainDualContouring(pts) { GridResolution = 48, Adaptive = adaptive, PointRadius = 1.0 };
                Assert.True(t.Compute());
                return t.Result;
            };
            DMesh3 serial = WithOrder(0, run);
            Assert.True(serial.TriangleCount > 100 && Invariance.AllFinite(serial));
            foreach (int order in Orders)
                AssertSame(serial, WithOrder(order, run), "loop order " + order);
            long before = PoolItems();
            for (int k = 0; k < 6; ++k)
                AssertSame(serial, run(), "parallel run " + k);
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }
    }
}
