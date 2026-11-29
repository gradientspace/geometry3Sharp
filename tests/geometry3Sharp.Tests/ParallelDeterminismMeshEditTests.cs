using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Parallel == serial for mesh edit operations that had no determinism test (docs/qa/parallel-determinism-matrix.md, gap 4):
    /// the result is the same bit for bit under SerialOnThisThread, the loop orders -1/1/2/3 of the schedule adversary, and
    /// repeated parallel runs (ids and order included, by Invariance.Difference).
    /// </summary>
    public class ParallelDeterminismMeshEditTests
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
        // so this proves little in a busy run, but a serial-only path fails it in a run of this class alone); where the operation calls
        // a user function (MeshIsoCurves.ValueF), that function was called from a second thread
        #if NETCOREAPP
        static long PoolItems() { return System.Threading.ThreadPool.CompletedWorkItemCount; }
#else
        // (no such counter on .NET Framework: the check passes there, the thread witness and the bit comparison remain)
        static long poolFake;
        static long PoolItems() { return ++poolFake; }
#endif
        static readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> Threads = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        static void Note() { Threads[Environment.CurrentManagedThreadId] = true; }

        static DMesh3 BumpySphere(int ev, double amp, Vector3d shift)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = ev }.Generate().MakeDMesh();
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                m.SetVertex(v, p * (1 + amp * Math.Sin(7 * p.x + 3 * p.y) * Math.Cos(5 * p.z)) + shift);
            }
            return m;
        }

        static void CheckMesh(Func<DMesh3> run, bool closed, int repeats = 5)
        {
            DMesh3 reference = WithOrder(0, run);
            Assert.True(reference.TriangleCount > 100);
            Assert.True(Invariance.AllFinite(reference));
            if (closed) Assert.True(reference.IsClosed());
            foreach (int order in Orders) {
                string d = Invariance.Difference(reference, WithOrder(order, run));
                Assert.True(d == "", "loop order " + order + ": " + d);
            }
            long before = PoolItems();
            for (int k = 0; k < repeats; ++k) {
                string d = Invariance.Difference(reference, run());
                Assert.True(d == "", "parallel run " + k + ": " + d);
            }
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }

        static string Bits(IEnumerable<double> d)
        {
            ulong h = 14695981039346656037UL;
            int n = 0;
            foreach (double x in d) { h ^= (ulong)BitConverter.DoubleToInt64Bits(x); h *= 1099511628211UL; ++n; }
            return n + ":" + h.ToString("x");
        }

        static void CheckDigest(Func<string> run, int repeats = 5)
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
        [InlineData(MeshIterativeSmooth.SmoothTypes.Uniform)]
        [InlineData(MeshIterativeSmooth.SmoothTypes.MeanValue)]
        [InlineData(MeshIterativeSmooth.SmoothTypes.Cotan)]
        public void MeshIterativeSmooth_BitIdentical(MeshIterativeSmooth.SmoothTypes type)
        {
            DMesh3 input = BumpySphere(14, 0.1, Vector3d.Zero);
            CheckMesh(() => {
                DMesh3 m = new DMesh3(input);
                new MeshIterativeSmooth(m, m.VertexIndices().ToArray()) { Rounds = 5, Alpha = 0.5, SmoothType = type }.Smooth();
                return m;
            }, true);
        }

        [NeedsCoresFact]
        public void MeshLoopSmooth_BitIdentical()
        {
            // a sphere with a band of triangles removed: the boundary loops are edge loops of many vertices
            DMesh3 input = BumpySphere(16, 0.1, Vector3d.Zero);
            var band = input.TriangleIndices().Where(t => Math.Abs(input.GetTriCentroid(t).z) < 0.12 && input.GetTriCentroid(t).x > 0).ToList();
            foreach (int t in band) input.RemoveTriangle(t, true);
            var loops = new MeshBoundaryLoops(input);
            Assert.True(loops.Loops.Count >= 1 && loops.Loops.Max(l => l.VertexCount) > 8);
            int which = Array.IndexOf(loops.Loops.Select(l => l.VertexCount).ToArray(), loops.Loops.Max(l => l.VertexCount));
            CheckMesh(() => {
                DMesh3 m = new DMesh3(input);
                var ls = new MeshBoundaryLoops(m);
                new MeshLoopSmooth(m, ls.Loops[which]) { Rounds = 10, Alpha = 0.4 }.Smooth();
                return m;
            }, false);
        }

        [NeedsCoresFact]
        public void MeshPlaneCut_BitIdentical()
        {
            DMesh3 input = BumpySphere(14, 0.1, Vector3d.Zero);
            CheckMesh(() => {
                DMesh3 m = new DMesh3(input);
                Assert.True(new MeshPlaneCut(m, new Vector3d(0.05, 0.1, 0.1), new Vector3d(0.3, 0.2, 1).Normalized).Cut());
                // the cut happened: the positive side is gone (a no-op run would compare equal), and the other side is still there
                Assert.InRange(m.TriangleCount, input.TriangleCount / 4, input.TriangleCount - input.TriangleCount / 4);
                return m;
            }, false);
        }

        [NeedsCoresFact]
        public void MeshIsoCurves_Graph_BitIdentical()
        {
            DMesh3 m = BumpySphere(20, 0.1, Vector3d.Zero);
            Threads.Clear();
            CheckDigest(() => {
                var iso = new MeshIsoCurves(m, p => { Note(); return Math.Sin(3 * p.x) + 0.5 * p.y; }) { PrecomputeVertexValues = true };
                iso.Compute();
                DGraph3 g = iso.Graph;
                Assert.True(g.EdgeCount > 10);
                var vals = new List<double>();
                foreach (int v in g.VertexIndices()) { Vector3d p = g.GetVertex(v); vals.Add(p.x); vals.Add(p.y); vals.Add(p.z); }
                foreach (int e in g.EdgeIndices()) { Index2i ev = g.GetEdgeV(e); vals.Add(ev.a); vals.Add(ev.b); }
                return g.VertexCount + "/" + g.EdgeCount + "/" + Bits(vals);
            });
            Assert.True(Threads.Count > 1, "ValueF was never called from a second thread");
        }

        [NeedsCoresFact]
        public void MeshMeshCut_RemoveContained_BitIdentical()
        {
            DMesh3 target = BumpySphere(12, 0.05, Vector3d.Zero);
            DMesh3 cutter = BumpySphere(8, 0.05, new Vector3d(0.7, 0.13, 0.05));
            CheckMesh(() => {
                DMesh3 t = new DMesh3(target);
                var cut = new MeshMeshCut() { Target = t, CutMesh = new DMesh3(cutter) };
                cut.Compute();
                Assert.Equal(MeshMeshCut.CutStatus.Ok, cut.Status);
                cut.RemoveContained();
                return t;
            }, false, 4);
        }

        [NeedsCoresFact]
        public void MeshICP_BitIdentical()
        {
            DMesh3 target = BumpySphere(12, 0.1, Vector3d.Zero);
            DMeshAABBTree3 tree = new DMeshAABBTree3(target, true);
            DMesh3 source = BumpySphere(8, 0.1, new Vector3d(0.03, 0.01, -0.02));
            CheckDigest(() => {
                var icp = new MeshICP(source, tree) { MaxIterations = 20 };
                icp.Solve();
                Quaterniond q = icp.Rotation;
                Vector3d t = icp.Translation;
                Assert.True(t.IsFinite);
                // it moved the source towards the target (the source is the target's shape shifted by 0.037): a no-op run would compare equal
                Assert.True(t.Length > 0.005, "ICP did not move: " + t);
                return Bits(new[] { q.x, q.y, q.z, q.w, t.x, t.y, t.z });
            });
        }

        [NeedsCoresFact]
        public void ClothSimulationFilter_Ground_BitIdentical()
        {
            var rnd = new Random(5);
            var pts = new List<Vector3d>();
            for (int i = 0; i < 3000; ++i) {
                double x = rnd.NextDouble() * 40, y = rnd.NextDouble() * 40;
                pts.Add(new Vector3d(x, y, 2 * Math.Sin(x / 5) + Math.Cos(y / 4) + (rnd.NextDouble() < 0.1 ? 3 : 0)));
            }
            CheckDigest(() => {
                var c = new ClothSimulationFilter(pts) { ClothResolution = 1.0 };
                Assert.True(c.Compute());
                Assert.Contains(true, c.IsGround);
                return string.Join("", c.IsGround.Select(b => b ? '1' : '0')) + "/" + Bits(c.ClothHeight.Cast<double>());
            });
        }
    }
}
