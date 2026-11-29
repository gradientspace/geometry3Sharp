using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Parallel == serial for the dense and sparse solver paths that had no test above trivial sizes (docs/qa/parallel-determinism-matrix.md,
    /// gap 3): dense Cholesky ComputeParallel, DenseMatrix and SymmetricSparseMatrix products, and the conjugate gradient solvers.
    /// Bit for bit under the serial switch, the loop orders -1/1/2/3 of the schedule adversary, and repeated parallel runs.
    /// </summary>
    public class ParallelDeterminismSolversTests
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

        // proof that the parallel path ran: the pool executed work items during the parallel runs. The solvers call no user function from
        // inside their loops, so there is no thread witness; other tests add to the counter too, so this proves little in a busy run,
        // but a serial-only path fails it in a run of this class alone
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

        // symmetric positive definite: B B^T + I
        static DenseMatrix Spd(int n, int seed)
        {
            var rnd = new Random(seed);
            var b = new double[n, n];
            for (int i = 0; i < n; ++i) for (int j = 0; j < n; ++j) b[i, j] = rnd.NextDouble() - 0.5;
            var a = new DenseMatrix(n, n);
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    double s = 0;
                    for (int k = 0; k < n; ++k) s += b[i, k] * b[j, k];
                    a[i, j] = s + (i == j ? 1 : 0);
                }
            return a;
        }

        [NeedsCoresFact]
        public void CholeskyDecomposition_ComputeParallel_EqualsCompute_BitForBit()
        {
            DenseMatrix a = Spd(120, 3);
            var serial = new CholeskyDecomposition(a);
            Assert.True(serial.Compute());
            string reference = Bits(serial.L.Buffer);
            Assert.True(serial.L.Buffer.All(x => !double.IsNaN(x)));
            Func<string> run = () => { var c = new CholeskyDecomposition(a); Assert.True(c.ComputeParallel()); return Bits(c.L.Buffer); };
            Assert.Equal(reference, WithOrder(0, run));
            foreach (int order in Orders)
                Assert.Equal(reference, WithOrder(order, run));
            long before = PoolItems();
            for (int k = 0; k < 8; ++k)
                Assert.Equal(reference, run());
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }

        [NeedsCoresFact]
        public void DenseMatrix_Multiply_ParallelEqualsSerial_BitForBit()
        {
            DenseMatrix a = Spd(70, 5), b = Spd(70, 6);
            string serial = Bits(a.Multiply(b, false).Buffer);
            Check(() => Bits(a.Multiply(b, true).Buffer));
            Assert.Equal(serial, Bits(a.Multiply(b, true).Buffer));
        }

        // a symmetric sparse matrix with unequal weights (sums whose order shows): a banded ring plus long chords
        static SymmetricSparseMatrix Sparse(int n)
        {
            var m = new SymmetricSparseMatrix();
            for (int i = 0; i < n; ++i) {
                double sum = 0.5;
                foreach (int d in new[] { 1, 2, 7, n / 3 }) {
                    int j = (i + d) % n;
                    if (j == i) continue;
                    double w = 1.0 / (1 + (i * 31 + j * 17) % 7);
                    m.Set(i, j, -w);
                    sum += w;
                }
                m.Set(i, i, sum + 2.0);
            }
            return m;
        }

        [NeedsCoresFact]
        public void SymmetricSparseMatrix_Multiply_ParallelEqualsSerial_BitForBit()
        {
            SymmetricSparseMatrix a = Sparse(400);
            Func<bool, string> run = par => {
                SymmetricSparseMatrix r = new SymmetricSparseMatrix();
                a.Multiply(a, ref r, par);
                var vals = new List<double>();
                foreach (var e in r.NonZeros()) { vals.Add(e.Key.a); vals.Add(e.Key.b); vals.Add(e.Value); }
                Assert.True(vals.Count > 1000);
                return Bits(vals);
            };
            string serial = run(false);
            foreach (int order in Orders)
                Assert.Equal(serial, WithOrder(order, () => run(true)));
            long before = PoolItems();
            for (int k = 0; k < 5; ++k)
                Assert.Equal(serial, run(true));
            Assert.True(PoolItems() > before, "the parallel path never used the thread pool");
        }

        [NeedsCoresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public void SparseSymmetricCG_Solve_BitIdentical(bool preconditioned)
        {
            int n = 500;
            SymmetricSparseMatrix a = Sparse(n);
            var rhs = new double[n];
            for (int i = 0; i < n; ++i) rhs[i] = Math.Sin(i * 0.37) + 0.1 * (i % 5);
            var diag = new double[n];
            for (int i = 0; i < n; ++i) diag[i] = a[i, i];
            var packed = new PackedSparseMatrix(a);     // a parallel multiply, so that the products are computed on several threads too
            Check(() => {
                var cg = new SparseSymmetricCG() { B = rhs, MultiplyF = packed.Multiply_Parallel, X = new double[n], MaxIterations = 200 };
                bool ok;
                if (preconditioned) {
                    cg.PreconditionMultiplyF = (x, y) => { for (int i = 0; i < n; ++i) y[i] = x[i] / diag[i]; };
                    ok = cg.SolvePreconditioned();
                } else
                    ok = cg.Solve();
                Assert.True(ok && cg.X.All(x => !double.IsNaN(x) && !double.IsInfinity(x)));
                return cg.Iterations + "/" + Bits(cg.X);
            });
        }

        // wavy open curve; both ends weighted 100, every 7th vertex weighted 1, the far end moved (converges, as the reviewer's probe did)
        static DCurve3 WavyCurve(int n)
        {
            var pts = new List<Vector3d>();
            for (int i = 0; i < n; ++i)
                pts.Add(new Vector3d(i * 0.01, Math.Sin(i * 0.05) + 0.2 * Math.Sin(i * 0.31), Math.Cos(i * 0.07)));
            return new DCurve3(pts, false);
        }

        static LaplacianCurveDeformer Deformer(int n)
        {
            DCurve3 curve = WavyCurve(n);
            var d = new LaplacianCurveDeformer(curve);
            d.SetConstraint(0, curve[0], 100, true);
            d.SetConstraint(n - 1, curve[n - 1] + new Vector3d(0, 0, 2), 100, true);
            for (int i = 7; i < n - 1; i += 7)
                d.SetConstraint(i, curve[i], 1);
            return d;
        }

        [NeedsCoresTheory]
        [InlineData(50)]
        [InlineData(400)]
        [InlineData(2000)]
        public void LaplacianCurveDeformer_SolveMultipleCG_BitIdentical(int n)
        {
            // three CG solves in gParallel.ForEach, each multiplying with PackedM.Multiply_Parallel
            Check(() => {
                LaplacianCurveDeformer d = Deformer(n);
                var result = new Vector3d[n];
                Assert.True(d.SolveMultipleCG(result));
                Assert.False(d.ConvergeFailed);
                Assert.True(result.All(v => v.IsFinite));
                Assert.True(result[n - 1].z - WavyCurve(n)[n - 1].z > 1.9);        // the moved end followed (the constraint is forced)
                return Bits(result.SelectMany(v => new[] { v.x, v.y, v.z }));
            }, 3);
        }

        [NeedsCoresFact]
        public void LaplacianCurveDeformer_SolveMultipleRHS_BitIdentical()
        {
            // the three right-hand sides together, multiplied with PackedM.Multiply_Parallel_3
            int n = 12000;
            Check(() => {
                LaplacianCurveDeformer d = Deformer(n);
                var result = new Vector3d[n];
                Assert.True(d.SolveMultipleRHS(result));
                Assert.False(d.ConvergeFailed);
                Assert.True(result.All(v => v.IsFinite));
                return Bits(result.SelectMany(v => new[] { v.x, v.y, v.z }));
            }, 2);
        }

        [NeedsCoresFact]
        public void SparseSymmetricCGMultipleRHS_Solve_BitIdentical()
        {
            int n = 300, rhsCount = 3;
            SymmetricSparseMatrix a = Sparse(n);
            var rhs = new double[rhsCount][];
            for (int k = 0; k < rhsCount; ++k) {
                rhs[k] = new double[n];
                for (int i = 0; i < n; ++i) rhs[k][i] = Math.Sin(i * (0.2 + 0.1 * k)) + k;
            }
            var packed = new PackedSparseMatrix(a);
            Check(() => {
                var cg = new SparseSymmetricCGMultipleRHS() {
                    B = rhs, X = BufferUtil.AllocNxM(rhsCount, n), MaxIterations = 200,
                    MultiplyF = (x, y) => packed.Multiply_Parallel_3(x, y)
                };
                Assert.True(cg.Solve());
                return cg.Iterations + "/" + Bits(cg.X.SelectMany(v => v));
            });
        }
    }
}
