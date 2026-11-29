using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Parallel == serial for the grid and field samplers that had no determinism test (docs/qa/parallel-determinism-matrix.md,
    /// gap 2): the serial switch or SerialOnThisThread, the loop orders -1/1/2/3 of the schedule adversary, and repeated
    /// parallel runs give the same grid, bit for bit.
    /// </summary>
    public class ParallelDeterminismGridsTests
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

        // proof that the parallel path ran: the pool executed work items during the parallel runs (the serial paths queue none; other
        // tests add to the counter too, so this proves little in a busy run, but a serial-only path fails it in a run of this class alone),
        // and where the operation calls a user function, that function was called from a second thread
        #if NETCOREAPP
        static long PoolItems() { return System.Threading.ThreadPool.CompletedWorkItemCount; }
#else
        // (no such counter on .NET Framework: the check passes there, the thread witness and the bit comparison remain)
        static long poolFake;
        static long PoolItems() { return ++poolFake; }
#endif
        static readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> Threads = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        static void Note() { Threads[Environment.CurrentManagedThreadId] = true; }
        sealed class NotedField : BoundedImplicitFunction3d
        {
            readonly BoundedImplicitFunction3d inner;
            public NotedField(BoundedImplicitFunction3d inner) { this.inner = inner; }
            public double Value(ref Vector3d pt) { Note(); return inner.Value(ref pt); }
            public AxisAlignedBox3d Bounds() { return inner.Bounds(); }
        }

        static DMesh3 BumpySphere(int ev, double amp)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = ev }.Generate().MakeDMesh();
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                m.SetVertex(v, p * (1 + amp * Math.Sin(7 * p.x + 3 * p.y) * Math.Cos(5 * p.z)));
            }
            return m;
        }

        static string Bits(IEnumerable<double> d)
        {
            ulong h = 14695981039346656037UL;
            int n = 0;
            foreach (double x in d) { h ^= (ulong)BitConverter.DoubleToInt64Bits(x); h *= 1099511628211UL; ++n; }
            return n + ":" + h.ToString("x");
        }
        static string Bits(IEnumerable<int> d)
        {
            ulong h = 14695981039346656037UL;
            int n = 0;
            foreach (int x in d) { h ^= (ulong)(uint)x; h *= 1099511628211UL; ++n; }
            return n + ":" + h.ToString("x");
        }

        // reference = serial in the given order 0; then the other orders and parallel runs must give the same digest
        static void Check(Func<string> run, int repeats = 5)
        {
            string reference = WithOrder(0, run);
            foreach (int order in Orders)
                Assert.True(reference == WithOrder(order, run), "loop order " + order);
            long before = PoolItems();
            for (int k = 0; k < repeats; ++k)
                Assert.True(reference == run(), "parallel run " + k);
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }

        [NeedsCoresTheory]
        [InlineData(MeshSignedDistanceGrid.ComputeModes.NarrowBandOnly)]
        [InlineData(MeshSignedDistanceGrid.ComputeModes.NarrowBand_SpatialFloodFill)]
        public void MeshSignedDistanceGrid_DistancesAndClosestTriangles_BitIdentical(MeshSignedDistanceGrid.ComputeModes mode)
        {
            DMesh3 m = BumpySphere(8, 0.15);
            DMeshAABBTree3 tree = new DMeshAABBTree3(m, true);
            Threads.Clear();
            Check(() => {
                var sdf = new MeshSignedDistanceGrid(m, 0.08, tree) {
                    ComputeMode = mode, NarrowBandMaxDistance = 0.3, WantClosestTriGrid = true, ExactBandWidth = 2,
                    CancelF = () => { Note(); return false; }
                };
                sdf.Compute();
                Assert.True(sdf.Grid.Buffer.All(f => !float.IsNaN(f)));
                return Bits(sdf.Grid.Buffer.Select(f => (double)f)) + "/" + Bits(sdf.ClosestTriGrid.Buffer);
            });
            Assert.True(Threads.Count > 1, "CancelF was never called from a second thread");
        }

        [NeedsCoresFact]
        public void MeshSignedDistanceGrid_UseParallelFalse_EqualsParallel()
        {
            DMesh3 m = BumpySphere(8, 0.15);
            Func<bool, string> run = par => {
                var sdf = new MeshSignedDistanceGrid(m, 0.08) { UseParallel = par, WantClosestTriGrid = true, ExactBandWidth = 2 };
                sdf.Compute();
                return Bits(sdf.Grid.Buffer.Select(f => (double)f)) + "/" + Bits(sdf.ClosestTriGrid.Buffer);
            };
            string serial = run(false);
            long before = PoolItems();
            for (int k = 0; k < 4; ++k)
                Assert.Equal(serial, run(true));
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }

        [NeedsCoresFact]
        public void CachingMeshSDF_Values_BitIdentical()
        {
            DMesh3 m = BumpySphere(8, 0.15);
            DMeshAABBTree3 tree = new DMeshAABBTree3(m, true);
            Threads.Clear();
            Check(() => {
                var sdf = new CachingMeshSDF(m, 0.08, tree) { MaxOffsetDistance = 0.3f, CancelF = () => { Note(); return false; } };
                sdf.Initialize();
                Vector3i d = sdf.Dimensions;
                var vals = new List<double>();
                for (int k = 0; k < d.z; ++k)
                    for (int j = 0; j < d.y; ++j)
                        for (int i = 0; i < d.x; ++i)
                            vals.Add(sdf.GetValue(new Vector3i(i, j, k)));
                Assert.True(vals.All(v => !double.IsNaN(v)));
                return Bits(vals);
            }, 3);
            Assert.True(Threads.Count > 1, "CancelF was never called from a second thread");
        }

        [NeedsCoresTheory]
        [InlineData(MeshScalarSamplingGrid.ComputeModes.NarrowBand)]
        [InlineData(MeshScalarSamplingGrid.ComputeModes.FullGrid)]
        public void MeshScalarSamplingGrid_Values_BitIdentical(MeshScalarSamplingGrid.ComputeModes mode)
        {
            DMesh3 m = BumpySphere(8, 0.15);
            Threads.Clear();
            Check(() => {
                var g = new MeshScalarSamplingGrid(m, 0.1, p => { Note(); return Math.Sin(3 * p.x) + p.y * p.z; }) { ComputeMode = mode };
                g.Compute();
                return Bits(g.Grid.Buffer.Select(f => (double)f));
            });
            Assert.True(Threads.Count > 1, "the field was never called from a second thread");
        }

        [NeedsCoresFact]
        public void ImplicitFieldSampler3d_Sample_BitIdentical()
        {
            var shape = new ImplicitUnion3d() {
                A = new ImplicitSphere3d() { Origin = new Vector3d(-0.3, 0, 0), Radius = 1 },
                B = new ImplicitSphere3d() { Origin = new Vector3d(0.4, 0.1, 0), Radius = 0.8 }
            };
            var noted = new NotedField(shape);
            Threads.Clear();
            Check(() => {
                var s = new ImplicitFieldSampler3d(shape.Bounds().Expanded(0.5), 0.05);
                s.Sample(noted, 0.3);
                return Bits(s.Grid.Buffer.Select(f => (double)f));
            });
            Assert.True(Threads.Count > 1, "the field was never called from a second thread");
        }

        // WindingNumberOctree with PropagateValues: a node value is evaluated or copied from a neighbour depending on the
        // schedule, and the sign of a zero value follows it (#1878). The check is with == (+0 equals -0): same cells, same values.
        [NeedsCoresFact]
        public void WindingNumberOctree_CellsAndNodeValues_EqualUnderEveryLoopOrder()
        {
            DMesh3 m = BumpySphere(10, 0.1);
            DMeshAABBTree3 tree = new DMeshAABBTree3(m, true);
            Threads.Clear();
            Func<(List<Vector3i>, List<double>)> run = () => {
                var oct = new WindingNumberOctree(m, tree) { MaxDepth = 5, RegionF = (min, size) => { Note(); return true; } };
                oct.Build();
                var vals = new List<double>();
                foreach (Vector3i c in oct.SurfaceCells)
                    for (int q = 0; q < 8; ++q)
                        vals.Add(oct.NodeValue(c + new Vector3i(q & 1, (q >> 1) & 1, (q >> 2) & 1)));
                return (oct.SurfaceCells, vals);
            };
            var (cells, values) = WithOrder(0, run);
            Assert.True(cells.Count > 100);
            Assert.True(values.All(v => !double.IsNaN(v) && !double.IsInfinity(v)));
            Action<(List<Vector3i>, List<double>), string> same = (r, what) => {
                Assert.True(r.Item1.SequenceEqual(cells), what + ": cells");
                Assert.True(r.Item2.SequenceEqual(values), what + ": node values");     // (== : -0 equals +0, #1878)
            };
            foreach (int order in Orders)
                same(WithOrder(order, run), "loop order " + order);
            long before = PoolItems();
            for (int k = 0; k < 5; ++k)
                same(run(), "parallel run " + k);
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
            Assert.True(Threads.Count > 1, "RegionF was never called from a second thread");
        }
    }
}
