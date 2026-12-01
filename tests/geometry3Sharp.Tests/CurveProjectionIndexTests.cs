using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The segment index of the library's own DCurveProjectionTarget (#1796): MeshTopology.AddRemeshConstraints (so
    /// PreserveBoundaryAndFeatures), PreserveBoundaryLoops and MeshLoopClosure project onto their curves through a box
    /// hierarchy instead of a scan over every segment, which made a remesh with long crease loops quadratic. The index must
    /// return the scan's point bit for bit; the public constructor keeps the scan. Procedural inputs only.
    /// </summary>
    public class CurveProjectionIndexTests
    {
        static DCurve3 RandomCurve(Random rnd, int n, bool closed, double step)
        {
            var c = new DCurve3();
            Vector3d p = Vector3d.Zero;
            for (int i = 0; i < n; ++i) {
                c.AppendVertex(p);
                p += step * new Vector3d(rnd.NextDouble() - 0.3, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5);
                if (i % 17 == 5) c.AppendVertex(c[c.VertexCount - 1]);        // a zero-length segment
            }
            c.Closed = closed;
            return c;
        }

        static IEnumerable<Vector3d> Queries(Random rnd, DCurve3 c, int count)
        {
            AxisAlignedBox3d b = c.GetBoundingBox();
            for (int k = 0; k < count; ++k) {
                int i = rnd.Next(c.VertexCount);
                switch (k % 4) {
                    case 0: yield return c[i]; break;                                                     // on a vertex
                    case 1: yield return Vector3d.Lerp(c[i], c[(i + 1) % c.VertexCount], rnd.NextDouble()); break;   // on a segment
                    case 2: yield return c[i] + 0.01 * b.DiagonalLength * new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5); break;
                    default: yield return b.Center + 2 * b.DiagonalLength * new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5); break;
                }
            }
        }

        static void AssertSameBits(Vector3d expected, Vector3d actual, string what)
        {
            Assert.True(BitConverter.DoubleToInt64Bits(expected.x) == BitConverter.DoubleToInt64Bits(actual.x)
                && BitConverter.DoubleToInt64Bits(expected.y) == BitConverter.DoubleToInt64Bits(actual.y)
                && BitConverter.DoubleToInt64Bits(expected.z) == BitConverter.DoubleToInt64Bits(actual.z),
                $"{what}: {actual} instead of the scan's {expected}");
        }

        /// <summary> on random open and closed polylines (with zero-length segments), the index returns the scan's point bit for bit </summary>
        [Fact]
        public void Project_EqualsTheScan_BitForBit()
        {
            var rnd = new Random(1796);
            foreach (int n in new[] { 32, 33, 40, 100, 1000, 5000 })
                foreach (bool closed in new[] { false, true }) {
                    DCurve3 c = RandomCurve(rnd, n, closed, 1.0);
                    var scan = new DCurveProjectionTarget(c);
                    var indexed = new DCurveProjectionTarget(c, true);
                    Assert.NotNull(indexed.Index);
                    foreach (Vector3d p in Queries(rnd, c, 400))
                        AssertSameBits(scan.Project(p), indexed.Project(p), $"n {n} closed {closed} p {p}");
                }
        }

        /// <summary>
        /// exact ties go to the lowest segment, as in the scan: a zigzag whose segments are mirrored pairs about x = 0, queried
        /// on x = 0, has two nearest points at the same distance, and only the lowest segment's is the scan's
        /// </summary>
        [Fact]
        public void Project_Ties_LowestSegment()
        {
            var c = new DCurve3();
            for (int i = 0; i < 40; ++i) c.AppendVertex(new Vector3d(1 + (i % 2), i, 0));
            for (int i = 39; i >= 0; --i) c.AppendVertex(new Vector3d(-1 - (i % 2), i, 0));     // the mirror, in reverse order
            c.Closed = false;
            var scan = new DCurveProjectionTarget(c);
            var indexed = new DCurveProjectionTarget(c, true);
            int ties = 0;
            for (int k = 0; k < 31; ++k) {       // (below y = 31: the segment joining the halves at y = 39 is farther)
                var p = new Vector3d(0, k + 0.25, 0.5);
                Vector3d s = scan.Project(p);
                Assert.True(s.x > 0, "precondition: the scan keeps the first (x > 0) of the two tied points");
                ties++;
                AssertSameBits(s, indexed.Project(p), $"tie at {p}");
            }
            Assert.Equal(31, ties);
        }

        /// <summary> the closing segment of a closed curve (last vertex to the first) is searched </summary>
        [Fact]
        public void Project_ClosedCurve_ClosingSegment()
        {
            var c = new DCurve3();
            for (int i = 0; i < 64; ++i) c.AppendVertex(new Vector3d(i, 0, 0));
            c.AppendVertex(new Vector3d(63, 10, 0));
            c.Closed = true;                 // closing segment (63, 10) -> (0, 0)
            var indexed = new DCurveProjectionTarget(c, true);
            var p = new Vector3d(31.5, 5.5, 0);
            AssertSameBits(new DCurveProjectionTarget(c).Project(p), indexed.Project(p), "closing segment");
            Assert.True(indexed.Project(p).y > 0, "precondition: the nearest point is on the closing segment");
        }

        /// <summary> the search is sublinear: on a closed polyline of 20000 segments a query evaluates a few dozen </summary>
        [Fact]
        public void Project_EvaluatesFewSegments()
        {
            var c = new DCurve3();
            int n = 20000;
            for (int i = 0; i < n; ++i) { double t = 2 * Math.PI * i / n; c.AppendVertex(new Vector3d(Math.Cos(t), Math.Sin(t), 0.1 * Math.Sin(7 * t))); }
            c.Closed = true;
            var indexed = new DCurveProjectionTarget(c, true);
            var rnd = new Random(3);
            int worst = 0;
            foreach (Vector3d p in Queries(rnd, c, 400).Where((q, k) => k % 4 != 3)) {      // near the curve (the remesher's case)
                indexed.Index.Project(p, out int evaluated);
                worst = Math.Max(worst, evaluated);
            }
            Assert.True(worst <= 200, $"{worst} of {n} segments evaluated");
        }

        /// <summary>
        /// a curve changed after the index was built is scanned again, each change on its own fresh target: a vertex edit
        /// (Timestamp), Closed alone (its setter does not bump Timestamp), an appended vertex, and another curve with the same
        /// Timestamp, vertex count and Closed (only the reference differs)
        /// </summary>
        [Fact]
        public void Project_CurveChanged_ScansAgain()
        {
            DCurve3 fresh(int seed) => RandomCurve(new Random(seed), 200, true, 1.0);
            {
                DCurve3 c = fresh(5);
                var indexed = new DCurveProjectionTarget(c, true);
                var p = c[100] + new Vector3d(0.01, 0.02, 0.03);
                c[100] = c[100] + new Vector3d(5, 5, 5);
                AssertSameBits(new DCurveProjectionTarget(c).Project(p), indexed.Project(p), "after SetVertex");
            }
            {
                DCurve3 c = fresh(5);
                var indexed = new DCurveProjectionTarget(c, true);
                int stamp = c.Timestamp;
                c.Closed = false;
                Assert.Equal(stamp, c.Timestamp);       // (precondition: only the Closed check can see this change)
                var q = Vector3d.Lerp(c[c.VertexCount - 1], c[0], 0.5);
                Vector3d scan = new DCurveProjectionTarget(c).Project(q);
                Assert.NotEqual(q, scan);                // (precondition: the closing segment is gone)
                AssertSameBits(scan, indexed.Project(q), "after Closed = false");
            }
            {
                DCurve3 c = fresh(5);
                var indexed = new DCurveProjectionTarget(c, true);
                c.AppendVertex(new Vector3d(50, 50, 50));
                AssertSameBits(new DCurveProjectionTarget(c).Project(new Vector3d(49, 49, 49)), indexed.Project(new Vector3d(49, 49, 49)), "after AppendVertex");
            }
            {
                DCurve3 c = fresh(5), other = fresh(6);
                var indexed = new DCurveProjectionTarget(c, true);
                Assert.Equal(c.Timestamp, other.Timestamp);
                Assert.Equal(c.VertexCount, other.VertexCount);
                indexed.Curve = other;
                var p = other[50] + new Vector3d(0.01, 0, 0);
                AssertSameBits(new DCurveProjectionTarget(other).Project(p), indexed.Project(p), "another curve");
            }
        }

        /// <summary>
        /// non-finite and huge values give the scan's answer: NaN and infinite queries, a curve with a NaN or an infinite vertex,
        /// and coordinates near 1e160, where the squared distances overflow
        /// </summary>
        [Fact]
        public void Project_NonFiniteAndHuge_EqualsTheScan()
        {
            var rnd = new Random(13);
            var queries = new List<Vector3d> {
                new Vector3d(double.NaN, 0, 0), new Vector3d(double.PositiveInfinity, 1, 2),
                new Vector3d(double.NegativeInfinity, double.NaN, 0), new Vector3d(0.5, 0.5, 0.5), new Vector3d(3, -2, 1) };
            var curves = new List<DCurve3>();
            DCurve3 nanVertex = RandomCurve(rnd, 100, true, 1.0); nanVertex[40] = new Vector3d(double.NaN, 0, 0); curves.Add(nanVertex);
            DCurve3 infVertex = RandomCurve(rnd, 100, false, 1.0); infVertex[60] = new Vector3d(0, double.PositiveInfinity, 0); curves.Add(infVertex);
            curves.Add(RandomCurve(rnd, 100, true, 1e160));
            foreach (DCurve3 c in curves) {
                var scan = new DCurveProjectionTarget(c);
                var indexed = new DCurveProjectionTarget(c, true);
                Assert.NotNull(indexed.Index);
                var qs = new List<Vector3d>(queries) { c[10], 1e160 * new Vector3d(0.3, -0.2, 0.1), Vector3d.Lerp(c[20], c[21], 0.4) };
                foreach (Vector3d q in qs)
                    AssertSameBits(scan.Project(q), indexed.Project(q), $"curve {curves.IndexOf(c)} query {q}");
            }
        }

        /// <summary> below 32 segments and through the public constructor there is no index (the scan) </summary>
        [Fact]
        public void Index_OnlyLibraryTargetsOf32SegmentsOrMore()
        {
            DCurve3 line(int vertices, bool closed)
            {
                var c = new DCurve3();
                for (int i = 0; i < vertices; ++i) c.AppendVertex(new Vector3d(i, i * i % 7, 0));
                c.Closed = closed;
                return c;
            }
            Assert.Null(new DCurveProjectionTarget(line(32, false), true).Index);        // 31 segments
            Assert.NotNull(new DCurveProjectionTarget(line(33, false), true).Index);     // 32
            Assert.NotNull(new DCurveProjectionTarget(line(32, true), true).Index);      // 32 (closed)
            Assert.Null(new DCurveProjectionTarget(line(1000, true)).Index);             // the public constructor: the scan
        }

        /// <summary>
        /// invariance over Similarity.All(): in every frame the index returns the scan's point on the transformed curve bit for
        /// bit (the scan's answer is the reference there), and at the 2^k scales the scaled answer of the identity frame
        /// </summary>
        [Fact]
        public void Invariance_EqualsTheScanInEveryFrame()
        {
            var rnd = new Random(11);
            DCurve3 c0 = RandomCurve(rnd, 300, true, 1.0);
            Vector3d[] qs = Queries(rnd, c0, 200).ToArray();
            var base0 = new DCurveProjectionTarget(c0, true);
            Vector3d[] r0 = qs.Select(q => base0.Project(q)).ToArray();
            foreach (Similarity s in Similarity.All()) {
                var c = new DCurve3(c0.Vertices.Select(s.Apply), true);
                var scan = new DCurveProjectionTarget(c);
                var indexed = new DCurveProjectionTarget(c, true);
                for (int k = 0; k < qs.Length; ++k) {
                    Vector3d q = s.Apply(qs[k]);
                    Vector3d r = indexed.Project(q);
                    AssertSameBits(scan.Project(q), r, $"{s} query {k}");
                    if (s.IsExact)
                        AssertSameBits(s.Apply(r0[k]), r, $"{s} query {k} against the identity frame");
                }
            }
        }

        // a cylinder of seg slices whose caps are zigzag strips: long thin triangles across the disks (as CAD STL exports),
        // two crease loops of seg segments
        internal static DMesh3 StripCylinder(int seg)
        {
            var m = new DMesh3();
            int[] lo = new int[seg], hi = new int[seg];
            for (int i = 0; i < seg; ++i) {
                double t = 2 * Math.PI * i / seg;
                lo[i] = m.AppendVertex(new Vector3d(Math.Cos(t), Math.Sin(t), 0));
                hi[i] = m.AppendVertex(new Vector3d(Math.Cos(t), Math.Sin(t), 2));
            }
            for (int i = 0; i < seg; ++i) {
                int j = (i + 1) % seg;
                m.AppendTriangle(lo[i], lo[j], hi[j]); m.AppendTriangle(lo[i], hi[j], hi[i]);
            }
            int a = 0, b = seg - 1; bool turn = true;
            while (b - a > 1) {
                if (turn) { m.AppendTriangle(lo[a], lo[b], lo[a + 1]); m.AppendTriangle(hi[a], hi[a + 1], hi[b]); a++; }
                else { m.AppendTriangle(lo[b], lo[b - 1], lo[a]); m.AppendTriangle(hi[b], hi[a], hi[b - 1]); b--; }
                turn = !turn;
            }
            return m;
        }

        // replaces every projection target of the constraints (vertices and edges) by map(target), one replacement per target
        static void Retarget(Remesher r, Func<IProjectionTarget, IProjectionTarget> map)
        {
            var done = new Dictionary<IProjectionTarget, IProjectionTarget>();
            IProjectionTarget get(IProjectionTarget t)
            {
                if (t == null) return null;
                if (!done.TryGetValue(t, out var u)) done[t] = u = map(t);
                return u;
            }
            foreach (int v in r.Mesh.VertexIndices())
                if (r.Constraints.HasVertexConstraint(v)) {
                    var vc = r.Constraints.GetVertexConstraint(v); vc.Target = get(vc.Target); r.Constraints.SetOrUpdateVertexConstraint(v, vc);
                }
            foreach (int e in r.Mesh.EdgeIndices())
                if (r.Constraints.HasEdgeConstraint(e)) {
                    var ec = r.Constraints.GetEdgeConstraint(e); ec.Target = get(ec.Target); r.Constraints.SetOrUpdateEdgeConstraint(e, ec);
                }
        }

        static DMesh3 Remesh(DMesh3 input, double target, int passes, Func<IProjectionTarget, IProjectionTarget> map = null, bool parallel = true)
        {
            return Remesh(input, target, passes, map, parallel, out _);
        }

        // indexedTargets: the crease targets with an index after PreserveBoundaryAndFeatures (before map)
        static DMesh3 Remesh(DMesh3 input, double target, int passes, Func<IProjectionTarget, IProjectionTarget> map, bool parallel, out int indexedTargets)
        {
            DMesh3 m = new DMesh3(input);
            var r = new Remesher(m) { SmoothSpeedT = 0.5, MinTriangleQuality = 0.2, EnableParallelProjection = parallel, EnableParallelSmooth = parallel };
            r.SetProjectionTarget(MeshProjectionTarget.Auto(input));
            MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 30);
            var indexed = new HashSet<IProjectionTarget>();
            foreach (int v in m.VertexIndices())
                if (r.Constraints.HasVertexConstraint(v) && r.Constraints.GetVertexConstraint(v).Target is DCurveProjectionTarget c && c.Index != null)
                    indexed.Add(c);
            indexedTargets = indexed.Count;
            if (map != null)
                Retarget(r, map);
            r.SetTargetEdgeLength(target);
            for (int k = 0; k < passes; ++k) r.BasicRemeshPass();
            return m;
        }

        // the scan: a public-constructor target on the same curve
        static IProjectionTarget AsScan(IProjectionTarget t) => t is DCurveProjectionTarget c ? new DCurveProjectionTarget(c.Curve) : t;

        /// <summary>
        /// a remesh through PreserveBoundaryAndFeatures (indexed crease loops) equals the same remesh with every crease target
        /// replaced by the scan, bit for bit, in parallel and serial: a 64-slice capped cylinder and a sliver cylinder (one row per input
        /// and mode: the eight remeshes in one test took 7.0 s alone, #1928)
        /// </summary>
        [Theory]
        [InlineData("cylinder", true)]
        [InlineData("cylinder", false)]
        public void Remesh_EqualsTheScan_BitForBit(string name, bool parallel) => RemeshEqualsTheScan(name, parallel);

        // Slow: the 400-strip sliver cylinder, whose remesh with the scan as every crease target takes 2.7 s (parallel) and 4.5 s (serial) alone
        [Trait("Category", "Slow")]
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Remesh_EqualsTheScan_BitForBit_Strip(bool parallel) => RemeshEqualsTheScan("strip", parallel);

        static void RemeshEqualsTheScan(string name, bool parallel)
        {
            DMesh3 input = name == "cylinder"
                ? new CappedCylinderGenerator() { BaseRadius = 0.5f, TopRadius = 0.5f, Height = 1, Slices = 64, NoSharedVertices = false }.Generate().MakeDMesh()
                : StripCylinder(400);
            double target = name == "cylinder" ? 0.03 : 0.05;
            DMesh3 a = Remesh(input, target, 6, null, parallel, out int indexedTargets), b = Remesh(input, target, 6, AsScan, parallel);
            Assert.True(indexedTargets >= 2, $"precondition: {indexedTargets} indexed crease targets (both rims)");
            Assert.Equal("", Invariance.Difference(a, b));
            Assert.True(a.CheckValidity(false, FailMode.ReturnOnly));
            Assert.True(a.IsClosed());
        }

        // the vertices (bits) and triangles in id order, hashed (as RemesherBandTests)
        static string Fingerprint(DMesh3 m)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create()) {
                var bytes = new List<byte>();
                foreach (int v in m.VertexIndices()) {
                    Vector3d p = m.GetVertex(v);
                    bytes.AddRange(BitConverter.GetBytes(v));
                    bytes.AddRange(BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(p.x)));
                    bytes.AddRange(BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(p.y)));
                    bytes.AddRange(BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(p.z)));
                }
                foreach (int t in m.TriangleIndices()) {
                    Index3i tv = m.GetTriangle(t);
                    bytes.AddRange(BitConverter.GetBytes(t)); bytes.AddRange(BitConverter.GetBytes(tv.a));
                    bytes.AddRange(BitConverter.GetBytes(tv.b)); bytes.AddRange(BitConverter.GetBytes(tv.c));
                }
                return BitConverter.ToString(sha.ComputeHash(bytes.ToArray())).Replace("-", "").Substring(0, 16);
            }
        }

        /// <summary>
        /// pinned fingerprints of the two remeshes above, taken on master before the index (the scan): unchanged. Linux x64
        /// only, where they were taken (Math.Cos / Sin / Acos of the inputs and the feature detection differ between C
        /// runtimes); Remesh_EqualsTheScan_BitForBit checks every platform
        /// </summary>
        [Fact]
        public void Remesh_Fingerprints_AsBeforeTheIndex()
        {
            if (!(RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && RuntimeInformation.ProcessArchitecture == Architecture.X64))
                return;
            DMesh3 cyl = new CappedCylinderGenerator() { BaseRadius = 0.5f, TopRadius = 0.5f, Height = 1, Slices = 64, NoSharedVertices = false }.Generate().MakeDMesh();
            Assert.Equal("0CBC6EEB45D2FE43", Fingerprint(Remesh(cyl, 0.03, 6)));
            Assert.Equal("C19398A7DB596F4E", Fingerprint(Remesh(StripCylinder(400), 0.05, 6)));
        }

        /// <summary>
        /// the remesh's crease projections are linear in the loop length: on sliver cylinders of 1000 and 4000 slices (crease
        /// loops of that many segments) the segments evaluated per projection stay below 100 on average, so 4x the input costs
        /// about 4x the evaluations (the scan evaluates the whole loop each time: about 16x)
        /// </summary>
        [Fact]
        public void Remesh_SegmentEvaluations_Linear()
        {
            long[] evals = new long[2], calls = new long[2];
            int[] sizes = { 1000, 4000 };
            for (int k = 0; k < 2; ++k) {
                int kk = k;
                DMesh3 input = StripCylinder(sizes[k]);
                IProjectionTarget counting(IProjectionTarget t) =>
                    t is DCurveProjectionTarget c && c.Index != null ? new Counting(c, n => { evals[kk] += n; calls[kk]++; }) : t;
                Remesh(input, 0.05, 3, counting, parallel: false);
            }
            Assert.True(calls[0] > 1000 && calls[1] > 4 * calls[0] / 2, $"precondition: projections {calls[0]} / {calls[1]}");
            for (int k = 0; k < 2; ++k)
                Assert.True(evals[k] < 100 * calls[k], $"{evals[k]} segments for {calls[k]} projections at {sizes[k]} slices");
            Assert.True((double)evals[1] / evals[0] < 8, $"evaluations {evals[0]} -> {evals[1]} for 4x the loop length");
        }

        // a target that projects through the index and reports the segments evaluated (serial use)
        sealed class Counting : IProjectionTarget
        {
            readonly DCurveProjectionTarget inner; readonly Action<int> report;
            public Counting(DCurveProjectionTarget inner, Action<int> report) { this.inner = inner; this.report = report; }
            public Vector3d Project(Vector3d p, int identifier = -1)
            {
                Vector3d r = inner.Index.Project(p, out int n);
                report(n);
                return r;
            }
        }
    }
}
