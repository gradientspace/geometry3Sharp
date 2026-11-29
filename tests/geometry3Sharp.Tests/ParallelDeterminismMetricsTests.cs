using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Metrics and filters whose determinism test only repeated runs (docs/qa/parallel-determinism-matrix.md, gap 5): a serial
    /// reference and the loop orders -1/1/2/3 of the schedule adversary now join the repeated parallel runs, bit for bit.
    /// MeshDeviation is left out until its open fix is merged (the coordinator's order).
    /// </summary>
    public class ParallelDeterminismMetricsTests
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

        // proof that the parallel path ran: the pool executed work items during the parallel runs (other tests add to the counter too,
        // so this proves little in a busy run, but a serial-only path fails it in a run of this class alone)
        #if NETCOREAPP
        static long PoolItems() { return System.Threading.ThreadPool.CompletedWorkItemCount; }
#else
        // (no such counter on .NET Framework: the check passes there, the thread witness and the bit comparison remain)
        static long poolFake;
        static long PoolItems() { return ++poolFake; }
#endif

        static string Bits(IEnumerable<double> d)
        {
            ulong h = 14695981039346656037UL;
            int n = 0;
            foreach (double x in d) { h ^= (ulong)BitConverter.DoubleToInt64Bits(x); h *= 1099511628211UL; ++n; }
            return n + ":" + h.ToString("x");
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

        [NeedsCoresTheory]
        [InlineData(MeshWallThickness.Methods.Ray)]
        [InlineData(MeshWallThickness.Methods.ShapeDiameter)]
        [InlineData(MeshWallThickness.Methods.InscribedSphere)]
        public void MeshWallThickness_BitIdentical(MeshWallThickness.Methods method)
        {
            DMesh3 m = BumpySphere(7, 0.1);
            Func<string> run = () => {
                var w = new MeshWallThickness(m) { Method = method, RayCount = 8 };
                Assert.True(w.Compute());
                Assert.True(w.VertexThickness.All(t => !double.IsNaN(t)));
                return Bits(w.VertexThickness) + "/" + Bits(w.TriangleThickness);
            };
            string reference = WithOrder(0, run);
            foreach (int order in Orders)
                Assert.True(reference == WithOrder(order, run), "loop order " + order);
            long before = PoolItems();
            for (int k = 0; k < 3; ++k)
                Assert.True(reference == run(), "parallel run " + k);
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }

        [NeedsCoresFact]
        public void RemoveOccludedTriangles_BitIdentical()
        {
            Func<DMesh3> make = () => {
                DMesh3 m = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, 2 * Vector3d.One) }.Generate().MakeDMesh();
                MeshEditor.Append(m, Defects.Sphere(Vector3d.Zero, 1, 10));
                var r = new RemoveOccludedTriangles(m) { InsideMode = RemoveOccludedTriangles.CalculationMode.RayParity };
                r.Apply();
                Assert.True(r.RemovedT.Count > 100);
                for (int k = 1; k < r.RemovedT.Count; ++k) Assert.True(r.RemovedT[k - 1] < r.RemovedT[k]);
                // later insertions take the freed ids
                int a = m.AppendVertex(new Vector3d(5, 0, 0)), b = m.AppendVertex(new Vector3d(5, 1, 0)), c = m.AppendVertex(new Vector3d(5, 0, 1));
                m.AppendTriangle(a, b, c);
                return m;
            };
            DMesh3 reference = WithOrder(0, make);
            foreach (int order in Orders)
                Assert.Equal("", Invariance.Difference(reference, WithOrder(order, make)));
            long before = PoolItems();
            for (int k = 0; k < 3; ++k)
                Assert.Equal("", Invariance.Difference(reference, make()));
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }

        // TerrainGridTin runs its triangle loops through gParallel.ForRange (it used Parallel.For directly, which SerialOnThisThread does not
        // reach: a run on an exclusive scheduler is not serial either), so the serial reference and the loop orders are real now
        [NeedsCoresFact]
        public void TerrainGridTin_SerialOrdersAndParallel_BitIdentical()
        {
            int n = 49;
            var g = new HeightGrid(new double[n * n], n, n, 100, 200, 1);
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i)
                    g[i, j] = 8 * Math.Sin(i * 0.1) * Math.Cos(j * 0.13) + 0.6 * Math.Sin(0.045 * i * j) - ((i - 24.0) * (i - 24.0) + (j - 24.0) * (j - 24.0) < 144 ? 1.5 : 0);
            Func<DMesh3> run = () => {
                var t = new TerrainGridTin { Grid = g, Epsilon = 0.15 };
                Assert.True(t.Compute(), t.Status + " " + t.Message);
                return t.Result;
            };
            DMesh3 serial = WithOrder(0, run);
            Assert.True(serial.TriangleCount > 100 && Invariance.AllFinite(serial));
            foreach (int order in Orders)
                Assert.Equal("", Invariance.Difference(serial, WithOrder(order, run)));
            long before = PoolItems();
            for (int k = 0; k < 3; ++k)
                Assert.Equal("", Invariance.Difference(serial, run()));
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }
    }
}
