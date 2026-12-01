// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;

namespace g3
{
    /// <summary> The outcome of <see cref="PolyhedralGeodesicDistance.Compute"/>. </summary>
    /// <summary> PartiallyReached: the run finished, but a vertex of a source's connected component (reachable over the edges) has no distance
    /// (MaxDistance infinite); the reached values are in Distance, UnreachedVertices counts the rest. Seen on triangles of aspect ratio beyond about 1e5. </summary>
    /// <summary> DegenerateTriangles: a triangle without area, and also edge lengths more than 2^200 apart (the shortest non-zero edge below 2^-200 of the longest: the products of four lengths of the geometry would leave the double range). </summary>
    public enum PolyhedralGeodesicStatus { NotComputed, Ok, NoSource, NonManifoldInput, DegenerateTriangles, WindowLimit, Cancelled, PartiallyReached }

    /// <summary>
    /// The geodesic distance along the surface of a triangle mesh (the shortest path on the piecewise flat surface, the
    /// "polyhedral" distance) from one or more source vertices to every vertex, by window propagation (Mitchell, Mount and
    /// Papadimitriou 1987; Surazhsky et al. 2005) in plain double arithmetic. Meant for meshes of 10^4 to 10^5 vertices.
    /// <para>Accuracy: <b>measured on the tested families, not a certified bound</b> (docs/design/GEODESICS.md 6e, A.7). The
    /// tests enforce |Distance - d| &lt;= 5e-15 d + 5e-16 extent against the closed forms and the certified enclosure of the internal
    /// oracle <c>ExactMeshGeodesicDistance</c> (a distance outside [Lower, Upper] by more than that fails), and Distance never below the
    /// straight 3D distance by more than that. Measured: on 24 runs (12 families of 31 x 31 and 41 x 41 vertices, planes, a terrain, a saddle,
    /// domes, ridges, a valley, an L-shape, two sources) the result lies inside the enclosure, which is up to 2e-8 relative wide on
    /// the terrain, saddle and plane families, so the agreement claimed there is that of the enclosure; the largest deviation from a
    /// closed form or from the straight line was 2.4e-15 relative. The sliver test (a height of 1e-7 to 1e-12 against a length of 1) enforces 1e-8 against the
    /// straight distance. Merged windows (within 1e-12 of the extent, GEODESICS.md A.7) can move a distance by up to twice that: measured 1.8e-13
    /// of the extent below the straight distance on planes translated to 1.5e4 times their size (#1792). For a certified enclosure use the oracle (up to about 10^4 vertices, serial), for a smooth
    /// approximation on any mesh <see cref="gs.MeshGeodesicDistance"/> (the heat method).</para>
    /// <para><b>Limits.</b> (1) Windows per vertex grow with the grid width on meshes with many saddle vertices: on the saddle 0.3 (x^2 - y^2) the final windows are
        /// essentially all needed (each is the minimum of its edge somewhere; GEODESICS.md A.7 note 11), about 0.8 to 0.9 per vertex and grid width (64 at about 78 x 78 vertices, about 120 at 141 x 141,
        /// about 270 at 317 x 317). Such a mesh needs an explicit <see cref="MaxWindows"/> beyond about 78 x 78 vertices; at the default budget of 64 per vertex the run ends with
        /// <see cref="PolyhedralGeodesicStatus.WindowLimit"/> (after about 13 s at 317 x 317). Fine convex meshes grow too: a MarchingCubes sphere of 17 000
        /// vertices (CubeSize 1/30 of the radius) needs about 69 per vertex (71 before #1792). (2) On meshes whose triangles have an aspect ratio beyond about 10^5 (a strip of
        /// height 1e-6 against a length of 1 with several rows) the run ends with <see cref="PolyhedralGeodesicStatus.WindowLimit"/> or, where a vertex stays
        /// unreached, <see cref="PolyhedralGeodesicStatus.PartiallyReached"/> (owner decision 2026-11-19; since #1792 mostly WindowLimit: the windows nearly
        /// parallel to the strip neither merge nor prune); with PartiallyReached the reached values are kept and <see cref="UnreachedVertices"/> counts the
        /// others. (3) Next to slivers (vertices closer than about 1e-5 of the extent, eg the grid-corner slivers of MarchingCubes, #1599) the windows can
        /// grow quickly where the pinned vertices are flat (a flat source ring of 1e-7: over 20 s at 32 x 32, #1825), and the run ends with WindowLimit at
        /// the default budget. Next to slivers a distance can also lie below the straight distance, within the error bound xi of the window that sets it
        /// (measured: 0.4 % at a vertex two 1e-7 edges from the source of a MarchingCubes torus, #1850). Ok guarantees a distance for every vertex of the sources' components when MaxDistance is infinite.</para>
    /// <para><b>Paths.</b> <see cref="TracePath(int)"/> returns the shortest path from the nearest source to a vertex (or, with a barycentric point, to a point in a triangle) as a polyline on the
    /// surface, by backtracing through the unfolded origin images (GEODESICS.md A.8); its length equals the distance of the run to 1e-14 relative on the tested families (measured at most 6.0e-15, growing with the number of triangles crossed).</para>
    /// <para>Memory: a window is a 72-byte struct; a run holds at most about 128 bytes x (MaxWindows + 2 x the largest vertex
    /// valence) plus about 89 bytes per vertex (see the design note; 32 of them are the record of how a vertex's distance arose, for <see cref="TracePath(int)"/>)
    /// plus 80 transient bytes per edge for precomputed side frames that are released before <see cref="Compute"/> returns. Serial (one Compute at a time per instance) and deterministic: every operation is IEEE
    /// double without FMA, and 2^k scalings of the input give the same bits (away from overflow and the subnormal range).</para>
    /// </summary>
    public sealed partial class PolyhedralGeodesicDistance
    {
        /// <summary> The wording of the accuracy claim; the numbers are in the class remarks and are the constants of the tests </summary>
        public const string AccuracyNote = "measured on the tested families, not a certified bound";

        /// <summary> the mesh (read only during Compute) </summary>
        public DMesh3 Mesh { get; private set; }
        /// <summary> no window is created beyond this distance; vertices farther away stay NaN. NaN or negative throws in Compute; 0 computes the sources only </summary>
        public double MaxDistance = double.PositiveInfinity;
        /// <summary> the limit on the windows created; 0 means 64 x the vertex count. Checked between steps, so Windows can end up above it by the windows of one step. Passing it ends Compute with WindowLimit and NaN arrays </summary>
        public long MaxWindows = 0;
        /// <summary> optional, polled between steps; returning true ends Compute with Cancelled and NaN arrays </summary>
        public Func<bool> CancelRequested;
        public PolyhedralGeodesicStatus Status { get; private set; }
        /// <summary> per vertex id: the distance to the nearest source; NaN for unused ids, unreached vertices, and every vertex unless Status is Ok or PartiallyReached </summary>
        public double[] Distance { get; private set; }
        /// <summary> per vertex id: the source that realises Distance (the lowest id at an exact tie), -1 where Distance is NaN </summary>
        public int[] NearestSource { get; private set; }
        /// <summary> the windows created by the last Compute </summary>
        public long Windows { get; private set; }
        /// <summary> with MaxDistance infinite: the vertices of the sources' connected components that got no distance (0 unless Status is PartiallyReached) </summary>
        public int UnreachedVertices { get; private set; }
        /// <summary> merges of windows in the last Compute (diagnostics) </summary>
        internal long Merges { get; private set; }
        /// <summary> vertices classified on the fast double angle-sum path in the last Compute (diagnostics/tests) </summary>
        internal int FastClassifiedCount { get; private set; }

        public PolyhedralGeodesicDistance(DMesh3 mesh) { Mesh = mesh ?? throw new ArgumentNullException(nameof(mesh)); Status = PolyhedralGeodesicStatus.NotComputed; }

        // ------------------------------------------------------------------ data

        // 72 bytes: the sign bit of Side is the "propagated" flag (Side = ~side), a window with B1 <= B0 is dead
        struct Window
        {
            public int Side, Origin;
            public double B0, B1;       // outer interval along the edge from its first vertex
            public double Sx, Sy;       // the unfolded origin in the frame of the edge (a at 0, b at +x), Sy <= 0
            public double Sigma;        // distance of the origin
            public double Xi;           // accumulated distance error
            public double E;            // angular error radius (radians) of the rays of the window; the error of an end on the edge is E x R^2 / h (EP)
            public double P;            // position error bound of (Sx, Sy): the true unfolded origin is within P of it (#1792; Xi is a distance error, which also holds the openings)
        }

        // work lists of Add (it is not re-entrant): no allocation per call
        List<(double l, double r)> segA = new List<(double l, double r)>(), segB = new List<(double l, double r)>(), remM = new List<(double l, double r)>(), minusA = new List<(double l, double r)>(), minusB = new List<(double l, double r)>();

        const int ChunkBits = 16, ChunkSize = 1 << ChunkBits;
        Window[][] wchunks;
        int[][] nchunks;                // next window of the same side list
        int[][] pchunks;                // heap position of a window, -1 if not queued
        int wcount;
        ref Window W(int i) => ref wchunks[i >> ChunkBits][i & (ChunkSize - 1)];

        int[] head;                     // per edge side: first window
        int[] edgeA, edgeB;             // per edge: canonical endpoints ev.a, ev.b
        int[] sideOpp, sideLeftE, sideRightE, sideLeftS, sideRightS;    // per edge side: opposite vertex, child edges & target sides
        double[] sideCx, sideCy;        // per edge side: opposite vertex in the edge's local 2D frame
        // heap (indexed): item >= 0 is a window, item < 0 is the emission event of vertex ~item
        int[] hid = new int[64]; double[] hkey = new double[64]; int hn;
        int[] vpos;

        double[] dist, xiV, emitted; int[] root; byte[] kind; bool[] flat;
        double[] vx, vy, vz;
        double[] elen;
        double extent, cEps, delta, xiCap;
        // Unit scale (#1377, MAGNITUDE_ROBUSTNESS_2026-11.md option (a)): the positions vx, vy, vz, the lengths and the windows are
        // in lengths times 2^-scaleExp (the exponent of the longest edge), so that a mesh scaled by 2^j runs bit for bit the same at every
        // scale and the products of four lengths in Place stay in the double range. Distance, the paths and MaxDistance are in the
        // units of the mesh; maxDistU is MaxDistance in unit scale.
        int scaleExp;
        double maxDistU;
        double Down(double x) => scaleExp == 0 ? x : ExactPoint3.ScaleB(x, -scaleExp);
        double Up(double x) => scaleExp == 0 ? x : ExactPoint3.ScaleB(x, scaleExp);
        Vector3d Down(Vector3d v) => scaleExp == 0 ? v : new Vector3d(Down(v.x), Down(v.y), Down(v.z));
        const double DisparityLimit = 6.223015277861142e-61;      // 2^-200 of the longest edge, see IntrinsicTriangulation.HasLengthDisparity
        long maxWindows;
        int maxValence;

        const double Eps = 1.1102230246251565E-16;        // 2^-53
        internal const double AngleLenSqLo = 1e-100;
        internal const double AngleLenSqHi = 1e100;
        internal const double AngleSliverRelSq = 1e-20;
        internal const double AngleBand = 1e-6;
        internal const int AngleMaxValence = 1024;

        // ------------------------------------------------------------------ compute

        public PolyhedralGeodesicStatus Compute(IEnumerable<int> sourceVertices)
        {
            if (double.IsNaN(MaxDistance) || MaxDistance < 0) throw new ArgumentOutOfRangeException(nameof(MaxDistance));
            int n = Mesh.MaxVertexID;
            Status = PolyhedralGeodesicStatus.NotComputed;
            Distance = new double[n]; NearestSource = new int[n];
            for (int v = 0; v < n; ++v) { Distance[v] = double.NaN; NearestSource[v] = -1; }
            Windows = 0; Merges = 0; UnreachedVertices = 0; FastClassifiedCount = 0;
            try {
                Status = Run(sourceVertices);
            } finally {
                edgeA = edgeB = sideOpp = sideLeftE = sideRightE = sideLeftS = sideRightS = null;
                sideCx = sideCy = null;
            }
            return Status;
        }

        PolyhedralGeodesicStatus Run(IEnumerable<int> sourceVertices)
        {
            int n = Mesh.MaxVertexID;
            var src = new List<int>();
            if (sourceVertices != null) foreach (int s in sourceVertices) if (s >= 0 && s < n && Mesh.IsVertex(s) && !src.Contains(s)) src.Add(s);
            if (src.Count == 0) return PolyhedralGeodesicStatus.NoSource;
            foreach (int v in Mesh.VertexIndices()) if (Mesh.IsBowtieVertex(v)) return PolyhedralGeodesicStatus.NonManifoldInput;
            scaleExp = gs.IntrinsicTriangulation.EdgeExponent(Mesh);
            maxDistU = Down(MaxDistance);
            foreach (int t in Mesh.TriangleIndices()) {
                Index3i tri = Mesh.GetTriangle(t);
                Vector3d a = Down(Mesh.GetVertex(tri.a)), b = Down(Mesh.GetVertex(tri.b)), c = Down(Mesh.GetVertex(tri.c));       // (unit scale: the squares of the cross products stay in the double range)
                ExactInterval ux = ExactInterval.Of(b.x) - ExactInterval.Of(a.x), uy = ExactInterval.Of(b.y) - ExactInterval.Of(a.y), uz = ExactInterval.Of(b.z) - ExactInterval.Of(a.z);
                ExactInterval wx = ExactInterval.Of(c.x) - ExactInterval.Of(a.x), wy = ExactInterval.Of(c.y) - ExactInterval.Of(a.y), wz = ExactInterval.Of(c.z) - ExactInterval.Of(a.z);
                ExactInterval area2 = ExactInterval.Square(uy * wz - uz * wy) + ExactInterval.Square(uz * wx - ux * wz) + ExactInterval.Square(ux * wy - uy * wx);
                if (!(area2.Lo > 0)) return PolyhedralGeodesicStatus.DegenerateTriangles;
            }
            AxisAlignedBox3d bounds = Mesh.CachedBounds;
            extent = Down(Math.Max(bounds.Max.x - bounds.Min.x, Math.Max(bounds.Max.y - bounds.Min.y, bounds.Max.z - bounds.Min.z)));
            cEps = 16 * Eps * extent; delta = 1e-12 * extent; xiCap = 1e-6 * extent;
            maxWindows = Math.Min(MaxWindows > 0 ? MaxWindows : 64L * Mesh.VertexCount, 1L << 30);   // window ids and the heap are int
            maxValence = 0;
            vx = new double[n]; vy = new double[n]; vz = new double[n];
            foreach (int v in Mesh.VertexIndices()) { Vector3d p = Mesh.GetVertex(v); vx[v] = Down(p.x); vy[v] = Down(p.y); vz[v] = Down(p.z); maxValence = Math.Max(maxValence, Mesh.GetVtxEdgeCount(v)); }
            int me = Mesh.MaxEdgeID;
            elen = new double[me];
            foreach (int e in Mesh.EdgeIndices()) { Index2i ev = Mesh.GetEdgeV(e); elen[e] = Len(ev.a, ev.b); }
            foreach (int e in Mesh.EdgeIndices()) { Index2i ev = Mesh.GetEdgeV(e); bool vanished = elen[e] == 0 && (vx[ev.a] != vx[ev.b] || vy[ev.a] != vy[ev.b] || vz[ev.a] != vz[ev.b]); if (vanished || (elen[e] > 0 && elen[e] < DisparityLimit)) return PolyhedralGeodesicStatus.DegenerateTriangles; }     // edge lengths more than 2^200 apart
            vrec = new VRec[n];
            dist = new double[n]; xiV = new double[n]; emitted = new double[n]; root = new int[n]; kind = new byte[n]; vpos = new int[n];
            for (int v = 0; v < n; ++v) { dist[v] = emitted[v] = double.PositiveInfinity; root[v] = -1; vpos[v] = -1; }
            var oracle = new ExactMeshGeodesicDistance(Mesh);
            flat = new bool[n];
            foreach (int v in Mesh.VertexIndices()) {
                int tc = Mesh.GetVtxTriangleCount(v);
                if (tc == 0) { kind[v] = 0; flat[v] = false; continue; }
                if (Mesh.IsBoundaryVertex(v)) { kind[v] = 1; flat[v] = false; continue; }
                if (TryFastAngleSumKind(v, tc, out byte fk)) {
                    kind[v] = fk; flat[v] = false; ++FastClassifiedCount;
                } else if (oracle.IsFlatVertex(v)) {
                    kind[v] = 0; flat[v] = true;
                } else {
                    kind[v] = (byte)oracle.VertexKind(v); flat[v] = false;
                }
            }
            head = new int[2 * me]; for (int i = 0; i < head.Length; ++i) head[i] = -1;
            edgeA = new int[me]; edgeB = new int[me];
            sideOpp = new int[2 * me]; sideLeftE = new int[2 * me]; sideRightE = new int[2 * me];
            sideLeftS = new int[2 * me]; sideRightS = new int[2 * me];
            sideCx = new double[2 * me]; sideCy = new double[2 * me];
            foreach (int e in Mesh.EdgeIndices()) {
                Index2i ev = Mesh.GetEdgeV(e), et = Mesh.GetEdgeT(e);
                edgeA[e] = ev.a; edgeB[e] = ev.b;
                double L = elen[e];
                for (int k = 0; k < 2; ++k) {
                    int f = k == 0 ? et.a : et.b;
                    if (f < 0) continue;
                    int s = 2 * e + k;
                    int c = Third(f, ev.a, ev.b);
                    sideOpp[s] = c;
                    Place(ev.a, ev.b, c, L, out sideCx[s], out sideCy[s]);
                    int le = Mesh.FindEdge(ev.a, c), re = Mesh.FindEdge(c, ev.b);
                    sideLeftE[s] = le; sideRightE[s] = re;
                    int lf2 = Other(le, f), rf2 = Other(re, f);
                    sideLeftS[s] = lf2 < 0 ? -1 : SideOf(le, lf2);
                    sideRightS[s] = rf2 < 0 ? -1 : SideOf(re, rf2);
                }
            }
            int firstChunk = (int)Math.Min(ChunkSize, maxWindows + 2L * maxValence + 2);
            wchunks = new Window[1][] { new Window[firstChunk] }; nchunks = new int[1][] { new int[firstChunk] }; pchunks = new int[1][] { new int[firstChunk] };
            wcount = 0; hn = 0;

            foreach (int s in src) { kind[s] = 1; root[s] = s; dist[s] = 0; vrec[s].Kind = 1; Push(~s, 0); }
            long pops = 0;
            while (hn > 0) {
                if (Windows > maxWindows) return PolyhedralGeodesicStatus.WindowLimit;
                if ((++pops & 1023) == 0 && CancelRequested != null && CancelRequested()) return PolyhedralGeodesicStatus.Cancelled;
                int id = PopMin();
                if (id < 0) { int v = ~id; if (dist[v] < emitted[v]) Emit(v); continue; }
                ref Window w = ref W(id);
                if (w.Side < 0 || !(w.B1 > w.B0)) continue;
                int side = w.Side; w.Side = ~side;
                Propagate(id, side);
            }
            for (int v = 0; v < n; ++v)
                if (Mesh.IsVertex(v) && dist[v] <= maxDistU && dist[v] < double.PositiveInfinity) { Distance[v] = Up(dist[v]); NearestSource[v] = root[v]; }
            if (double.IsPositiveInfinity(MaxDistance)) {
                // Ok guarantees a distance for every vertex of the sources' components: a breadth-first walk over the edges from the sources
                var seen = new bool[n]; var queue = new Queue<int>();
                foreach (int s0 in src) { seen[s0] = true; queue.Enqueue(s0); }
                int unreached = 0;
                while (queue.Count > 0) {
                    int v = queue.Dequeue();
                    if (!(dist[v] < double.PositiveInfinity)) ++unreached;
                    foreach (int nb in Mesh.VtxVerticesItr(v)) if (!seen[nb]) { seen[nb] = true; queue.Enqueue(nb); }
                }
                if (unreached > 0) { UnreachedVertices = unreached; return PolyhedralGeodesicStatus.PartiallyReached; }
            }
            return PolyhedralGeodesicStatus.Ok;
        }

        // ------------------------------------------------------------------ geometry

        double Len(int a, int b) { double dx = vx[a] - vx[b], dy = vy[a] - vy[b], dz = vz[a] - vz[b]; return Math.Sqrt(dx * dx + dy * dy + dz * dz); }
        static double Hyp(double x, double y) => Math.Sqrt(x * x + y * y);

        // the position of c in the frame of the edge (a at the origin, b on +x), on the side y >= 0
        // (within 16 Eps (|x| + |y|) of the true position, and L within 3.5 Eps L: GEODESICS.md A.10 (1))
        void Place(int a, int b, int c, double L, out double x, out double y) =>
            PlaceCoords(vx[a], vy[a], vz[a], vx[b], vy[b], vz[b], vx[c], vy[c], vz[c], L, out x, out y);

        internal static void PlaceCoords(double ax, double ay, double az, double bx, double by, double bz, double cx0, double cy0, double cz0, double L, out double x, out double y)
        {
            double ux = bx - ax, uy = by - ay, uz = bz - az, wx = cx0 - ax, wy = cy0 - ay, wz = cz0 - az;
            double dot = ux * wx + uy * wy + uz * wz;
            double cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx;
            x = dot / L; y = Math.Sqrt(cx * cx + cy * cy + cz * cz) / L;
        }

        // PGD-1 (tools/ErrorBoundAudit/bounds.py): fast range-guarded corner angle via CoreMath.Atan2(|u x w|, u . w).
        // Returns false outside normal / well-conditioned range so caller falls back to ExactMeshGeodesicDistance.
        internal static bool TryFastCornerAngle(double ux, double uy, double uz, double wx, double wy, double wz, out double angle)
        {
            angle = 0;
            double u2 = ux * ux + uy * uy + uz * uz;
            double w2 = wx * wx + wy * wy + wz * wz;
            if (!(u2 > AngleLenSqLo && u2 < AngleLenSqHi && w2 > AngleLenSqLo && w2 < AngleLenSqHi))
                return false;
            double cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx;
            double c2 = cx * cx + cy * cy + cz * cz;
            if (!(c2 > AngleSliverRelSq * (u2 * w2)))
                return false;
            double y = Math.Sqrt(c2);
            double x = ux * wx + uy * wy + uz * wz;
            angle = g3.CoreMathPort.CoreMath.Atan2(y, x);
            return true;
        }

        // Fast angle-sum classification for a non-boundary, non-bowtie interior vertex with valence tc <= AngleMaxValence.
        // Returns true only when the total angle sum is separated from 2*pi by more than AngleBand (1e-6 rad, >5000x the
        // proved worst-case rounding error); near 2*pi or on extreme scales/slivers returns false for the exact oracle.
        internal bool TryFastAngleSumKind(int v, int tc, out byte vKind)
        {
            vKind = 0;
            if (tc > AngleMaxValence) return false;
            double px = vx[v], py = vy[v], pz = vz[v];
            double angSum = 0;
            foreach (int t in Mesh.VtxTrianglesItr(v)) {
                Index3i tri = Mesh.GetTriangle(t);
                int a, b;
                if (tri.a == v) { a = tri.b; b = tri.c; }
                else if (tri.b == v) { a = tri.c; b = tri.a; }
                else { a = tri.a; b = tri.b; }
                if (!TryFastCornerAngle(vx[a] - px, vy[a] - py, vz[a] - pz, vx[b] - px, vy[b] - py, vz[b] - pz, out double ang))
                    return false;
                angSum += ang;
            }
            double twoPi = 2.0 * Math.PI;
            if (angSum < twoPi - AngleBand) { vKind = 0; return true; }
            if (angSum > twoPi + AngleBand) { vKind = 1; return true; }
            return false;
        }

        int Third(int f, int a, int b) { Index3i t = Mesh.GetTriangle(f); for (int k = 0; k < 3; ++k) if (t[k] != a && t[k] != b) return t[k]; return -1; }
        int Other(int e, int f) { Index2i et = Mesh.GetEdgeT(e); return et.a == f ? et.b : et.a; }
        int SideOf(int e, int f) => 2 * e + (Mesh.GetEdgeT(e).a == f ? 0 : 1);
        int FaceOfSide(int side) { Index2i et = Mesh.GetEdgeT(side >> 1); return (side & 1) == 0 ? et.a : et.b; }

        // the window's distance function over [l, r] of its edge: minimum at the point nearest to the origin, maximum at an end
        static double FMin(in Window w, double l, double r) { double x = Math.Min(Math.Max(w.Sx, l), r); return w.Sigma + Hyp(x - w.Sx, w.Sy); }
        static double FMax(in Window w, double l, double r) => w.Sigma + Math.Max(Hyp(l - w.Sx, w.Sy), Hyp(r - w.Sx, w.Sy));
        static double FAt(in Window w, double x) => w.Sigma + Hyp(x - w.Sx, w.Sy);
        // the error of the parameter t of a ray of the window on its edge: angular error x R^2 / h, R the distance of the origin from
        // the point t, h its distance from the edge's line (rays nearly along the edge are badly conditioned: a large error, which only widens the clips)
        double EP(in Window w, double t, double cap)
        {
            return EndError(w.E, w.Sx, w.Sy, t, cap, cEps);
        }

        // ------------------------------------------------------------------ distances and the queue

        // how dist[v] arose, for TracePath (PolyhedralGeodesicPath.cs): kind 1 a source, 2 an edge from the pseudo-source Org, 3 a window (edge E,
        // the side entered Side (-1: a terminal window on a boundary edge), the unfolded origin Org at (X, Y) in the frame of the edge)
        struct VRec { public double X, Y; public int E, Side, Org; public byte Kind; }      // 32 bytes
        VRec[] vrec;

        void SetDist(int v, double d, int rootSource, double xi, byte how = 0, int e = -1, int side = -1, int origin = -1, double ox = 0, double oy = 0)
        {
            if (d < dist[v] || (d == dist[v] && rootSource >= 0 && rootSource < root[v])) {
                bool lower = d < dist[v];
                dist[v] = d; root[v] = rootSource; xiV[v] = xi;
                ref VRec vr = ref vrec[v]; vr.Kind = how; vr.E = e; vr.Side = side; vr.Org = origin; vr.X = ox; vr.Y = oy;
                if (lower && kind[v] == 1 && d <= maxDistU) Push(~v, d);
            }
        }

        void Emit(int v)
        {
            double sl = dist[v]; emitted[v] = sl;
            foreach (int nb in Mesh.VtxVerticesItr(v)) SetDist(nb, sl + Len(v, nb), root[v], xiV[v] + cEps, 2, -1, -1, v);
            foreach (int t in Mesh.VtxTrianglesItr(v)) {
                Index3i tri = Mesh.GetTriangle(t);
                int a = -1, b = -1; for (int k = 0; k < 3; ++k) if (tri[k] != v) { if (a < 0) a = tri[k]; else b = tri[k]; }
                int e = Mesh.FindEdge(a, b); int f2 = Other(e, t);
                if (f2 < 0) continue;
                int sIn = SideOf(e, t);
                double L = elen[e];
                // (the origin is the placed third vertex: its position error, GEODESICS.md A.10 (5), is also the error of f = sigma + |x - S|)
                double pe = EmissionError(sideCx[sIn], sideCy[sIn], cEps);
                var w = new Window { Side = sIn ^ 1, Origin = v, B0 = 0, B1 = L, Sx = sideCx[sIn], Sy = -sideCy[sIn], Sigma = sl, Xi = xiV[v] + pe + PinSlack * cEps, E = 8 * Eps, P = pe };
                Add(ref w);
            }
        }

        // ---- the indexed heap

        int GetPos(int id) => id < 0 ? vpos[~id] : pchunks[id >> ChunkBits][id & (ChunkSize - 1)];
        void SetPos(int id, int p) { if (id < 0) vpos[~id] = p; else pchunks[id >> ChunkBits][id & (ChunkSize - 1)] = p; }

        void Push(int id, double key)
        {
            int p = GetPos(id);
            if (p >= 0) { if (key < hkey[p]) { hkey[p] = key; SiftUp(p); } return; }
            if (hn == hid.Length) { Array.Resize(ref hid, hn * 2); Array.Resize(ref hkey, hn * 2); }
            hid[hn] = id; hkey[hn] = key; SetPos(id, hn); SiftUp(hn); ++hn;
        }
        static bool Less(double ka, int ia, double kb, int ib) => ka < kb || (ka == kb && ia < ib);
        void Swap(int i, int j) { int ti = hid[i]; double tk = hkey[i]; hid[i] = hid[j]; hkey[i] = hkey[j]; hid[j] = ti; hkey[j] = tk; SetPos(hid[i], i); SetPos(hid[j], j); }
        void SiftUp(int i) { while (i > 0) { int q = (i - 1) >> 1; if (!Less(hkey[i], hid[i], hkey[q], hid[q])) break; Swap(i, q); i = q; } }
        int PopMin()
        {
            int id = hid[0]; SetPos(id, -1); --hn;
            if (hn > 0) {
                hid[0] = hid[hn]; hkey[0] = hkey[hn]; SetPos(hid[0], 0);
                int i = 0;
                while (true) {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < hn && Less(hkey[l], hid[l], hkey[m], hid[m])) m = l;
                    if (r < hn && Less(hkey[r], hid[r], hkey[m], hid[m])) m = r;
                    if (m == i) break;
                    Swap(i, m); i = m;
                }
            }
            return id;
        }

        // ------------------------------------------------------------------ adding windows: merging and pruning (A.7)

        int NewWindow(in Window w)
        {
            int ci = wcount >> ChunkBits;
            if (ci >= wchunks.Length) {
                Array.Resize(ref wchunks, ci + 1); Array.Resize(ref nchunks, ci + 1); Array.Resize(ref pchunks, ci + 1);
                wchunks[ci] = new Window[ChunkSize]; nchunks[ci] = new int[ChunkSize]; pchunks[ci] = new int[ChunkSize];
            }
            // the first chunk is sized for MaxWindows; a step can overshoot the limit by more than its estimate (each Add splits into pieces)
            if (ci == 0 && (wcount & (ChunkSize - 1)) >= wchunks[0].Length) {
                int nl = (int)Math.Min(ChunkSize, 2L * wchunks[0].Length);
                Array.Resize(ref wchunks[0], nl); Array.Resize(ref nchunks[0], nl); Array.Resize(ref pchunks[0], nl);
            }
            int id = wcount++;
            W(id) = w; pchunks[ci][id & (ChunkSize - 1)] = -1;
            Windows = wcount;
            return id;
        }
        int Next(int id) => nchunks[id >> ChunkBits][id & (ChunkSize - 1)];
        void SetNext(int id, int nx) => nchunks[id >> ChunkBits][id & (ChunkSize - 1)] = nx;

        double LowerKey(in Window w) => FMin(w, w.B0, w.B1);

        void Add(ref Window win)
        {
            int side = win.Side, e = side >> 1;
            if (!(win.B1 > win.B0) || LowerKey(win) > maxDistU) return;
            double L = elen[e];
            double xiM = win.Xi, margin = 4 * cEps;
            // segments of the new window that survive; the first version keeps one, cuts happen at the ends
            double l0 = Math.Max(0, win.B0), r0 = Math.Min(L, win.B1);
            if (!(r0 > l0)) return;
            var segs = segA; segs.Clear(); segs.Add((l0, r0));
            // the vertex test (A.7): a piece that costs more than reaching a vertex of the entered face and walking from it is dropped
            {
                TrimByVertex(in win, segs, 0, 0, edgeA[e], margin);
                TrimByVertex(in win, segs, L, 0, edgeB[e], margin);
                TrimByVertex(in win, segs, sideCx[side], sideCy[side], sideOpp[side], margin);
                segs.RemoveAll(t => !(t.r > t.l)); if (segs.Count == 0) return;
            }
            int prev = -1, cur = head[side];
            while (cur >= 0) {
                int nx = Next(cur);
                ref Window b = ref W(cur);
                if (!(b.B1 > b.B0)) { if (prev < 0) head[side] = nx; else SetNext(prev, nx); cur = nx; continue; }   // unlink the dead
                double segL = segs[0].l, segR = segs[segs.Count - 1].r;
                if (b.B1 < segL || b.B0 > segR) { prev = cur; cur = nx; continue; }
                // merging (A.7): one origin, nearly the same position and sigma, pending partner, touching intervals
                if (b.Origin == win.Origin && b.Side >= 0) {
                    double dp = Hyp(b.Sx - win.Sx, b.Sy - win.Sy), ds = Math.Abs(b.Sigma - win.Sigma);
                    double nxi = Math.Max(b.Xi, win.Xi + dp + ds);
                    if (dp <= delta && ds <= delta && nxi <= xiCap) {
                        var keep = segB; keep.Clear(); bool merged = false;
                        foreach (var sg in segs) {
                            if (sg.l <= b.B1 && sg.r >= b.B0) { b.B0 = Math.Min(b.B0, sg.l); b.B1 = Math.Max(b.B1, sg.r); merged = true; }
                            else keep.Add(sg);
                        }
                        if (merged) {
                            ++Merges; b.Xi = nxi; b.E = Math.Max(b.E, win.E) + dp / Math.Max(Math.Abs(b.Sy), cEps); b.P = Math.Max(b.P, win.P + dp);
                            Push(cur, LowerKey(b));
                            RecordEnds(ref b, e, side);
                        }
                        segB = segs; segA = keep; segs = keep; if (segs.Count == 0) return;
                        prev = cur; cur = nx; continue;
                    }
                }
                // w certainly worse than b over a piece: drop it (the margins make a near tie stay)
                {
                    var rem = remM; rem.Clear();
                    foreach (var sg in segs) { double l = Math.Max(sg.l, b.B0), r = Math.Min(sg.r, b.B1); if (r > l) Dominated(in win, in b, l, r, rem, xiM + b.Xi + margin); }
                    if (rem.Count > 0) { var res = segB; Minus(segs, rem, res); segB = segs; segA = res; segs = res; if (segs.Count == 0) return; }
                }
                // b certainly worse than w over a piece: cut b's ends (a piece in the middle of b stays: splitting b makes more windows than it saves)
                {
                    var rb = remM; rb.Clear();
                    foreach (var sg in segs) { double l = Math.Max(sg.l, b.B0), r = Math.Min(sg.r, b.B1); if (r > l) Dominated(in b, in win, l, r, rb, xiM + b.Xi + margin); }
                    if (rb.Count > 0) { CutEnds(rb, b.B0, b.B1, out double lo, out double hi); b.B0 = lo; b.B1 = hi; }
                }
                prev = cur; cur = nx;
            }
            for (int si = 0; si < segs.Count; ++si) {
                var sg = segs[si];
                var c = win; c.B0 = sg.l; c.B1 = sg.r;
                int id = NewWindow(c);
                SetNext(id, head[side]); head[side] = id;
                RecordEnds(ref W(id), e, side);
                Push(id, LowerKey(W(id)));
            }
        }

        // a vertex with a known distance reaches every point of [l, r] more cheaply than w (by the margins: the errors of w and of the vertex)
        bool VertexBeats(in Window w, double vx0, double vy0, int v, double l, double r, double margin)
        {
            if (!(dist[v] < double.PositiveInfinity)) return false;
            double far = Math.Max(Hyp(vx0 - l, vy0), Hyp(vx0 - r, vy0));
            return FMin(w, l, r) - w.Xi > dist[v] + xiV[v] + far + margin;
        }

        void TrimByVertex(in Window w, List<(double l, double r)> segs, double vx0, double vy0, int v, double margin)
        {
            for (int k = 0; k < segs.Count; ++k) {
                var (l, r) = segs[k];
                if (VertexBeats(in w, vx0, vy0, v, l, r, margin)) { segs[k] = (r, r); continue; }
                double a = l, b = r;
                for (int it = 0; it < 8; ++it) { double m = 0.5 * a + 0.5 * b; if (VertexBeats(in w, vx0, vy0, v, l, m, margin)) a = m; else b = m; }
                if (a > l) l = a;
                a = l; b = r;
                for (int it = 0; it < 8; ++it) { double m = 0.5 * a + 0.5 * b; if (VertexBeats(in w, vx0, vy0, v, m, r, margin)) b = m; else a = m; }
                if (b < r) r = b;
                segs[k] = (l, r);
            }
        }

        // The part of [l, r] where a is certainly worse than b: FAt(a, x) > FAt(b, x) + m (A.7, "Exact trimming"). The difference of the two
        // functions is |x - sa| - |x - sb| + const, and the derivative cos(angle at a) - cos(angle at b) vanishes only where x, sa and sb are
        // collinear: at one point xs at most (the line through the two origins meets the line of the edge once). So the difference is monotone on
        // [l, xs] and on [xs, r], and on each the set where the test holds is a prefix or a suffix of the piece, which a bisection finds from
        // the end at which the test holds (so the reported set is always inside the true one, whatever the rounding of the last step).
        static void Dominated(in Window a, in Window b, double l, double r, List<(double l, double r)> rem, double m)
        {
            if (!(r > l)) return;
            // no point of [l, r] can pass unless FMax(a) > FMin(b) + m (Hyp is monotone in |x - sx| also in floating point)
            if (!(FMax(a, l, r) > FMin(b, l, r) + m)) return;
            if (FMin(a, l, r) > FMax(b, l, r) + m) { rem.Add((l, r)); return; }
            double xs = double.NaN;
            if (a.Sy != b.Sy) xs = a.Sx + a.Sy / (a.Sy - b.Sy) * (b.Sx - a.Sx);
            if (xs > l && xs < r) { DominatedMonotone(in a, in b, l, xs, rem, m); DominatedMonotone(in a, in b, xs, r, rem, m); }
            else DominatedMonotone(in a, in b, l, r, rem, m);
        }

        /// <summary> the part of [l, r] where the window of the origin (ax, ay) (ay &lt;= 0, the edge on the x axis) at distance sigmaA is worse than that of (bx, by) at sigmaB by more than m; for the tests </summary>
        internal static List<(double l, double r)> DominatedPieces(double ax, double ay, double sigmaA, double bx, double by, double sigmaB, double l, double r, double m)
        {
            var a = new Window { Sx = ax, Sy = ay, Sigma = sigmaA }; var b = new Window { Sx = bx, Sy = by, Sigma = sigmaB };
            var rem = new List<(double l, double r)>(); Dominated(in a, in b, l, r, rem, m); return rem;
        }

        /// <summary> the interval [b0, b1] of a window without the pieces at its ends that are in the ascending list rem (a piece in the middle stays); lo >= hi: nothing is left </summary>
        internal static void CutEnds(List<(double l, double r)> rem, double b0, double b1, out double lo, out double hi)
        {
            lo = b0; hi = b1;
            for (int k = 0; k < rem.Count && rem[k].l <= lo; ++k) lo = Math.Max(lo, rem[k].r);
            for (int k = rem.Count - 1; k >= 0 && rem[k].r >= hi; --k) hi = Math.Min(hi, rem[k].l);
        }

        static bool Worse(in Window a, in Window b, double x, double m) => FAt(a, x) > FAt(b, x) + m;

        // [l, r] is a piece on which FAt(a) - FAt(b) is monotone: the set where it exceeds m is a prefix or a suffix (or all, or nothing)
        static void DominatedMonotone(in Window a, in Window b, double l, double r, List<(double l, double r)> rem, double m)
        {
            bool wl = Worse(in a, in b, l, m), wr = Worse(in a, in b, r, m);
            if (!wl && !wr) return;
            if (wl && wr) { AddPiece(rem, l, r); return; }
            double good = wl ? l : r, bad = wl ? r : l;
            for (int it = 0; it < 48; ++it) { double mid = 0.5 * good + 0.5 * bad; if (Worse(in a, in b, mid, m)) good = mid; else bad = mid; }
            if (wl) { if (good > l) AddPiece(rem, l, good); } else if (good < r) AddPiece(rem, good, r);
        }

        // pieces arrive in ascending order; touching ones are joined
        static void AddPiece(List<(double l, double r)> rem, double l, double r)
        {
            int k = rem.Count - 1;
            if (k >= 0 && rem[k].r >= l) rem[k] = (rem[k].l, Math.Max(rem[k].r, r)); else rem.Add((l, r));
        }

        // dst = the parts of segs not covered by rem (empty pieces dropped); no allocation: the lists are members
        void Minus(List<(double l, double r)> segs, List<(double l, double r)> rem, List<(double l, double r)> dst)
        {
            dst.Clear();
            foreach (var sg in segs) {
                var ca = minusA; var cb = minusB; ca.Clear(); ca.Add(sg);
                foreach (var x in rem) {
                    cb.Clear();
                    foreach (var c in ca) {
                        if (x.r <= c.l || x.l >= c.r) { cb.Add(c); continue; }
                        if (x.l > c.l) cb.Add((c.l, x.l));
                        if (x.r < c.r) cb.Add((x.r, c.r));
                    }
                    var t = ca; ca = cb; cb = t;
                }
                foreach (var c in ca) if (c.r > c.l) dst.Add(c);
            }
        }

        // the distance a window gives the end vertices of its edge when its interval reaches them
        void RecordEnds(ref Window w, int e, int side)
        {
            int va = edgeA[e], vb = edgeB[e]; double L = elen[e];
            int r = root[w.Origin];
            // (a vertex beyond the interval, within the end error EP, may not be reached by the window's rays: its xi carries the excess of the
            // real path through the interval's end, #1936)
            if (w.B0 <= EP(w, 0, L)) SetDist(va, FAt(w, 0), r, w.Xi + BeyondExcess(w.Sx, w.Sy, w.Sy, 0, w.B0, w.B1, 0, 0), 3, e, side, w.Origin, w.Sx, w.Sy);
            if (w.B1 >= L - EP(w, L, L)) SetDist(vb, FAt(w, L), r, w.Xi + BeyondExcess(w.Sx, w.Sy, w.Sy, L, w.B0, w.B1, L, 0), 3, e, side, w.Origin, w.Sx, w.Sy);
        }

        // ------------------------------------------------------------------ propagation

        void Propagate(int id, int side)
        {
            Window w = W(id);
            int e = side >> 1;
            double L = elen[e];
            int va = edgeA[e], c = sideOpp[side];
            double cx = sideCx[side], cy = sideCy[side];
            double sx = w.Sx, sy = Math.Min(w.Sy, 0);
            double xc = sx + (cx - sx) * (-sy) / (cy - sy);
            double E = EP(w, xc, L);
            int r = root[w.Origin];
            if (xc >= w.B0 - E && xc <= w.B1 + E) {
                // (as in RecordEnds; the pivot's length with the stored Sy, which realisability at the pivot uses, the record's with the clamped)
                double ex = BeyondExcess(sx, w.Sy, sy, xc, w.B0, w.B1, cx, cy);
                SetDist(c, w.Sigma + Hyp(cx - sx, cy - sy), r, w.Xi + ex, 3, e, side, w.Origin, w.Sx, w.Sy);
            }
            // at a flat vertex the clips are closed (they carry the ray through it, A.6); elsewhere they are the plain clips
            double Es = flat[c] ? E : 0;
            // the ends of the clips that are rays through a vertex (pins, #1792): the split vertex c where a clip is snapped to it, and the end
            // vertices of the edge for an emission window (its origin is the third vertex of the face behind the edge: the rays from it to the
            // edge's vertices are the face's edges)
            bool emission = sideOpp[side ^ 1] == w.Origin;
            int vb = edgeB[e];
            bool hasLeft = flat[c] ? w.B0 <= xc + Es : w.B0 < xc, hasRight = flat[c] ? w.B1 >= xc - Es : w.B1 > xc;
            if (hasLeft) MakeChild(in w, L, sideLeftE[side], sideLeftS[side], va, 0, 0, cx, cy, xc, true, Es, emission && w.B0 == 0 ? va : -1, c);
            if (hasRight) MakeChild(in w, L, sideRightE[side], sideRightS[side], c, cx, cy, L, 0, xc, false, Es, c, emission && w.B1 == L ? vb : -1);
        }

        // the child on the edge e2 (target side s2, or -1 for a boundary edge) starting at vertex pv, p to q as met in the frame of the parent edge;
        // left: the clip is [B0, xc] and its end at xc maps to q = c exactly (snapping); right: the clip is [xc, B1], xc maps to p = c
        void MakeChild(in Window w, double L, int e2, int s2, int pv, double Px, double Py, double Qx, double Qy, double xc, bool left, double Es, int pin0, int pin1)
        {
            double len = Hyp(Qx - Px, Qy - Py);
            double sx = w.Sx, sy = Math.Min(w.Sy, 0);
            double t0, t1; bool snap0 = false, snap1 = false;
            if (left) { t0 = w.B0; if (w.B1 >= xc - Es) { t1 = xc; snap1 = true; } else t1 = w.B1; }
            else { t1 = w.B1; if (w.B0 <= xc + Es) { t0 = xc; snap0 = true; } else t0 = w.B0; }
            double ex = Qx - Px, ey = Qy - Py;
            double dx = sx - Px, dy = sy - Py;
            // the child's frame: canonical a at the origin
            bool aIsP = edgeA[e2] == pv;
            double Ax = aIsP ? Px : Qx, Ay = aIsP ? Py : Qy, Bx = aIsP ? Qx : Px, By = aIsP ? Qy : Py;
            double ux = (Bx - Ax) / len, uy = (By - Ay) / len;
            double rx = sx - Ax, ry = sy - Ay;
            double csx = ux * rx + uy * ry, csy = -Math.Abs(ux * ry - uy * rx);
            // the position error of the origin in the child's frame: the parent's (with the clamp of Sy to 0) and the hop's (GEODESICS.md A.10 (4)).
            // Rule 4 (GEODESICS.md A.7) asks whether the origin can be on the line of the child's edge: that is a question of position, so it is
            // P, not Xi (Xi also holds the openings 2 errU of every hop and grew to the size of the mesh next to slivers, #1792)
            double Pin = w.P + Math.Max(w.Sy, 0);
            double dHop = HopError(Ax, Ay, Bx, By, rx, ry, sx, sy, len, cEps);
            double Pc = Pin + dHop;
            double tolS = Pc + 4 * cEps, h = Math.Abs(csy);
            // rule 4': within the distance error Xi (but beyond the position error) the window may still be collapsed to the ray along
            // the edge when the fan it drops is covered by another window within the slack (GEODESICS.md A.7 rule 4'): the origin
            // projects outside the edge, onto the side of its end vertex q, and q is a pseudo-source (saddle, boundary or source).
            // Every dropped ray crosses the edge at some X_u; the path q -> X_u (along the edge) -> on along the ray is at most
            // g(u) = |Sq| + u - |S X_u| <= h longer (g grows with u towards |Sq| - d <= h, d = the projection's distance from q), so q's
            // windows cover the dropped fan within h + 2 Pc (the positions), which the slack PinSlack cEps of every emission covers.
            bool collapse = h <= tolS;
            if (!collapse && h <= w.Xi + 8 * cEps && h + 2 * Pc <= PinSlack * cEps && double.IsPositiveInfinity(maxDistU)) {
                int q = csx <= 0 ? edgeA[e2] : (csx >= len ? edgeB[e2] : -1);
                // (and w reaches q: the proof needs q's recorded distance sigma + |Sq|, which a q outside w's clip does not have from w)
                double tq = (q == pv) ? (left ? 0 : xc) : (left ? xc : L), Etq = EP(w, tq, L);
                collapse = q >= 0 && kind[q] == 1 && tq >= t0 - Etq && tq <= t1 + Etq;
            }
            double u0, u1, errU;
            if (collapse) {
                // the origin is on the line of the child's edge: only the ray along the edge, from the nearer end vertex q0
                double pr = (dx * ex + dy * ey) / len;
                bool atP = pr <= 0.5 * len;
                double xq = atP ? (left ? 0 : xc) : (left ? xc : L);
                double Eq = EP(w, xq, L);
                if (!(xq >= t0 - Eq && xq <= t1 + Eq)) return;
                double qxp = atP ? Px : Qx, qyp = atP ? Py : Qy;
                bool qIsA = atP == aIsP;
                // (q may lie beyond the clip, within the end error EP: then the window's rays may not reach it, and the collapsed window's xi carries
                // the excess of the real path through the nearer clip end, as a record in RecordEnds does; bound review of #1943)
                double qex = CollapseExcess(sx, w.Sy, sy, xq, t0, t1, w.B0, w.B1, qxp, qyp);
                double sq = Hyp(sx - qxp, sy - qyp), sigq = w.Sigma + sq;
                // (its position and its value against the true ones: the placement of q and of the edge's far end, the rounding of |S q| and of the
                // sum, GEODESICS.md A.10 (6))
                CollapseErrors(Ax, Ay, Bx, By, sq, sigq, cEps, out double qPos, out double qXi);
                var cw = new Window { Side = s2 < 0 ? 0 : s2, Origin = w.Origin, Sx = qIsA ? 0 : len, Sy = 0, Sigma = sigq, Xi = w.Xi + qXi + qex, E = w.E + 16 * Eps, P = qPos };
                double ww = Math.Min(len, Math.Max(8 * cEps, Math.Min(Math.Max(tolS, h), 1e-9 * extent)));
                if (qIsA) { cw.B0 = len - ww; cw.B1 = len; } else { cw.B0 = 0; cw.B1 = ww; }
                Finish(ref cw, e2, s2);
                return;
            }
            // hull of the crossing parameters of the two clip ends with the line of (P, Q): raw values (not clamped to the edge: a ray
            // that misses the edge must give an empty child), each non-snapped end opened by the error
            double us0 = 0, us1 = 0, ds0 = 0, ds1 = 0; bool ok0 = true, ok1 = true;
            for (int k = 0; k < 2; ++k) {
                double t = k == 0 ? t0 : t1; bool snapped = k == 0 ? snap0 : snap1;
                double uk = 0, dk = 0; bool okk = true;
                if (snapped) uk = left ? len : 0;
                else okk = EndCrossing(sx, sy, t, dx, dy, ex, ey, len, out uk, out dk);
                if (k == 0) { us0 = uk; ds0 = dk; ok0 = okk; } else { us1 = uk; ds1 = dk; ok1 = okk; }
            }
            // the angular error of the child: the parent's, the rounding of the hop (a position error of 4 cEps seen from the clip's nearest point)
            // the position error Pc of the origin turns an end ray pinned at a point R from it by up to Pc / R: the angle term below, at the
            // nearer end. At an end pinned at a vertex p (snapped to the split vertex, or an emission window's edge vertex), the wedge between
            // the stored and the true end ray behind p (angle <= 2 Pc / (R - Pc), the siblings' origins rounded apart) is covered without it
            // (#1792, derivation in GEODESICS.md A.7 rule 2 (d)): by p's pseudo-source if p is a saddle, a boundary vertex or a source
            // (kind 1; its windows' Xi carry PinSlack cEps, at least the distance excess 4 Pc of a path through p inside the wedge). Then that
            // end adds no angle term, and the child's Xi carries the excess 4 Pc of a path through p. Every other vertex (convex, flat, nearly
            // flat) keeps the term: a convex vertex's wedge would need the other side's rays to reach across it, which nothing guarantees.
            double Rt0 = Hyp(t0 - sx, sy), Rt1 = Hyp(t1 - sx, sy);
            int p0 = snap0 ? (left ? -1 : pin0) : (left ? pin0 : -1), p1 = snap1 ? (left ? pin1 : -1) : (left ? -1 : pin1);
            bool d0 = PinCovered(p0, Rt0, Pc), d1 = PinCovered(p1, Rt1, Pc);
            double Rp = Math.Min(d0 ? double.PositiveInfinity : Rt0, d1 ? double.PositiveInfinity : Rt1);
            // the excess 4 Pc goes to every child with a pin at a vertex that may cover a wedge (also where this child kept its term: it may be
            // the side that covers its sibling's or its neighbour's wedge)
            double pinXi = (PinMayCover(p0) || PinMayCover(p1)) ? 4 * Pc : 0;
            double Ec = w.E + 16 * Eps + (double.IsPositiveInfinity(Rp) ? 0 : dHop / Math.Max(Rp, 8 * cEps));
            double lo, hi, open;
            if (!ok0 && ok1) { double rrx = t0 - sx, rry = -sy; double N = dx * rry - dy * rrx; us0 = (N * ds1 > 0) ? double.MaxValue : -double.MaxValue; }
            if (!ok1 && ok0) { double rrx = t1 - sx, rry = -sy; double N = dx * rry - dy * rrx; us1 = (N * ds0 > 0) ? double.MaxValue : -double.MaxValue; }
            errU = OpenedRange(ok0, ok1, us0, us1, snap0, snap1, aIsP, csx, csy, len, Ec, cEps, out lo, out hi);
            if (hi < 0 || lo > len) return;
            u0 = Math.Max(0, lo); u1 = Math.Min(len, hi);
            if (!(u1 > u0)) return;
            open = 2 * errU;
            if (open > 1e-10 * extent) {     // (below, rule 2's 2 errU is already far under delta's and xiCap's scale: the charge would only cost time)
                // what the opening costs in Xi (realisability, GEODESICS.md A.7 rule 2 (e), #1792). A point x of the child's interval beyond
                // the crossing X of an end ray, the ray through the parent's clip end Xp, has the real path origin -> Xp -> x (Xp is in the
                // parent's interval, so d(Xp) <= f(Xp) + Xi by realisability, and Xp and x lie on one face). So d(x) - f(x) <= Xi +
                // E(x) with E(x) = |S Xp| + |Xp x| - |S x|. Along the edge E is 0 at X and monotone on either side (the difference of the
                // distances to two points changes direction only where x, S and Xp are collinear, as in Dominated), so its largest value
                // on a range that lies on one side of X is at the range's end. The points that need a charge lie outside both true crossings
                // c0, c1 (between them are the window's true rays): [u0, min(c0, c1)] and [max(c0, c1), u1]. Both clip ends are pivots of
                // real paths (a snapped one too: its pivot is the point xc on the ray through the vertex c). On the low range a pivot k whose
                // D is certain has E_k decreasing (the range is below its zero c_k), so E_k(u0) bounds it; for an end whose D is uncertain the
                // ray may not cross the line at all and E_k may be monotone either way, so only max(E_k(u0), E_k(u1)) does. The charge is the
                // larger of the low and the high bound, each the smaller over the two pivots, never more than rule 2's Lipschitz 2 errU, plus
                // the rounding of E and of the frame (in EndE). A ray nearly parallel to the edge has a large errU but a small E.
                double sgn = (ux * ry - uy * rx) > 0 ? -1 : 1;          // the orientation that puts S at y = csy <= 0
                open = OpeningCharge(open, u0, u1, t0, t1, Ax, Ay, ux, uy, sgn, csx, csy, len, aIsP, dHop, snap0, snap1, ok0, ok1, w.B0, w.B1, xc);
            }
            double o0, o1;
            if (aIsP) { o0 = u0; o1 = u1; } else { o0 = len - u1; o1 = len - u0; }
            var cw2 = new Window { Side = s2 < 0 ? 0 : s2, Origin = w.Origin, B0 = o0, B1 = o1, Sx = csx, Sy = csy, Sigma = w.Sigma, Xi = w.Xi + open + dHop + cEps + Math.Max(w.Sy, 0) + pinXi, E = Ec, P = Pc };
            Finish(ref cw2, e2, s2);
        }

        // the charge of an opening (GEODESICS.md A.7 rule 2 (e)): the smaller of rule 2's Lipschitz bound open = 2 errU and the larger of the low
        // and the high range's bound, each the smaller over the two pivots Xp_k = (t_k, 0) of the parent's frame (the clip ends, in the child's
        // frame through the direction (ux, uy) from A, sgn the orientation that puts S at y = csy <= 0); u0, u1 the child's interval from P
        internal static double OpeningCharge(double open, double u0, double u1, double t0, double t1, double Ax, double Ay, double ux, double uy, double sgn,
            double csx, double csy, double len, bool aIsP, double dHop, bool snap0, bool snap1, bool ok0, bool ok1, double B0, double B1, double xc)
        {
            // E_k(u) = |S Xp_k| + |Xp_k x(u)| - |S x(u)| in the child's frame (S at (csx, csy), csy <= 0), with the rounding of E and the frame:
            // the first and the last length are shared by both ends and both pivots
            double p0x = ux * (t0 - Ax) - uy * Ay, p0y = sgn * (-ux * Ay - uy * (t0 - Ax));
            double p1x = ux * (t1 - Ax) - uy * Ay, p1y = sgn * (-ux * Ay - uy * (t1 - Ax));
            double a0 = Hyp(p0x - csx, p0y - csy), a1 = Hyp(p1x - csx, p1y - csy);
            double x0 = aIsP ? u0 : len - u0, x1 = aIsP ? u1 : len - u1;
            double c0 = Hyp(x0 - csx, csy), c1 = Hyp(x1 - csx, csy);
            double e00 = EndE(a0, Hyp(x0 - p0x, p0y), c0, dHop), e01 = EndE(a0, Hyp(x1 - p0x, p0y), c1, dHop);
            double e10 = EndE(a1, Hyp(x0 - p1x, p1y), c0, dHop), e11 = EndE(a1, Hyp(x1 - p1x, p1y), c1, dHop);
            // a snapped pivot at a flat c may lie up to Es beyond the parent's interval (the closed clips): the real path then turns at the
            // interval's end, which costs at most twice that gap more
            double g0 = snap0 ? 2 * Math.Max(0, B0 - xc) : 0, g1 = snap1 ? 2 * Math.Max(0, xc - B1) : 0;
            e00 += g0; e01 += g0; e10 += g1; e11 += g1;
            double lo0 = ok0 ? e00 : Math.Max(e00, e01), hi0 = ok0 ? e01 : Math.Max(e00, e01);
            double lo1 = ok1 ? e10 : Math.Max(e10, e11), hi1 = ok1 ? e11 : Math.Max(e10, e11);
            return Math.Min(open, Math.Max(Math.Min(lo0, lo1), Math.Min(hi0, hi1)));
        }

        // the position error one hop adds to the parent's (GEODESICS.md A.10 (4)): r = S - A turned by the error Du of the child's unit direction,
        // the placement of A (16 Eps |A|_1, A.10 (1)) and the rounding of the frame change (the parent's error and A's placement enter through the
        // true frame, unturned); L1 norms (they bound the Euclidean ones from above and cost no root); at least rule 2 (c)'s 4 cEps. The nB term
        // is for the rounding margin of the opening charge (A.10, (e) revisited)
        internal static double HopError(double Ax, double Ay, double Bx, double By, double rx, double ry, double sx, double sy, double len, double cEps)
        {
            double nA = Math.Abs(Ax) + Math.Abs(Ay), nB = Math.Abs(Bx) + Math.Abs(By);
            return Math.Max(4 * cEps, DirectionError(nA, nB, len) * (Math.Abs(rx) + Math.Abs(ry)) + 24 * Eps * (Math.Abs(sx) + Math.Abs(sy) + nA + nB));
        }

        // the error of the child's unit direction (B - A) / len against the true one (GEODESICS.md A.10 (2)): its own rounding 3 Eps, and the
        // turn of the placed ends, Delta' = 18 Eps (|A|_1 + |B|_1), by Dunkl-Williams (exact, so also for an edge as short as its placement
        // error: the direction is then unknown, an error of 2)
        internal static double DirectionError(double nA, double nB, double len)
        {
            double dl = 18 * Eps * (nA + nB);
            return 3 * Eps + (dl < len ? 2 * dl / (2 * len - dl) : 2);
        }

        // the position error of an emission window's origin, the placed third vertex (GEODESICS.md A.10 (5)), at least cEps
        internal static double EmissionError(double cx, double cy, double cEps) => Math.Max(cEps, 16 * Eps * (Math.Abs(cx) + Math.Abs(cy)));

        // the collapsed window at the end vertex q (GEODESICS.md A.10 (6)): its position error (q = A is exact, q = B errs by the length of the
        // edge, at most 20 Eps (|A|_1 + |B|_1)) and the growth of its Xi: the placement of q, the rounding of |S q| (sq) and of the sum
        // sigma + sq (sigq), the position error; at least the 8 cEps of before
        internal static void CollapseErrors(double Ax, double Ay, double Bx, double By, double sq, double sigq, double cEps, out double pos, out double xi)
        {
            double n = Math.Abs(Ax) + Math.Abs(Ay) + Math.Abs(Bx) + Math.Abs(By);
            pos = Math.Max(cEps, 20 * Eps * n);
            xi = Math.Max(8 * cEps, 36 * Eps * n + 4 * Eps * sq + 2 * Eps * sigq);
        }

        // the crossing of the end ray from the origin S = (sx, sy) through the parent's clip end (t, 0) with the line of the child's edge (P, the
        // direction (ex, ey), length len; (dx, dy) = S - P), as a parameter u from P; false when the denominator D is within its rounding (a ray
        // parallel to the edge: the conditioning of the opening is the angular E x R^2 / h)
        internal static bool EndCrossing(double sx, double sy, double t, double dx, double dy, double ex, double ey, double len, out double u, out double D)
        {
            double rrx = t - sx, rry = -sy;
            double N = dx * rry - dy * rrx;
            D = ex * rry - ey * rrx;
            double dscale = Math.Abs(ex * rry) + Math.Abs(ey * rrx);
            u = 0;
            if (Math.Abs(D) <= 64 * Eps * dscale || dscale == 0) return false;
            u = N / D * len;
            return true;
        }

        // the openings of the two ends of a child (GEODESICS.md A.7 rule 2; each end its own, #1850): the angular error Ec of the child times
        // R_k^2 / h at the end k, R_k the origin's distance from the crossing u_k, h its distance from the edge's line, plus the frame's 4 cEps.
        // us0, us1 are measured from the child's P end; the origin (csx, csy) is in the child's canonical frame (A at 0), so the crossing is
        // mirrored first when P is B (aIsP false; before the review of 2026-11-29 it was not: an end then got the other end's R)
        // Returns the larger, errU: the Lipschitz bound 2 errU of the charge
        internal static double EndOpenings(double us0, double us1, bool aIsP, double csx, double csy, double len, double Ec, double cEps, out double eU0, out double eU1)
        {
            double hc = Math.Max(Math.Abs(csy), cEps);
            // (the crossing as computed, not clamped to the edge: the shift depends on the ray's angle there, #1936)
            // (capped where the opened end covers the whole edge: len plus the crossing's distance from the edge)
            double x0 = aIsP ? us0 : len - us0, x1 = aIsP ? us1 : len - us1;
            // (the cap keeps the margin 4 cEps: us - cap must land beyond the edge's end, not a few ulps inside it)
            double cap0 = len + Math.Max(0, Math.Max(-x0, x0 - len)) + 4 * cEps, cap1 = len + Math.Max(0, Math.Max(-x1, x1 - len)) + 4 * cEps;
            eU0 = Math.Min(cap0, TurnShift(Ec, x0 - csx, hc, cap0) + 4 * cEps);
            eU1 = Math.Min(cap1, TurnShift(Ec, x1 - csx, hc, cap1) + 4 * cEps);
            // An uncertain end (MakeChild sets its crossing to +-double.MaxValue, on the side its ray may run to) gets no opening: the child
            // extends to the edge's end on that side, as before #1936 (an opening of MaxValue would have opened the whole edge). Those points
            // are within no errU of a real crossing, so the Lipschitz cap 2 errU of the charge does not hold for them: errU is infinite then
            // and the charge is the pivots' bound alone (before #1936 the cap used the end's finite opening, which did not bound them)
            bool inf0 = Math.Abs(x0) >= double.MaxValue, inf1 = Math.Abs(x1) >= double.MaxValue;
            if (inf0) eU0 = 0;
            if (inf1) eU1 = 0;
            return (inf0 || inf1) ? double.PositiveInfinity : Math.Max(eU0, eU1);
        }

        // The child's range before the clamp to the edge, from the two end crossings (an uncertain end at +-double.MaxValue, on the side its
        // ray may run to) and their openings; returns errU, the Lipschitz bound of the charge. Both ends uncertain: the whole edge, and no real
        // crossing bounds the distance of its points from the true rays, so no Lipschitz cap on the charge either (errU infinite, #1936)
        internal static double OpenedRange(bool ok0, bool ok1, double us0, double us1, bool snap0, bool snap1, bool aIsP, double csx, double csy,
            double len, double Ec, double cEps, out double lo, out double hi)
        {
            if (!ok0 && !ok1) { lo = 0; hi = len; return double.PositiveInfinity; }
            // the opening of an end: each end its own (#1850); errU, the larger, is the bound of the charge
            double errU = EndOpenings(us0, us1, aIsP, csx, csy, len, Ec, cEps, out double eU0, out double eU1);
            double a0 = snap0 ? us0 : us0 - eU0, a1 = snap0 ? us0 : us0 + eU0, b0 = snap1 ? us1 : us1 - eU1, b1 = snap1 ? us1 : us1 + eU1;
            lo = Math.Min(Math.Min(a0, a1), Math.Min(b0, b1)); hi = Math.Max(Math.Max(a0, a1), Math.Max(b0, b1));
            return errU;
        }

        // the end error of a window's ray on its own edge (EP): the shift of the crossing with the edge's line when the ray turns by up to E
        // about the origin (Sx, Sy), plus the rounding cEps; h floored at cEps (an origin on the line)
        internal static double EndError(double E, double sx, double sy, double t, double cap, double cEps)
        {
            double h = Math.Max(Math.Abs(sy), cEps);
            return Math.Min(cap, TurnShift(E, t - sx, h, cap) + cEps);
        }

        // The excess of the real path through the interval's end (pivot, px, 0) over the window's straight distance to the point (vx, vy):
        // |S P| + |P v| - |S v|, with the rounding of the three lengths (8 Eps (a + b + c), as EndE). A vertex beyond the interval, within the end
        // error, may not be reached by the window's rays; its recorded f(v) is then realisable only up to this: d(v) <= d(P) + |P v| <= f(P) + xi +
        // |P v| (realisability at P, which lies in the interval), so d(v) - f(v) <= xi + this (#1936; no position term: the chain runs through the
        // stored origin, as the opening charge's)
        // (syP: the origin's y for the pivot's length, the stored Sy that realisability at P uses; syV: the one the record's own length used,
        // the clamped min(Sy, 0) in Propagate and MakeChild's collapse)
        internal static double PivotExcess(double sx, double syP, double syV, double px, double vx, double vy)
        {
            double a = Hyp(px - sx, syP), b = Hyp(vx - px, vy), c = Hyp(vx - sx, vy - syV);
            return Math.Max(a + b - c, 0) + 8 * Eps * (a + b + c);
        }

        // The excess a record carries when its point, at t on the window's edge (the vertex (vx, vy) itself, or where the ray to it crosses the
        // edge), lies beyond the realisable range [lo, hi]: the path through the nearer end (PivotExcess); 0 inside
        internal static double BeyondExcess(double sx, double syP, double syV, double t, double lo, double hi, double vx, double vy) =>
            t < lo ? PivotExcess(sx, syP, syV, lo, vx, vy) : (t > hi ? PivotExcess(sx, syP, syV, hi, vx, vy) : 0);

        // MakeChild's collapse onto the end vertex q (at xq on the parent edge): the realisable range is the clip's part within the window's
        // interval, since a snapped clip end at a flat c may lie up to Es outside the interval
        internal static double CollapseExcess(double sx, double syP, double syV, double xq, double t0, double t1, double B0, double B1, double qx, double qy) =>
            BeyondExcess(sx, syP, syV, xq, Math.Max(t0, B0), Math.Min(t1, B1), qx, qy);

        // How far the crossing of a ray with a line moves when the ray turns by up to E about its origin (#1936). The origin is h from the
        // line, the crossing d from the origin's foot: d = h tan(phi), and a turn by eps moves it to h tan(phi +- eps). The larger shift, on
        // the side away from the foot, is h tau (1 + t^2) / (1 - |t| tau) with t = d / h and tau = tan(E) <= E (1 + E^2) (E <= 1): that is
        // tau R^2 / h / (1 - |d| tau / h), R^2 = d^2 + h^2. The first-order E R^2 / h of rule 2 lacked the denominator, which next to slivers
        // (E about 1e-7) and for grazing rays (|d| / h about 1e5) is 1 % and more. When |d| tau >= h the ray can turn parallel to the line: the
        // shift is unbounded, cap is returned
        internal static double TurnShift(double E, double d, double h, double cap)
        {
            if (!(E < 1)) return cap;
            double tau = E * (1 + E * E), g = Math.Abs(d) * tau;
            // (m = 1 - g / h carries up to about 6 Eps absolute: tau's three roundings, the product and the quotient. So the true m is at least
            // m - 8 Eps, and the result's other roundings (about 8 Eps relative) are covered by 1 + 16 Eps; close to parallel, m <= 64 Eps, the
            // end is taken as unbounded)
            double m = 1 - g / h;
            if (!(m > 64 * Eps)) return cap;
            return Math.Min(cap, tau * (d * d + h * h) / h / (m - 8 * Eps) * (1 + 16 * Eps));
        }

        // E = a + b - c (see MakeChild) with the rounding of the three lengths (each a Hyp of rounded differences: 4 Eps relative, doubled) and
        // of the frame: one common motion of S and Xp (the same direction from A) plus the product roundings, at most 2.5 dHop (GEODESICS.md A.7 (e))
        static double EndE(double a, double b, double c, double dHop) => Math.Max(a + b - c, 0) + 8 * Eps * (a + b + c) + 8 * dHop;

        // the largest position error (in cEps) at which a pin may drop its angle term: the slack every pseudo-source window carries
        internal const double PinSlack = 64;

        // the wedge behind the pin vertex p (-1: no pin) is covered by p's pseudo-source, see MakeChild (kind 1: a saddle, a boundary vertex or
        // a source, convex or not: Compute sets kind 1 for every source; only with MaxDistance infinite: with a finite one the pin vertex may lie beyond it and never emit)
        bool PinCovered(int p, double R, double Pc)
        {
            if (p < 0 || !(R > 2 * Pc) || 4 * Pc > PinSlack * cEps) return false;
            return kind[p] == 1 && double.IsPositiveInfinity(maxDistU);
        }

        bool PinMayCover(int p) => p >= 0 && kind[p] == 1;

        void Finish(ref Window cw, int e2, int s2)
        {
            if (s2 < 0) {                                   // a boundary edge: terminal, only the end vertices get a distance
                if (cw.B1 > cw.B0) RecordEnds(ref cw, e2, -1);
                return;
            }
            Add(ref cw);
        }
    }
}
