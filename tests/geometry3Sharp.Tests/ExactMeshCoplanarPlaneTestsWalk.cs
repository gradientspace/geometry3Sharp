using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage 5 (4B-1) Commit 2a (docs/design/COPLANAR_REGION_CLIPPING.md, 10.4 "Commit 2a addendum"): the boundary tree and the
    /// closed-set walks of a segment, a point and a line through a certified (m, Pi), checked against an independent brute-force
    /// oracle (rational arithmetic over every triangle; it shares no predicate with the implementation).
    /// </summary>
    public class ExactMeshCoplanarPlaneTestsWalk
    {
        // ---- exact rational oracle ----

        readonly struct Rat : IComparable<Rat>
        {
            public readonly BigInteger N, D;
            public Rat(BigInteger n, BigInteger d)
            {
                if (d.Sign < 0) { n = -n; d = -d; }
                BigInteger g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(n), d);
                if (g > BigInteger.One) { n /= g; d /= g; }
                N = n; D = d;
            }
            public static Rat Of(long v) => new Rat(v, 1);
            public int Sign => N.Sign;
            public static Rat operator +(Rat a, Rat b) => new Rat(a.N * b.D + b.N * a.D, a.D * b.D);
            public static Rat operator -(Rat a, Rat b) => new Rat(a.N * b.D - b.N * a.D, a.D * b.D);
            public static Rat operator *(Rat a, Rat b) => new Rat(a.N * b.N, a.D * b.D);
            public static Rat operator /(Rat a, Rat b) => new Rat(a.N * b.D, a.D * b.N);
            public static Rat operator -(Rat a) => new Rat(-a.N, a.D);
            public int CompareTo(Rat o) => (N * o.D).CompareTo(o.N * D);
        }

        readonly struct P2
        {
            public readonly Rat U, V;
            public P2(Rat u, Rat v) { U = u; V = v; }
            public static P2 operator -(P2 a, P2 b) => new P2(a.U - b.U, a.V - b.V);
            public bool Same(P2 o) => U.CompareTo(o.U) == 0 && V.CompareTo(o.V) == 0;
            public static Rat Cross(P2 a, P2 b) => a.U * b.V - a.V * b.U;
        }

        static P2 Pos(ExactMeshArrangement arr, CoplanarPlaneRef pr, int id)
        {
            ExactPoint3 e = arr.Exact(id);
            BigInteger[] c = { e.X, e.Y, e.Z };
            return new P2(new Rat(c[pr.CoordI], e.W), new Rat(c[pr.CoordJ], e.W));
        }

        sealed class Expect
        {
            public SortedSet<int> Visited = new SortedSet<int>();
            public SortedSet<int> Vertices = new SortedSet<int>();
        }

        // Brute force: every triangle clipped against S = {A + t D}; t in [0, 1] (segment, point: D = 0) or all of R (line).
        static Expect Oracle(ExactMeshArrangement arr, CoplanarPlaneRef pr, IReadOnlyList<int> tris, bool line, int a, int b)
        {
            P2 A = Pos(arr, pr, a), B = Pos(arr, pr, b);
            P2 D = B - A;
            bool point = !line && D.U.Sign == 0 && D.V.Sign == 0;
            var ex = new Expect();
            foreach (int t in tris) {
                Index3i c = arr.Triangles[t].Corners;
                P2[] q = { Pos(arr, pr, c.a), Pos(arr, pr, c.b), Pos(arr, pr, c.c) };
                int sigma = P2.Cross(q[1] - q[0], q[2] - q[0]).Sign;
                Rat? lo = line ? (Rat?)null : Rat.Of(0), hi = line ? (Rat?)null : (point ? Rat.Of(0) : Rat.Of(1));
                bool empty = false;
                for (int i = 0; i < 3 && !empty; ++i) {
                    P2 e = q[(i + 1) % 3] - q[i];
                    Rat alpha = P2.Cross(e, A - q[i]) * Rat.Of(sigma), beta = P2.Cross(e, D) * Rat.Of(sigma);
                    if (beta.Sign == 0) {
                        if (alpha.Sign < 0) empty = true;
                    } else {
                        Rat bound = -(alpha / beta);
                        if (beta.Sign > 0) { if (lo == null || lo.Value.CompareTo(bound) < 0) lo = bound; }
                        else { if (hi == null || hi.Value.CompareTo(bound) > 0) hi = bound; }
                    }
                }
                if (empty || (lo != null && hi != null && lo.Value.CompareTo(hi.Value) > 0))
                    continue;
                bool cornerOnly = false;
                if (lo != null && hi != null && lo.Value.CompareTo(hi.Value) == 0) {
                    P2 x = new P2(A.U + lo.Value * D.U, A.V + lo.Value * D.V);
                    cornerOnly = q[0].Same(x) || q[1].Same(x) || q[2].Same(x);
                }
                if (!cornerOnly)
                    ex.Visited.Add(t);
            }
            var seen = new HashSet<int>();
            foreach (int t in tris) {
                Index3i c = arr.Triangles[t].Corners;
                for (int k = 0; k < 3; ++k) {
                    if (!seen.Add(c[k])) continue;
                    P2 x = Pos(arr, pr, c[k]);
                    P2 d = x - A;
                    if (point) { if (x.Same(A)) ex.Vertices.Add(c[k]); continue; }
                    if (P2.Cross(D, d).Sign != 0) continue;
                    if (!line) {
                        Rat tt = (d.U * D.U + d.V * D.V) / (D.U * D.U + D.V * D.V);
                        if (tt.Sign < 0 || tt.CompareTo(Rat.Of(1)) > 0) continue;
                    }
                    ex.Vertices.Add(c[k]);
                }
            }
            return ex;
        }

        // ---- inputs ----

        // cells of an nx x ny grid kept with probability keepPercent (random diagonal per cell): holes, pinch vertices, islands
        static DMesh3 RandomCells(int nx, int ny, int keepPercent, int seed, Func<int, int, Vector3d> frame, bool allCells = false)
        {
            var rng = new Random(seed);
            var m = new DMesh3();
            var vid = new Dictionary<(int, int), int>();
            int V(int i, int j)
            {
                if (!vid.TryGetValue((i, j), out int id))
                    vid[(i, j)] = id = m.AppendVertex(frame(i, j));
                return id;
            }
            for (int j = 0; j < ny; ++j)
                for (int i = 0; i < nx; ++i) {
                    if (!allCells && rng.Next(100) >= keepPercent) continue;
                    int a = V(i, j), b = V(i + 1, j), c = V(i + 1, j + 1), d = V(i, j + 1);
                    if (rng.Next(2) == 0) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }
                    else { m.AppendTriangle(a, b, d); m.AppendTriangle(b, c, d); }
                }
            return m;
        }

        static DMesh3 Fan(int wedges, Func<int, int, Vector3d> frame, int radius = 8)
        {
            // integer ring: the points of the square boundary of [-r, r]^2 in order, so that spokes include axis and diagonal rays
            var ring = new List<(int, int)>();
            for (int i = -radius; i < radius; ++i) ring.Add((i, -radius));
            for (int j = -radius; j < radius; ++j) ring.Add((radius, j));
            for (int i = radius; i > -radius; --i) ring.Add((i, radius));
            for (int j = radius; j > -radius; --j) ring.Add((-radius, j));
            var m = new DMesh3();
            int center = m.AppendVertex(frame(0, 0));
            int n = ring.Count, step = Math.Max(1, n / wedges);
            var pts = new List<int>();
            for (int k = 0; k < n; k += step) pts.Add(m.AppendVertex(frame(ring[k].Item1, ring[k].Item2)));
            for (int k = 0; k < pts.Count; ++k) m.AppendTriangle(center, pts[k], pts[(k + 1) % pts.Count]);
            return m;
        }

        static readonly Func<int, int, Vector3d>[] Frames = {
            (u, v) => new Vector3d(u, v, 0),
            (u, v) => new Vector3d(7, u, v),                     // plane x = 7 (projection axis x)
            (u, v) => new Vector3d(u, v, u + 2 * v),             // tilted plane z = x + 2y
            (u, v) => new Vector3d(v, 3, -u),                    // plane y = 3, handedness flipped
        };

        sealed class Fixture
        {
            public ExactMeshArrangement Arr;
            public CoplanarPlaneRef Pr;
            public List<int> Tris;
            public CoplanarEmbeddingResult Emb;
            public CoplanarRegionIndex Index;
            public List<int> Pool;          // probe points: vertices, thirds, midpoints, centroids, reflections (some outside)
            public List<Vector3d> PoolApprox;
            public AxisAlignedBox3d MeshBox;
        }

        static int Combo(ExactMeshArrangement arr, int[] ids, long[] nums, long den)
        {
            BigInteger x = 0, y = 0, z = 0;
            for (int i = 0; i < ids.Length; ++i) {
                ExactPoint3 e = arr.Exact(ids[i]);
                x += nums[i] * e.X; y += nums[i] * e.Y; z += nums[i] * e.Z;
            }
            return arr.AddPoint(ExactPoint3.Create(x, y, z, den));
        }

        static Fixture MakeFixture(DMesh3 mesh, int poolSeed, Func<int, bool> proxied = null, int extraPoints = 40)
        {
            var arr = new ExactMeshArrangement(new List<DMesh3> { mesh }) { SelfIntersections = false };
            arr.Compute();
            var f = new Fixture { Arr = arr };
            f.Tris = new List<int>(arr.MeshTriangles[0]);
            f.Pr = CoplanarPlaneRef.FromTriangle(arr, f.Tris[0]);
            f.Emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, f.Pr, f.Tris);
            Assert.True(f.Emb.IsEmbedded, "fixture must be certified: " + f.Emb.Failure);
            bool[] proxiedMask = null;
            if (proxied != null) {
                proxiedMask = new bool[arr.Triangles.Count];
                for (int t = 0; t < arr.Triangles.Count; ++t)
                    proxiedMask[t] = proxied(t);
            }
            f.Index = CoplanarRegionIndex.TryBuild(arr, f.Emb, proxiedMask);
            Assert.NotNull(f.Index);
            var verts = new List<int>();
            var seen = new HashSet<int>();
            foreach (int t in f.Tris) {
                Index3i c = arr.Triangles[t].Corners;
                for (int k = 0; k < 3; ++k) if (seen.Add(c[k])) verts.Add(c[k]);
            }
            f.Pool = new List<int>(verts);
            f.MeshBox = AxisAlignedBox3d.Empty;
            // (the arrangement works in its own frame: boxes must come from its input triangles, not from the DMesh3 coordinates)
            foreach (int t in f.Tris) {
                ExactMeshArrangement.InputTriangle it = arr.Triangles[t];
                f.MeshBox.Contain(it.V0); f.MeshBox.Contain(it.V1); f.MeshBox.Contain(it.V2);
            }
            var rng = new Random(poolSeed);
            for (int i = 0; i < extraPoints; ++i) {
                int p = verts[rng.Next(verts.Count)], q = verts[rng.Next(verts.Count)], r = verts[rng.Next(verts.Count)];
                switch (rng.Next(5)) {
                    case 0: f.Pool.Add(Combo(arr, new[] { p, q }, new long[] { 1, 1 }, 2)); break;
                    case 1: f.Pool.Add(Combo(arr, new[] { p, q }, new long[] { 2, 1 }, 3)); break;
                    case 2: f.Pool.Add(Combo(arr, new[] { p, q, r }, new long[] { 1, 1, 1 }, 3)); break;
                    case 3: f.Pool.Add(Combo(arr, new[] { p, q }, new long[] { 2, -1 }, 1)); break;     // reflection: often outside
                    default: f.Pool.Add(Combo(arr, new[] { p, q, r }, new long[] { 1, 1, -1 }, 1)); break;   // parallelogram corner
                }
            }
            f.PoolApprox = f.Pool.Select(id => {
                ExactPoint3 e = arr.Exact(id);
                // exact points live on the arrangement's integer grid: input coordinate = (grid + Center) * 2^ScaleExp
                double sc = Math.Pow(2.0, arr.ScaleExp);
                return new Vector3d(((double)e.X / (double)e.W + (double)arr.Center[0]) * sc,
                    ((double)e.Y / (double)e.W + (double)arr.Center[1]) * sc, ((double)e.Z / (double)e.W + (double)arr.Center[2]) * sc);
            }).ToList();
            return f;
        }

        static AxisAlignedBox3d BoxOf(Fixture f, int i, int j)
        {
            var b = AxisAlignedBox3d.Empty;
            b.Contain(f.PoolApprox[i]);
            b.Contain(f.PoolApprox[j]);
            b.Expand(1e-6);
            return b;
        }

        static string Describe(CoplanarWalkResult r)
        {
            return "V[" + string.Join(",", r.Visited) + "] E[" + string.Join(",", r.VertexEvents.Select(e => $"{e.Vertex}:{e.Degree}/{e.DegreeProxied}/{e.Visited}/{e.VisitedProxied}")) + "]";
        }

        static void CheckWalk(Fixture f, bool line, int ia, int ib, Func<int, bool> proxied, string what)
        {
            int a = f.Pool[ia], b = f.Pool[ib];
            if (line && f.Pr.LexCompare(f.Arr, a, b) == 0) return;
            CoplanarWalkResult r = line
                ? f.Index.WalkLine(a, b, f.MeshBox)
                : f.Index.WalkSegment(a, b, BoxOf(f, ia, ib));
            Expect ex = Oracle(f.Arr, f.Pr, f.Tris, line, a, b);
            Assert.True(ex.Visited.SequenceEqual(r.Visited), $"{what}: a={f.PoolApprox[ia]} b={f.PoolApprox[ib]} visited {Describe(r)} expected [{string.Join(",", ex.Visited)}] expected vertices [{string.Join(",", ex.Vertices)}]");
            Assert.True(ex.Vertices.SequenceEqual(r.VertexEvents.Select(e => e.Vertex)), $"{what}: vertex events {Describe(r)} expected [{string.Join(",", ex.Vertices)}]");
            foreach (CoplanarWalkVertexEvent ev in r.VertexEvents) {
                int deg = 0, degP = 0, vis = 0, visP = 0;
                foreach (int t in f.Tris) {
                    Index3i c = f.Arr.Triangles[t].Corners;
                    if (c.a != ev.Vertex && c.b != ev.Vertex && c.c != ev.Vertex) continue;
                    bool px = proxied == null || proxied(t);
                    deg++; if (px) degP++;
                    if (ex.Visited.Contains(t)) { vis++; if (px) visP++; }
                }
                Assert.Equal((deg, degP, vis, visP), (ev.Degree, ev.DegreeProxied, ev.Visited, ev.VisitedProxied));
            }
        }

        // ---- random differential tests against the oracle ----

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void Walks_MatchBruteForceOracle_RandomRegions(int frame)
        {
            Func<int, bool> proxied = t => t % 3 != 0;
            for (int seed = 1; seed <= 6; ++seed) {
                DMesh3 mesh = RandomCells(5, 5, 70, 100 * frame + seed, Frames[frame]);
                if (mesh.TriangleCount == 0) continue;
                Fixture f = MakeFixture(mesh, seed, proxied);
                var rng = new Random(seed * 31 + frame);
                for (int k = 0; k < 120; ++k) {
                    int i = rng.Next(f.Pool.Count), j = rng.Next(f.Pool.Count);
                    CheckWalk(f, false, i, j, proxied, $"frame {frame} seed {seed} segment {i}-{j}");
                    CheckWalk(f, true, i, j, proxied, $"frame {frame} seed {seed} line {i}-{j}");
                }
                for (int k = 0; k < 20; ++k) {
                    int i = rng.Next(f.Pool.Count);
                    CheckWalk(f, false, i, i, proxied, $"frame {frame} seed {seed} point {i}");
                }
            }
        }

        [Fact]
        public void Walks_FullGrid_AxisAndDiagonalLines_MatchOracle()
        {
            // every pair of lattice vertices of a small full grid: horizontal, vertical, diagonal and collinear-with-edge walks,
            // through vertices and along flat/boundary edges
            DMesh3 mesh = RandomCells(4, 4, 100, 5, Frames[2], allCells: true);
            Fixture f = MakeFixture(mesh, 9, null, 0);
            for (int i = 0; i < f.Pool.Count; ++i)
                for (int j = 0; j < f.Pool.Count; ++j) {
                    CheckWalk(f, false, i, j, null, $"grid segment {i}-{j}");
                    if (i < j) CheckWalk(f, true, i, j, null, $"grid line {i}-{j}");
                }
        }

        [Theory]
        [InlineData(16)]
        [InlineData(32)]
        public void Walks_FanApex_ManyTrianglesThroughOneVertex_MatchOracleAndShortcutCounts(int wedges)
        {
            DMesh3 mesh = Fan(wedges, Frames[0]);
            Fixture f = MakeFixture(mesh, 3, null, 30);
            int center = f.Arr.VertexPoints[0][0];
            int apexIdx = f.Pool.IndexOf(center);
            for (int i = 0; i < f.Pool.Count; ++i) {
                CheckWalk(f, false, apexIdx, i, null, $"fan segment apex-{i}");
                CheckWalk(f, true, apexIdx, i, null, $"fan line apex-{i}");
            }
            for (int i = 0; i < f.Pool.Count; ++i)
                for (int j = i + 1; j < f.Pool.Count; ++j)
                    CheckWalk(f, i % 2 == 0, i, j, null, $"fan {i}-{j}");
            // a line through the apex along a spoke: the apex is one event, the shortcut visits only the triangles the line
            // enters (2 for an interior line crossing the apex), never the other wedges
            int spoke = f.Arr.VertexPoints[0][1];
            CoplanarWalkResult r = f.Index.WalkLine(center, spoke, f.MeshBox);
            CoplanarWalkVertexEvent ev = r.VertexEvents.Single(e => e.Vertex == center);
            Assert.Equal(wedges, ev.Degree);
            Assert.True(ev.Visited <= 4, "visited at the apex: " + ev.Visited);
            Assert.True(ev.Degree - ev.Visited >= wedges - 4);
        }

        [Fact]
        public void Walks_RegionWithHoleAndIsland_PiecesAndGrazes_MatchOracle()
        {
            // square ring with a hole and an island inside it: lines/segments through the hole leave and re-enter the region
            var m = new DMesh3();
            int AddV(int x, int y) => m.AppendVertex(new Vector3d(x, y, 0));
            void Quad(int a, int b, int c, int d) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }
            int o0 = AddV(0, 0), o1 = AddV(8, 0), o2 = AddV(8, 8), o3 = AddV(0, 8);
            int h0 = AddV(2, 2), h1 = AddV(6, 2), h2 = AddV(6, 6), h3 = AddV(2, 6);
            Quad(o0, o1, h1, h0); Quad(o1, o2, h2, h1); Quad(o2, o3, h3, h2); Quad(o3, o0, h0, h3);
            int i0 = AddV(3, 3), i1 = AddV(5, 3), i2 = AddV(5, 5), i3 = AddV(3, 5);
            Quad(i0, i1, i2, i3);
            Fixture f = MakeFixture(m, 11, null, 60);
            for (int i = 0; i < f.Pool.Count; ++i)
                for (int j = i; j < f.Pool.Count; j += 3) {
                    CheckWalk(f, false, i, j, null, $"hole segment {i}-{j}");
                    CheckWalk(f, true, i, j, null, $"hole line {i}-{j}");
                }
        }

        [Fact]
        public void Walks_PinchVertex_GrazeThroughCornerOnlyIsVertexEventWithoutVisit()
        {
            // two squares that meet only in one vertex (0,0)-(1,1) / (1,1)-(2,2): a line through the pinch vertex along the
            // anti-diagonal touches both only at the corner
            var m = new DMesh3();
            int AddV(int x, int y) => m.AppendVertex(new Vector3d(x, y, 0));
            int a0 = AddV(0, 0), a1 = AddV(1, 0), a2 = AddV(1, 1), a3 = AddV(0, 1);
            m.AppendTriangle(a0, a1, a2); m.AppendTriangle(a0, a2, a3);
            int b1 = AddV(2, 1), b2 = AddV(2, 2), b3 = AddV(1, 2);
            m.AppendTriangle(a2, b1, b2); m.AppendTriangle(a2, b2, b3);
            Fixture f = MakeFixture(m, 1, null, 0);
            int[] vp = f.Arr.VertexPoints[0];
            int p0 = vp[a2];
            // anti-diagonal through (1,1): (0,2) = a3 + b3 - a2 and (2,0) = a1 + b1 - a2
            int up = Combo(f.Arr, new[] { vp[a3], vp[b3], p0 }, new long[] { 1, 1, -1 }, 1);
            int down = Combo(f.Arr, new[] { vp[a1], vp[b1], p0 }, new long[] { 1, 1, -1 }, 1);
            CoplanarWalkResult r = f.Index.WalkLine(up, down, f.MeshBox);
            Expect ex = Oracle(f.Arr, f.Pr, f.Tris, true, up, down);
            Assert.True(ex.Visited.SequenceEqual(r.Visited));
            CoplanarWalkVertexEvent ev = r.VertexEvents.Single(e => e.Vertex == p0);
            Assert.Equal(4, ev.Degree);
            Assert.Equal(ev.Visited, r.Visited.Count(t => { Index3i c = f.Arr.Triangles[t].Corners; return c.a == p0 || c.b == p0 || c.c == p0; }));
            Assert.True(ev.Visited < ev.Degree, "the corner-only triangles must not be visited");
        }

        // ---- boundary tree ----

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public void BoundaryTree_QueryMatchesBruteForce_AndIsDeterministic(int frame)
        {
            DMesh3 mesh = RandomCells(9, 9, 65, 700 + frame, Frames[frame]);
            Fixture f = MakeFixture(mesh, 4, null, 0);
            CoplanarBoundaryTree t1 = CoplanarBoundaryTree.Build(f.Arr, f.Emb), t2 = CoplanarBoundaryTree.Build(f.Arr, f.Emb);
            Assert.Equal(f.Emb.BoundaryEdgeIndices.Count, t1.BoundaryEdgeCount);
            Assert.Equal(t1.NodeCount, t2.NodeCount);
            Assert.True(t1.NodeCount > 1, "a tree with several nodes is exercised");
            var boxes = new Dictionary<int, AxisAlignedBox3d>();
            foreach (int e in f.Emb.BoundaryEdgeIndices) {
                CoplanarEdge ce = f.Emb.Edges[e];
                var tri = f.Arr.Triangles[ce.AboveTri >= 0 ? ce.AboveTri : ce.BelowTri];
                Vector3d P(int id) => tri.Corners.a == id ? tri.V0 : tri.Corners.b == id ? tri.V1 : tri.V2;
                var b = new AxisAlignedBox3d(P(ce.P));
                b.Contain(P(ce.Q));
                boxes[e] = b;
            }
            var rng = new Random(5);
            for (int k = 0; k < 200; ++k) {
                var q = AxisAlignedBox3d.Empty;
                Vector3d c = f.MeshBox.Min + new Vector3d(rng.NextDouble(), rng.NextDouble(), rng.NextDouble()) * (f.MeshBox.Max - f.MeshBox.Min);
                q.Contain(c);
                q.Contain(c + new Vector3d(rng.NextDouble(), rng.NextDouble(), rng.NextDouble()) * 3);
                var expected = boxes.Where(kv => kv.Value.Intersects(q) || Touches(kv.Value, q)).Select(kv => kv.Key).OrderBy(x => x).ToList();
                var hits = new List<int>();
                t1.Query(q, hits);
                var hits2 = new List<int>();
                t2.Query(q, hits2);
                Assert.Equal(expected, hits);
                Assert.Equal(hits, hits2);
            }
        }

        static bool Touches(AxisAlignedBox3d a, AxisAlignedBox3d b)
        {
            return a.Min.x <= b.Max.x && b.Min.x <= a.Max.x && a.Min.y <= b.Max.y && b.Min.y <= a.Max.y && a.Min.z <= b.Max.z && b.Min.z <= a.Max.z;
        }

        [Fact]
        public void BoundaryTree_QueryAppendsAfterExistingEntries_AndEmptyRegionHasNoNodes()
        {
            Fixture f = MakeFixture(RandomCells(3, 3, 100, 1, Frames[0], allCells: true), 1, null, 0);
            var hits = new List<int> { -7 };
            f.Index.BoundaryTree.Query(f.MeshBox, hits);
            Assert.Equal(-7, hits[0]);
            Assert.Equal(f.Emb.BoundaryEdgeIndices.OrderBy(x => x).ToList(), hits.Skip(1).ToList());

            var arr = new ExactMeshArrangement(new List<DMesh3> { RandomCells(2, 2, 100, 1, Frames[0], allCells: true) }) { SelfIntersections = false };
            arr.Compute();
            CoplanarPlaneRef pr = CoplanarPlaneRef.FromTriangle(arr, 0);
            CoplanarEmbeddingResult empty = ExactMeshCoplanarPlane.CertifyEmbedding(arr, pr, new int[0]);
            CoplanarBoundaryTree none = CoplanarBoundaryTree.Build(arr, empty);
            Assert.Equal(0, none.NodeCount);
            var h2 = new List<int>();
            none.Query(f.MeshBox, h2);
            Assert.Empty(h2);
            CoplanarRegionIndex idx = CoplanarRegionIndex.TryBuild(arr, empty);
            Assert.NotNull(idx);
            CoplanarWalkResult w = idx.WalkLine(arr.VertexPoints[0][0], arr.VertexPoints[0][1], f.MeshBox);
            Assert.Empty(w.Visited);
            Assert.Empty(w.VertexEvents);
        }

        // ---- argument checks ----

        [Fact]
        public void Index_RejectsNonEmbeddedAndDegenerateLine()
        {
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(4, 0, 0)), c = m.AppendVertex(new Vector3d(0, 4, 0));
            int d = m.AppendVertex(new Vector3d(1, 1, 0)), e = m.AppendVertex(new Vector3d(5, 1, 0)), g = m.AppendVertex(new Vector3d(1, 5, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(d, e, g);   // overlapping triangles: not embedded
            var arr = new ExactMeshArrangement(new List<DMesh3> { m }) { SelfIntersections = false };
            arr.Compute();
            CoplanarPlaneRef pr = CoplanarPlaneRef.FromTriangle(arr, 0);
            CoplanarEmbeddingResult bad = ExactMeshCoplanarPlane.CertifyEmbedding(arr, pr, new List<int>(arr.MeshTriangles[0]));
            Assert.False(bad.IsEmbedded);
            Assert.Throws<ArgumentException>(() => CoplanarRegionIndex.TryBuild(arr, bad));
            Assert.Throws<ArgumentException>(() => CoplanarBoundaryTree.Build(arr, bad));
            Assert.Throws<ArgumentNullException>(() => CoplanarBoundaryTree.Build(null, bad));
            Assert.Throws<ArgumentNullException>(() => CoplanarBoundaryTree.Build(arr, null));
            Assert.Throws<ArgumentNullException>(() => CoplanarRegionIndex.TryBuild(null, bad));
            Assert.Throws<ArgumentNullException>(() => CoplanarRegionIndex.TryBuild(arr, null));

            Fixture f = MakeFixture(RandomCells(2, 2, 100, 1, Frames[0], allCells: true), 1, null, 0);
            Assert.Same(f.Emb, f.Index.Embedding);
            Assert.NotNull(f.Index.TrapMap);
            int p = f.Arr.VertexPoints[0][0];
            Assert.Throws<ArgumentException>(() => f.Index.WalkLine(p, p, f.MeshBox));
            Assert.Throws<ArgumentNullException>(() => f.Index.BoundaryTree.Query(f.MeshBox, null));
            Assert.Null(CoplanarRegionIndex.TryBuild(f.Arr, f.Emb, null, depthCap: 1, maxAttempts: 1));
        }

        [Fact]
        public void Walks_PointAllLocations_AndCollinearBoundaryEndpoints_MatchOracle()
        {
            // 2x2 grid on z=0: tests every TrapLocationKind in walk_point (Outside, Interior, 1-tri boundary Edge,
            // 2-tri interior Edge, Vertex with both proxied == null and proxied != null) plus exact collinear
            // boundary-edge endpoint touches and disjoint collinear segments in classify.
            DMesh3 mesh = RandomCells(2, 2, 100, 3, Frames[0], allCells: true);
            Fixture fAll = MakeFixture(mesh, 1, null, 0);
            Fixture fSub = MakeFixture(mesh, 1, t => t % 2 == 0, 0);

            foreach (var pair in new[] { (fAll, (Func<int, bool>)null), (fSub, (Func<int, bool>)(t => t % 2 == 0)) }) {
                Fixture f = pair.Item1;
                Func<int, bool> px = pair.Item2;
                int AddPt(double x, double y)
                {
                    int id = f.Arr.AddPoint(ExactPoint3.Create(
                        f.Arr.GridValue(x, 0), f.Arr.GridValue(y, 1), f.Arr.GridValue(0, 2), BigInteger.One));
                    f.Pool.Add(id);
                    f.PoolApprox.Add(new Vector3d(x, y, 0));
                    return f.Pool.Count - 1;
                }
                int iOut = AddPt(-1.0, 0.5);      // Outside
                int iInt = AddPt(0.25, 0.75);     // Interior of a triangle
                int iBdEdge = AddPt(0.5, 0.0);    // Open interior of 1-tri boundary edge (0,0)-(1,0)
                int iInEdge = AddPt(1.0, 0.5);    // Open interior of 2-tri interior edge (1,0)-(1,1)
                int iVert = AddPt(1.0, 1.0);      // Interior vertex
                int iBdVert = AddPt(0.0, 0.0);    // Boundary vertex
                foreach (int idx in new[] { iOut, iInt, iBdEdge, iInEdge, iVert, iBdVert })
                    CheckWalk(f, false, idx, idx, px, $"point {idx}");

                // Collinear with bottom boundary y = 0: disjoint left, touch only at (0,0), partial overlap,
                // touch only at (2,0), disjoint right, and reversed endpoints.
                int cNeg2 = AddPt(-2.0, 0.0), cNeg1 = AddPt(-1.0, 0.0), cZero = iBdVert;
                int cHalf = iBdEdge, cTwo = AddPt(2.0, 0.0), cThree = AddPt(3.0, 0.0), cFour = AddPt(4.0, 0.0);
                foreach (var seg in new[] {
                    (cNeg2, cNeg1), (cNeg1, cZero), (cZero, cNeg1),
                    (cNeg1, cHalf), (cHalf, cTwo), (cTwo, cThree), (cThree, cTwo), (cThree, cFour)
                }) {
                    CheckWalk(f, false, seg.Item1, seg.Item2, px, $"collinear seg {seg.Item1}-{seg.Item2}");
                }
            }
        }

        // ---- invariance, determinism, reuse, concurrency ----

        static Vector3d MapCoplanarPoint(Similarity s, double x, double y)
        {
            if (s.Rotation.EpsilonEqual(Matrix3d.Identity, 0))
                return s.Apply(new Vector3d(x, y, 0));
            int expScale = (int)Math.Floor(Math.Log(Math.Max(s.Scale, 1e-30), 2.0));
            double step = Math.Pow(2.0, expScale - 12);
            Vector3d Q(Vector3d p) => new Vector3d(Math.Round(p.x / step) * step, Math.Round(p.y / step) * step, Math.Round(p.z / step) * step);
            Vector3d o = Q(s.Translation), u = Q(s.ApplyDirection(Vector3d.AxisX) * s.Scale), v = Q(s.ApplyDirection(Vector3d.AxisY) * s.Scale);
            return o + x * u + y * v;
        }

        // the walk of a probe set defined combinatorially (vertex combinations) in a mesh frame, as vertex indices (frame independent)
        static List<string> Signatures(DMesh3 mesh, int seed)
        {
            Fixture f = MakeFixture(mesh, seed, t => t % 2 == 0, 24);
            var back = new Dictionary<int, int>();
            for (int v = 0; v < mesh.VertexCount; ++v) back[f.Arr.VertexPoints[0][v]] = v;
            string Vtx(int id) => back.TryGetValue(id, out int v) ? "v" + v : "x";
            var sigs = new List<string>();
            var rng = new Random(seed);
            for (int k = 0; k < 60; ++k) {
                int i = rng.Next(f.Pool.Count), j = rng.Next(f.Pool.Count);
                bool line = k % 2 == 0;
                if (line && f.Pr.LexCompare(f.Arr, f.Pool[i], f.Pool[j]) == 0) continue;
                // (the pool is built from the same random draws in every frame, so entry i is the same combination)
                CoplanarWalkResult r = line ? f.Index.WalkLine(f.Pool[i], f.Pool[j], f.MeshBox) : f.Index.WalkSegment(f.Pool[i], f.Pool[j], BoxOf(f, i, j));
                sigs.Add($"{k}:{line}:[{string.Join(",", r.Visited)}]:[{string.Join(",", r.VertexEvents.Select(e => $"{Vtx(e.Vertex)}/{e.Degree}/{e.DegreeProxied}/{e.Visited}/{e.VisitedProxied}"))}]");
            }
            return sigs;
        }

        [Fact]
        public void Walks_InvariantOverSimilarityAll()
        {
            DMesh3 baseMesh = RandomCells(5, 5, 75, 42, (u, v) => new Vector3d(u, v, 0));
            List<string> baseline = null;
            int n = 0;
            foreach (Similarity s in Similarity.All()) {
                var mesh = new DMesh3();
                for (int v = 0; v < baseMesh.VertexCount; ++v) {
                    Vector3d p = baseMesh.GetVertex(v);
                    mesh.AppendVertex(MapCoplanarPoint(s, p.x, p.y));
                }
                for (int t = 0; t < baseMesh.TriangleCount; ++t) {
                    Index3i c = baseMesh.GetTriangle(t);
                    mesh.AppendTriangle(c.a, c.b, c.c);
                }
                List<string> sigs = Signatures(mesh, 8);
                if (baseline == null) baseline = sigs;
                else Assert.True(baseline.SequenceEqual(sigs), $"frame '{s.Name}' differs from the first frame");
                n++;
            }
            Assert.True(n >= 4, "Similarity.All() frames used: " + n);
        }

        [Fact]
        public void Walks_ReuseRepeatedAndConcurrentWalksGiveIdenticalResults()
        {
            DMesh3 mesh = RandomCells(6, 6, 80, 77, Frames[2]);
            Fixture f = MakeFixture(mesh, 6, t => t % 2 == 0, 30);
            int count = f.Pool.Count;
            var jobs = new List<(int, int, bool)>();
            var rng = new Random(2);
            for (int k = 0; k < 200; ++k) {
                int i = rng.Next(count), j = rng.Next(count);
                bool line = k % 3 == 0;
                if (line && f.Pr.LexCompare(f.Arr, f.Pool[i], f.Pool[j]) == 0) continue;
                jobs.Add((i, j, line));
            }
            string Run((int, int, bool) job)
            {
                CoplanarWalkResult r = job.Item3 ? f.Index.WalkLine(f.Pool[job.Item1], f.Pool[job.Item2], f.MeshBox)
                    : f.Index.WalkSegment(f.Pool[job.Item1], f.Pool[job.Item2], BoxOf(f, job.Item1, job.Item2));
                return Describe(r);
            }
            string[] serial = jobs.Select(Run).ToArray();
            string[] again = jobs.Select(Run).ToArray();
            Assert.Equal(serial, again);                                  // reuse of one index
            var parallel = new string[jobs.Count];
            Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, k => parallel[k] = Run(jobs[k]));
            Assert.Equal(serial, parallel);                               // serial == parallel
            // the index is a pure function of the embedding: a second index gives the same walks
            var mask2 = new bool[f.Arr.Triangles.Count];
            for (int t = 0; t < mask2.Length; ++t) mask2[t] = t % 2 == 0;
            CoplanarRegionIndex other = CoplanarRegionIndex.TryBuild(f.Arr, f.Emb, mask2);
            Assert.Equal(f.Index.BoundaryTree.NodeCount, other.BoundaryTree.NodeCount);
            Assert.Equal(serial[0], Describe(jobs[0].Item3 ? other.WalkLine(f.Pool[jobs[0].Item1], f.Pool[jobs[0].Item2], f.MeshBox)
                : other.WalkSegment(f.Pool[jobs[0].Item1], f.Pool[jobs[0].Item2], BoxOf(f, jobs[0].Item1, jobs[0].Item2))));
        }

        [Fact]
        public void Walks_CountsAreConsistent_ProxiedDefaultsToAll()
        {
            DMesh3 mesh = RandomCells(5, 5, 80, 9, Frames[0]);
            Fixture f = MakeFixture(mesh, 2, null, 20);
            CoplanarWalkResult r = f.Index.WalkLine(f.Pool[0], f.Pool[1], f.MeshBox);
            foreach (CoplanarWalkVertexEvent e in r.VertexEvents) {
                Assert.Equal(e.Degree, e.DegreeProxied);
                Assert.Equal(e.Visited, e.VisitedProxied);
                Assert.True(e.Visited <= e.Degree);
            }
        }

        [Fact]
        public void Walks_ScratchReuse_NeedVertexEventsFalse_AndStampWraparound_MatchWalkSegment()
        {
            DMesh3 mesh = RandomCells(6, 6, 80, 91, Frames[1]);
            Fixture f = MakeFixture(mesh, 7, t => t % 3 != 0, 30);
            var scratch = new CoplanarWalkScratch();
            var rng = new Random(13);
            var pairs = new List<(int i, int j)>();
            for (int k = 0; k < 120; ++k)
                pairs.Add((rng.Next(f.Pool.Count), k % 10 == 0 ? rng.Next(f.Pool.Count) : rng.Next(f.Pool.Count)));
            // Include explicit point walks (i == j) so walk_point is covered for both needVertexEvents modes
            for (int k = 0; k < Math.Min(12, f.Pool.Count); ++k)
                pairs.Add((k, k));

            var expected = new string[pairs.Count];
            for (int k = 0; k < pairs.Count; ++k) {
                var (i, j) = pairs[k];
                AxisAlignedBox3d box = BoxOf(f, i, j);
                CoplanarWalkResult refRes = f.Index.WalkSegment(f.Pool[i], f.Pool[j], box);
                expected[k] = Describe(refRes);

                f.Index.WalkSegmentInto(f.Pool[i], f.Pool[j], box, scratch, needVertexEvents: true);
                Assert.Equal(refRes.Visited, scratch.VisitedList);
                Assert.Equal(refRes.VertexEvents, scratch.Events);

                f.Index.WalkSegmentInto(f.Pool[i], f.Pool[j], box, scratch, needVertexEvents: false);
                Assert.Equal(refRes.Visited, scratch.VisitedList);
                Assert.Empty(scratch.Events);
            }

            // Exercise generation-stamp wraparound at int.MaxValue: run one non-empty walk at stamp 1,
            // then immediately force wraparound to stamp 1 on the same walk so skipping Array.Clear collides.
            int nonEmptyIdx = -1;
            for (int k = 0; k < pairs.Count; ++k) {
                f.Index.WalkSegmentInto(f.Pool[pairs[k].i], f.Pool[pairs[k].j], BoxOf(f, pairs[k].i, pairs[k].j), scratch, needVertexEvents: true);
                if (scratch.VisitedList.Count > 0) { nonEmptyIdx = k; break; }
            }
            Assert.True(nonEmptyIdx >= 0);
            var wrapScratch = new CoplanarWalkScratch();
            var wp = pairs[nonEmptyIdx];
            AxisAlignedBox3d wBox = BoxOf(f, wp.i, wp.j);
            f.Index.WalkSegmentInto(f.Pool[wp.i], f.Pool[wp.j], wBox, wrapScratch, needVertexEvents: true);
            Assert.Equal(1, wrapScratch.Stamp);
            Assert.Equal(expected[nonEmptyIdx], Describe(new CoplanarWalkResult(wrapScratch.VisitedList.ToArray(), wrapScratch.Events.ToArray())));
            wrapScratch.Stamp = int.MaxValue;
            f.Index.WalkSegmentInto(f.Pool[wp.i], f.Pool[wp.j], wBox, wrapScratch, needVertexEvents: true);
            Assert.Equal(1, wrapScratch.Stamp);
            Assert.Equal(expected[nonEmptyIdx], Describe(new CoplanarWalkResult(wrapScratch.VisitedList.ToArray(), wrapScratch.Events.ToArray())));

            scratch.Stamp = int.MaxValue - 2;
            for (int k = 0; k < 8; ++k) {
                var (i, j) = pairs[k];
                AxisAlignedBox3d box = BoxOf(f, i, j);
                f.Index.WalkSegmentInto(f.Pool[i], f.Pool[j], box, scratch, needVertexEvents: true);
                Assert.Equal(expected[k], Describe(new CoplanarWalkResult(scratch.VisitedList.ToArray(), scratch.Events.ToArray())));
            }
            Assert.True(scratch.Stamp > 0 && scratch.Stamp < 100, "stamp wrapped cleanly: " + scratch.Stamp);

            // Concurrent walks with per-thread CoplanarWalkScratch give identical results to serial
            var par = new string[pairs.Count];
            Parallel.For(0, pairs.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                () => new CoplanarWalkScratch(),
                (k, _, localScratch) => {
                    var (i, j) = pairs[k];
                    f.Index.WalkSegmentInto(f.Pool[i], f.Pool[j], BoxOf(f, i, j), localScratch, needVertexEvents: true);
                    par[k] = Describe(new CoplanarWalkResult(localScratch.VisitedList.ToArray(), localScratch.Events.ToArray()));
                    return localScratch;
                },
                _ => { });
            Assert.Equal(expected, par);
        }

        [Fact]
        public void BoundaryTree_QueryIntoEmptyAndNonEmptyHits_Matches()
        {
            DMesh3 mesh = RandomCells(6, 6, 75, 404, Frames[0]);
            Fixture f = MakeFixture(mesh, 3, null, 0);
            CoplanarBoundaryTree bd = f.Index.BoundaryTree;
            var emptyHits = new List<int>();
            bd.Query(f.MeshBox, emptyHits);
            Assert.Equal(f.Emb.BoundaryEdgeIndices.OrderBy(e => e).ToList(), emptyHits);

            var nonEmptyHits = new List<int> { -7, 999999 };
            bd.Query(f.MeshBox, nonEmptyHits);
            Assert.Equal(-7, nonEmptyHits[0]);
            Assert.Equal(999999, nonEmptyHits[1]);
            Assert.Equal(emptyHits, nonEmptyHits.Skip(2).ToList());
        }
    }
}
