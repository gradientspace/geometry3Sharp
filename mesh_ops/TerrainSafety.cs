// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using g3;

namespace gs
{
    /// <summary>
    /// Break lines of a terrain mesh: edges where the surface bends by more than MinAngle, split into
    /// crests (convex, eg the top edge of a bench face, Boeschungsoberkante) and toes (concave, the foot
    /// of a face, Boeschungsunterkante), chained into polylines. Best effort: where a break line does not
    /// run along mesh edges (on TerrainDualContouring output where it only clips a cell), its bend is
    /// spread over several edges, so the lines are about a cell off and can have gaps (open pit test, 1 m
    /// cells: 85% of the crest length found). For safety lines use complete, surveyed break lines.
    /// </summary>
    public class TerrainBreakLines
    {
        public DMesh3 Terrain;
        /// <summary> minimum bend angle between the two triangles of an edge (degrees) </summary>
        public double MinAngle = 20;
        /// <summary>
        /// polylines shorter than this are dropped (small kinks along the other kind of break line, eg a
        /// slightly convex edge on a toe); 0 = 3 x the mean edge length
        /// </summary>
        public double MinLineLength = 0;
        /// <summary>
        /// end points of open polylines closer than this are joined (the break line runs through a triangle
        /// there, eg where it only clips a cell of TerrainDualContouring); 0 = 3 x the mean edge length.
        /// Joined parts are straight segments, so the position lists may contain points between vertices;
        /// CrestVertices / ToeVertices are not joined.
        /// </summary>
        public double GapClosingDistance = 0;

        // outputs: polylines as positions and as vertex ids (same order)
        public List<List<Vector3d>> Crests = new List<List<Vector3d>>(), Toes = new List<List<Vector3d>>();
        public List<List<int>> CrestVertices = new List<List<int>>(), ToeVertices = new List<List<int>>();

        public TerrainBreakLines(DMesh3 terrain)
        {
            Terrain = terrain;
        }

        public bool Compute()
        {
            Crests.Clear(); Toes.Clear(); CrestVertices.Clear(); ToeVertices.Clear();
            double cosMin = Math.Cos(MinAngle * MathUtil.Deg2Rad);
            var crestEdges = new List<int>();
            var toeEdges = new List<int>();
            // which way the (consistently oriented) mesh faces: up = above the terrain. The triangle normals
            // with this sign, not each flipped up on its own, so vertical walls and overhangs are classified
            // correctly
            double nz = 0;
            foreach (int tid in Terrain.TriangleIndices())
                nz += Terrain.GetTriNormal(tid).z * Terrain.GetTriArea(tid);
            double up = (nz < 0) ? -1 : 1;
            foreach (int eid in Terrain.EdgeIndices()) {
                Index2i et = Terrain.GetEdgeT(eid);
                if (et.b < 0) continue;
                Vector3d n0 = up * Terrain.GetTriNormal(et.a), n1 = up * Terrain.GetTriNormal(et.b);
                if (n0.Dot(n1) > cosMin) continue;
                // convex if the far corner of the second triangle is below the plane of the first (exact)
                Index2i ev = Terrain.GetEdgeV(eid);
                Index3i t0 = Terrain.GetTriangle(et.a), t1 = Terrain.GetTriangle(et.b);
                int opp = (t1.a != ev.a && t1.a != ev.b) ? t1.a : (t1.b != ev.a && t1.b != ev.b) ? t1.b : t1.c;
                int side = (int)up * ExactPredicates.Orient3d(Terrain.GetVertex(t0.a), Terrain.GetVertex(t0.b), Terrain.GetVertex(t0.c), Terrain.GetVertex(opp));
                if (side != 0)
                    (side < 0 ? crestEdges : toeEdges).Add(eid);
            }
            double minLen = MinLineLength;
            if (minLen <= 0) {
                double sum = 0; int n = 0;
                foreach (int eid in Terrain.EdgeIndices()) { Index2i ev = Terrain.GetEdgeV(eid); sum += Terrain.GetVertex(ev.a).Distance(Terrain.GetVertex(ev.b)); n++; }
                minLen = 3 * sum / Math.Max(1, n);
            }
            prune(crestEdges, minLen);
            prune(toeEdges, minLen);
            chain(crestEdges, Crests, CrestVertices);
            chain(toeEdges, Toes, ToeVertices);
            double gap = (GapClosingDistance > 0) ? GapClosingDistance : minLen;
            close_gaps(Crests, gap);
            close_gaps(Toes, gap);
            return true;
        }

        // Join the end points of open polylines closer than gap, the closest pair first (a pair of ends of
        // the same polyline closes it). Joining moves no point, so the candidate pairs are found once (hash
        // grid) and taken in order of distance while both ends are still free; then the joined polylines
        // are assembled. (Was quadratic per join, cubic overall: 105 s for 1500 lines of real crests.)
        internal static void close_gaps(List<List<Vector3d>> lines, double gap)
        {
            int n = lines.Count;
            Func<int, bool> open = (i) => lines[i].Count >= 2 && lines[i][0].Distance(lines[i][lines[i].Count - 1]) >= 1e-9;
            // end e of line e / 2: the first point if e is even, the last if odd
            Func<int, Vector3d> endPoint = (e) => { var l = lines[e / 2]; return (e % 2 == 0) ? l[0] : l[l.Count - 1]; };
            double cellSize = Math.Max(gap, 1e-12);
            Func<Vector3d, Vector3i> cellOf = (p) => new Vector3i(MathUtil.FloorToIntSaturating(p.x / cellSize), MathUtil.FloorToIntSaturating(p.y / cellSize), MathUtil.FloorToIntSaturating(p.z / cellSize));
            var cells = new Dictionary<Vector3i, List<int>>();
            for (int e = 0; e < 2 * n; ++e) {
                if (open(e / 2) == false) continue;
                Vector3i c = cellOf(endPoint(e));
                List<int> l;
                if (cells.TryGetValue(c, out l) == false) cells[c] = l = new List<int>();
                l.Add(e);
            }
            var pairs = new List<KeyValuePair<double, Index2i>>();
            for (int e = 0; e < 2 * n; ++e) {
                if (open(e / 2) == false) continue;
                Vector3d p = endPoint(e);
                Vector3i c = cellOf(p);
                for (int dz = -1; dz <= 1; ++dz)
                    for (int dy = -1; dy <= 1; ++dy)
                        for (int dx = -1; dx <= 1; ++dx) {
                            List<int> l;
                            if (cells.TryGetValue(new Vector3i(c.x + dx, c.y + dy, c.z + dz), out l) == false) continue;
                            foreach (int f in l) {
                                if (f <= e) continue;
                                double d = p.Distance(endPoint(f));
                                if (d < gap) pairs.Add(new KeyValuePair<double, Index2i>(d, new Index2i(e, f)));
                            }
                        }
            }
            pairs.Sort((x, y) => {
                int c = x.Key.CompareTo(y.Key);
                if (c != 0) return c;
                c = x.Value.a.CompareTo(y.Value.a);
                return (c != 0) ? c : x.Value.b.CompareTo(y.Value.b);
            });
            var joined = new int[2 * n];
            for (int e = 0; e < 2 * n; ++e) joined[e] = -1;
            // union-find of the joined lines, to tell a join of two chains from closing one
            var parent = new int[n];
            for (int i = 0; i < n; ++i) parent[i] = i;
            Func<int, int> find = null;
            find = (i) => { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; };
            var closedChain = new bool[n];
            foreach (var kv in pairs) {
                int e = kv.Value.a, f = kv.Value.b;
                if (joined[e] >= 0 || joined[f] >= 0) continue;
                int re = find(e / 2), rf = find(f / 2);
                if (closedChain[re] || closedChain[rf]) continue;
                joined[e] = f; joined[f] = e;
                if (re == rf) closedChain[re] = true;       // the two free ends of one chain: a ring
                else parent[rf] = re;
            }
            // assemble: chains from a free end, then the rings
            var result = new List<List<Vector3d>>();
            var visited = new bool[n];
            Action<int, bool> walk = (startEnd, ring) => {
                var line = new List<Vector3d>();
                int e = startEnd;
                while (true) {
                    int i = e / 2;
                    visited[i] = true;
                    var l = lines[i];
                    if (e % 2 == 0) line.AddRange(l);
                    else for (int k = l.Count - 1; k >= 0; --k) line.Add(l[k]);
                    int exit = e ^ 1, next = joined[exit];
                    if (next < 0 || (ring && next == startEnd)) break;
                    e = next;
                }
                if (ring) line.Add(line[0]);
                result.Add(line);
            };
            for (int i = 0; i < n; ++i) {
                if (visited[i]) continue;
                if (open(i) == false) { visited[i] = true; result.Add(lines[i]); continue; }
                if (joined[2 * i] < 0) walk(2 * i, false);
                else if (joined[2 * i + 1] < 0) walk(2 * i + 1, false);
            }
            for (int i = 0; i < n; ++i)
                if (visited[i] == false) walk(2 * i, true);
            lines.Clear();
            lines.AddRange(result);
        }

        static long edge_key(int a, int b) { return (long)Math.Min(a, b) * int.MaxValue + Math.Max(a, b); }

        // remove short spurs (dead-end pieces shorter than minLen hanging off a line, eg small kinks next to
        // a break line) and short isolated pieces; repeated until nothing changes
        void prune(List<int> edges, double minLen)
        {
            var set = new HashSet<long>(EdgeKeyComparer.Instance);
            var adj = new Dictionary<int, HashSet<int>>();
            foreach (int eid in edges) {
                Index2i ev = Terrain.GetEdgeV(eid);
                set.Add(edge_key(ev.a, ev.b));
                if (!adj.ContainsKey(ev.a)) adj[ev.a] = new HashSet<int>();
                if (!adj.ContainsKey(ev.b)) adj[ev.b] = new HashSet<int>();
                adj[ev.a].Add(ev.b); adj[ev.b].Add(ev.a);
            }
            bool changed = true;
            while (changed) {
                changed = false;
                foreach (int start in new List<int>(adj.Keys)) {
                    if (adj.ContainsKey(start) == false || adj[start].Count != 1) continue;
                    // walk from the dead end to the next junction or end
                    var chainV = new List<int>() { start };
                    int prev = -1, cur = start;
                    double len = 0;
                    while (true) {
                        int next = -1;
                        foreach (int nb in adj[cur]) if (nb != prev) { next = nb; break; }
                        if (next < 0) break;
                        len += Terrain.GetVertex(cur).Distance(Terrain.GetVertex(next));
                        chainV.Add(next);
                        prev = cur; cur = next;
                        if (adj[cur].Count != 2) break;
                    }
                    bool spur = adj[cur].Count >= 3, isolated = adj[cur].Count == 1;
                    if ((spur || isolated) && len < minLen) {
                        for (int k = 1; k < chainV.Count; ++k) {
                            int a = chainV[k - 1], b = chainV[k];
                            adj[a].Remove(b); adj[b].Remove(a);
                            set.Remove(edge_key(a, b));
                        }
                        foreach (int v in chainV)
                            if (adj.ContainsKey(v) && adj[v].Count == 0) adj.Remove(v);
                        changed = true;
                    }
                }
            }
            edges.RemoveAll(eid => { Index2i ev = Terrain.GetEdgeV(eid); return set.Contains(edge_key(ev.a, ev.b)) == false; });
        }

        // polylines through the edges: open chains between vertices of degree != 2, then closed loops
        void chain(List<int> edges, List<List<Vector3d>> lines, List<List<int>> vertexLines)
        {
            var adj = new Dictionary<int, List<int>>();
            foreach (int eid in edges) {
                Index2i ev = Terrain.GetEdgeV(eid);
                if (!adj.ContainsKey(ev.a)) adj[ev.a] = new List<int>();
                if (!adj.ContainsKey(ev.b)) adj[ev.b] = new List<int>();
                adj[ev.a].Add(ev.b); adj[ev.b].Add(ev.a);
            }
            var used = new HashSet<long>(EdgeKeyComparer.Instance);
            Func<int, int, long> key = (a, b) => (long)Math.Min(a, b) * int.MaxValue + Math.Max(a, b);
            Action<int, int> walk = (start, first) => {
                var line = new List<int>() { start };
                int prev = start, cur = first;
                used.Add(key(start, first));
                while (true) {
                    line.Add(cur);
                    if (adj[cur].Count != 2 || cur == start) break;
                    int next = (adj[cur][0] == prev) ? adj[cur][1] : adj[cur][0];
                    if (used.Contains(key(cur, next))) break;
                    used.Add(key(cur, next));
                    prev = cur; cur = next;
                }
                vertexLines.Add(line);
                var pts = new List<Vector3d>(line.Count);
                foreach (int v in line) pts.Add(Terrain.GetVertex(v));
                lines.Add(pts);
            };
            foreach (var kv in adj)
                if (kv.Value.Count != 2)
                    foreach (int nb in kv.Value)
                        if (!used.Contains(key(kv.Key, nb))) walk(kv.Key, nb);
            foreach (var kv in adj)
                foreach (int nb in kv.Value)
                    if (!used.Contains(key(kv.Key, nb))) walk(kv.Key, nb);
        }
    }


    /// <summary>
    /// Safety lines at a distance from source lines, eg crests (surveyed break lines or TerrainBreakLines),
    /// on the terrain; lines on both sides of the sources are returned. Polylines are open: repeat the
    /// first point to close a ring. Sources outside the terrain give no lines there.
    ///
    ///   - Horizontal (default): the distance measured horizontally, as safety distances from a crest
    ///     usually are. The edges near the sources are split (the surface stays the same, coarse survey
    ///     TINs are fine) and the line points found by bisection on them, so they lie exactly at the
    ///     distance; between them, around convex corners and line ends, the chords of the arcs lie at
    ///     most Tolerance inside it (across a concave bend of the sources they can lie outside it, on the
    ///     safe side). The lines are the border of the region within the distance: where the distance runs
    ///     along terrain edges (sources on grid lines, a distance of whole cells) a terrain point exactly at
    ///     the distance counts as outside, so an edge between two parts within the distance (two sources
    ///     2 x SafetyDistance apart) is a line, and an edge that the region only touches from outside is not (#1793).
    ///   - AlongSurface: the geodesic distance along the terrain (heat method), on the band within
    ///     3 x SafetyDistance of the sources, cut out and remeshed to EdgeLength (default SafetyDistance / 8)
    ///     with its boundary and break lines kept; RemeshedTerrain and Geodesic.Distance give the distance
    ///     field there. The heat method overestimates the distance next to break lines (by up to about 0.27 x
    ///     EdgeLength in tests with 75 degree faces), which would put the line too close to the crest:
    ///     the line is drawn at SafetyDistance + SafetyMargin (default 0.35 x EdgeLength). Not guaranteed:
    ///     on real crests (open pit, 1 m DGM) the heat method still overestimates by up to 1-2 m in places,
    ///     which puts the line that much too close (#1833: on a rough 1 m grid at SafetyDistance 12, 74 of 210 line
    ///     points lie up to 0.61 m inside it, by MeasureAlongSurface). Status Success in this mode means that the line was drawn, not that it
    ///     keeps the distance; Certified stays false. MeasureAlongSurface (off by default) measures how far inside the
    ///     line lies (MinLineGeodesic, LinePointsBelowSafetyDistance): a measurement with PolyhedralGeodesicDistance,
    ///     not a certificate. For a certified safe side use Guaranteed.
    ///   - Guaranteed: the straight 3D distance to the sources, which is never more than the distance
    ///     along the terrain: the line lies on the safe side for certain (computed like Horizontal, at
    ///     SafetyDistance + Tolerance, so the chords between the line points stay outside SafetyDistance).
    ///     It is conservative where the path along the terrain bends over another break line or the
    ///     straight line crosses a gap. How much is certified: shortest paths along the refined terrain
    ///     (Dijkstra over its vertices and SteinerPoints points per edge, straight through each triangle)
    ///     are upper bounds of the distance along the terrain; Excess gives, per line point, the upper
    ///     bound minus SafetyDistance, ie at most how far beyond SafetyDistance the point lies. The whole
    ///     segments are bounded (samples every ExcessTolerance / 8, the distance is 1-Lipschitz); while not
    ///     certified, the bound is computed again with twice the points per edge (up to MaxSteinerPoints). Certified if the lines lie at least SafetyDistance (MinLineDistance, exact)
    ///     and at most ExcessTolerance (default 0.2 m) beyond it; RequireCertified makes Compute fail otherwise. With
    ///     RequireCertified false (the default) Status Success does not mean Certified: check Certified (the lines are
    ///     on the safe side, MinLineDistance >= SafetyDistance, even when not certified: a run with a line inside it is
    ///     NotCertified, whatever RequireCertified says, #2037; what Certified adds is the
    ///     bound ExcessTolerance on how far beyond, MaxExcess, which is +infinity where nothing was bounded).
    ///     On the open pit test data: median excess 5-18 cm, 3% (5 m) to 44% (20 m) of the points above 20 cm.
    ///     An empty certificate: with sources off the terrain, or a distance beyond the terrain, Compute returns
    ///     true, also with RequireCertified, with Certified true, no lines and MinLineDistance double.MaxValue. It
    ///     means that no line exists and nothing was certified: check Lines.
    ///
    /// DistanceGuaranteed says in one flag whether Success comes with the distance guarantee of the mode: true for Horizontal, for Guaranteed
    /// if Certified, never for AlongSurface (#1833).
    ///
    /// NoData and outliers: an edge near the sources (within the reach of the mode) with an end at NoDataValue, or
    /// steeper than MaxTerrainSlope, makes Compute fail with Status NoDataVertex or OutlierVertex and the vertices in
    /// OutlierVertices; the refinement does not start. A single vertex at z = -9999 (a nodata value) next to a source
    /// refined until memory ran out (1.8 million triangles for a spike of 1000 m on a 1 m grid, 34 times that at
    /// 10 km); remove or fix such vertices, or raise MaxTerrainSlope for real walls.
    ///
    /// Limits: Compute fails (Status TooLarge) above MaxCertifySteps, MaxSourcePoints and MaxRefinedTriangles. The last
    /// one is an estimate: the horizontal area of the band times the ratio of 3D to horizontal area of the terrain
    /// triangles near the sources, and it is no bound. On a 1 m grid the real count was 4.8 times of it on flat terrain,
    /// 4.6 times on a plane of slope 1 and 9.3 times at slope 20 (before the 3D ratio: 6.6 and 187 times; the splits at
    /// midpoints refine edges to the next power of two). Spikes make needles and far more (95 times for 1000 m): there the
    /// outlier check is the guard.
    /// It also does not know where the sources leave the terrain, and counts sources on top of each other twice.
    /// The limits do not cover slivers narrower than an edge.
    /// An exception (eg out of memory, or SteinerPoints too large for an array) leaves Certified false, but Lines,
    /// RefinedTerrain, MinLineDistance and UsedSteinerPoints may stay as they were at that point.
    /// </summary>
    public class TerrainSafetyLines
    {
        public enum Modes { Horizontal, AlongSurface, Guaranteed }
        public Modes Mode = Modes.Horizontal;

        /// <summary> why Compute returned false (Success if it returned true) </summary>
        public enum Statuses
        {
            /// <summary>
            /// the lines were drawn. Horizontal: at most Tolerance inside the distance. AlongSurface: no distance guarantee
            /// (see the class comment and MeasureAlongSurface). Guaranteed: on the safe side; within ExcessTolerance beyond
            /// it only if Certified (RequireCertified makes an uncertified result NotCertified instead; a line inside the distance is
            /// NotCertified always)
            /// </summary>
            Success,
            /// <summary> a parameter, the terrain or a source is invalid (see Compute) </summary>
            InvalidInput,
            /// <summary> a vertex of an edge near the sources has z = NoDataValue (OutlierVertices) </summary>
            NoDataVertex,
            /// <summary> an edge near the sources is steeper than MaxTerrainSlope (OutlierVertices) </summary>
            OutlierVertex,
            /// <summary> more steps or triangles than MaxCertifySteps, MaxSourcePoints or MaxRefinedTriangles </summary>
            TooLarge,
            /// <summary>
            /// Guaranteed with RequireCertified: a line point is not certified. Also, whatever RequireCertified says, a line inside SafetyDistance
            /// (MinLineDistance below it, an internal error: the refinement rules it out, #2037); the lines are kept for inspection
            /// </summary>
            NotCertified,
            /// <summary> AlongSurface: the geodesic distance failed; also after an exception in Compute </summary>
            Failed
        }
        public Statuses Status;
        /// <summary> the cause of a failed Compute() (null after a success): which input or parameter is invalid, which limit was exceeded </summary>
        public string Error;
        /// <summary> NoDataVertex, OutlierVertex: the vertices found (ids of Terrain), sorted </summary>
        public List<int> OutlierVertices = new List<int>();

        /// <summary> a vertex with exactly this z is a nodata value (eg -9999); NaN (default): none </summary>
        public double NoDataValue = double.NaN;
        /// <summary>
        /// an edge near the sources steeper than this (rise / run; default 100, 89.4 degrees) marks an outlier; its end
        /// with the larger height difference to its other neighbours is reported. +infinity: no check
        /// </summary>
        public double MaxTerrainSlope = 100;

        public DMesh3 Terrain;
        /// <summary> source points (on the terrain); polylines are densified </summary>
        public List<Vector3d> SourcePoints = new List<Vector3d>();
        public double SafetyDistance;
        /// <summary> AlongSurface: edge length for the distance computation; 0 = SafetyDistance / 8 </summary>
        public double EdgeLength = 0;
        /// <summary> AlongSurface: the line is drawn at SafetyDistance + SafetyMargin; negative = 0.35 x EdgeLength; not finite: Compute fails </summary>
        public double SafetyMargin = -1;
        /// <summary> AlongSurface: break lines bending more than this (degrees) are kept by the remeshing </summary>
        public double FeatureAngle = 20;
        /// <summary>
        /// AlongSurface: also measure how far the lines keep the distance (MinLineGeodesic, LinePointsBelowSafetyDistance):
        /// the distance along the band near the sources (refined, cut out like the band of the lines, not remeshed), with
        /// the source points inserted as vertices (within 1e-4 x EdgeLength of a corner or an edge: there), by PolyhedralGeodesicDistance (exact propagation of geodesic windows, whose accuracy is measured on the
        /// tested families, not certified), at each line point projected onto that terrain (the line lies on the remeshed band,
        /// within the remeshing's deviation of it). A measurement, not a certificate: it does not change
        /// the lines or the status; AlongSurfaceMeasured says whether it succeeded. Off by default (the outputs are then false,
        /// NaN and 0); costs one more geodesic distance on the band (0.2 s of a 1.5 s run on an 81 x 81 grid at 12 m)
        /// </summary>
        public bool MeasureAlongSurface = false;
        /// <summary>
        /// Horizontal: the line lies at most this much inside the distance (chords of arcs; +infinity: no limit,
        /// only the edge length limit of SafetyDistance); Guaranteed: the line is drawn this much outside.
        /// An absolute length in the units of the terrain (the default 0.01 is 1 cm for a terrain in metres), not relative to
        /// SafetyDistance: for data in other units or at another scale set it (eg at 2^-10 of metres with the default, a Guaranteed line
        /// is drawn about 6 SafetyDistances away, #1786), or use TolerancesRelativeToSafetyDistance
        /// </summary>
        public double Tolerance = 0.01;
        /// <summary>
        /// Guaranteed: line points farther than this beyond SafetyDistance (upper bound) are not certified;
        /// +infinity: no upper limit, only the lower bound (MinLineDistance) is certified. An absolute length in the units of the
        /// terrain (the default 0.2 is 20 cm for metres), not relative to SafetyDistance: set it for other units or scales, or use
        /// TolerancesRelativeToSafetyDistance
        /// </summary>
        public double ExcessTolerance = 0.2;
        /// <summary>
        /// Opt-in (#1786): Tolerance and ExcessTolerance are taken relative to SafetyDistance, as SafetyDistance / 500 and
        /// SafetyDistance / 25 (at a SafetyDistance of 5 the defaults 0.01 and 0.2), and the two fields are not read. The lines then
        /// scale with the input: the same result in metres, millimetres or at any power-of-two scale. Off by default: the absolute
        /// fields apply. UsedTolerance and UsedExcessTolerance give the values of the last Compute.
        /// </summary>
        public bool TolerancesRelativeToSafetyDistance = false;
        /// <summary> the Tolerance and ExcessTolerance the last Compute used (see TolerancesRelativeToSafetyDistance); 0 before a Compute
        /// and when it refused the input before them (eg an invalid SafetyDistance) </summary>
        public double UsedTolerance { get { return tol; } }
        /// <summary> see UsedTolerance </summary>
        public double UsedExcessTolerance { get { return excessTol; } }
        double tol, excessTol;
        /// <summary> Guaranteed: Compute fails if a line point is not certified (a line inside SafetyDistance fails also without it) </summary>
        public bool RequireCertified = false;
        /// <summary>
        /// Guaranteed: points per edge for the upper bound (more = tighter bound, slower); doubled up to
        /// MaxSteinerPoints while not certified, and while the graph (vertices + edges * points) has at most MaxCertifySteps nodes
        /// (a SteinerPoints above that is TooLarge)
        /// </summary>
        public int SteinerPoints = 3, MaxSteinerPoints = 12;
        /// <summary>
        /// Guaranteed: a budget for the work of the certificate, in relaxations of its shortest-path passes (about 6e-8 s each on a current
        /// machine). A pass, the first one (with SteinerPoints) included, is not made when the relaxations so far plus the most it can make
        /// (9 T (1 + S)^2 for T triangles and S points per edge, and the source seeds) would exceed it. The result then stays uncertified
        /// (CertifyBudgetExhausted; Success, or NotCertified with RequireCertified): at the points reached, or, without a first pass, with every
        /// line point uncertified and MaxExcess +infinity (UsedSteinerPoints 0). Where the certificate mesh ends uncertified and the budget did not
        /// stop it, the certificate runs again on RefinedTerrain under the same budget (the work of both counts). As a heuristic, doubling on
        /// RefinedTerrain stops early when M's MaxExcess at the same S is finite and RefinedTerrain at S improves neither MaxExcess nor
        /// UncertifiedSegments over M (when M's MaxExcess at S is +infinity, doubling continues); where that heuristic fires, the result
        /// remains on the safe side and keeps M's valid bound, though it may differ from a full unstopped fallback run if RefinedTerrain would
        /// only have overtaken M at a later doubling. Otherwise its result is reported if it is certified or better, else the first one stays.
        /// Default: no budget (+infinity). Eg 1e8 (about 6 s) stops the
        /// 40 m ramp of slope 30 at 3 points after 4.9 s instead of certifying it at 6 points in 12.9 s (benchmarks/TerrainSafetySlope).
        /// NaN or negative is InvalidInput.
        /// </summary>
        public double MaxCertifyRelaxations { get; set; } = double.PositiveInfinity;
        /// <summary> Guaranteed, after Compute: MaxCertifyRelaxations stopped the certificate, before its first pass or a doubling of the points, or
        /// before a pass of its second run on the refined terrain (the result is then not certified) </summary>
        public bool CertifyBudgetExhausted { get; private set; }

        // Limits for finite values that would need more steps or memory than any sensible use: above them Compute
        // fails. They are counts, so the decision does not depend on the units. Counted in double before any work.

        /// <summary>
        /// Guaranteed: most steps per pass of the upper bound, along the lines (1 per ExcessTolerance / 8) or along
        /// the sources (4 per edge length). 1e9 samples are 125 km of lines at ExcessTolerance = 1 mm, against 0.2 m
        /// by default, and hours of computing.
        /// </summary>
        public const double MaxCertifySteps = 1e9;
        /// <summary>
        /// AlongSurface: most points of the densified source lines (kept in memory, 24 bytes each, 2 per
        /// EdgeLength). 1e7 are 600 km of sources at the default EdgeLength of SafetyDistance / 8 for a distance of 1 m.
        /// </summary>
        public const double MaxSourcePoints = 1e7;
        /// <summary>
        /// Most triangles expected of refining the terrain near the sources (2 x area of the band, within the area of
        /// the terrain, / edge length^2; AlongSurface: also of the remeshing), which take in the order of 130 bytes
        /// each. 1e8 are 120 km of sparse sources at the default EdgeLength for a distance of 1 m, or 2000 km at the
        /// default Tolerance, by the estimate, and less with vertices close together (47 km and 778 km at 1 m apart):
        /// see the class comment and expected_refined_triangles.
        /// </summary>
        public const double MaxRefinedTriangles = 1e8;

        // outputs
        public List<List<Vector3d>> Lines = new List<List<Vector3d>>();
        /// <summary> Horizontal: the terrain with its edges near the sources split (same surface) </summary>
        public DMesh3 RefinedTerrain;
        /// <summary>
        /// AlongSurface: the band around the sources, remeshed to EdgeLength, on which Geodesic is computed. The remesh refuses collapses that
        /// leave a flat triangle (#1898), so it has no triangle of zero area on the inputs tested (PolyhedralGeodesicDistance accepts it); a model
        /// of millimetre cells far from the origin (coordinates of 5.7e6) can still keep a zero-length interior edge with two zero-area
        /// triangles on it (#1921)
        /// </summary>
        public DMesh3 RemeshedTerrain;
        public MeshGeodesicDistance Geodesic;
        /// <summary>
        /// Guaranteed: per line point (same structure as Lines), an upper bound of how far beyond
        /// SafetyDistance it lies along the terrain; +infinity if more than 2 x ExcessTolerance + edge length
        /// </summary>
        public List<List<double>> Excess = new List<List<double>>();
        /// <summary>
        /// Guaranteed: upper bound of how far beyond SafetyDistance any point of the lines lies (between
        /// the line points too), and the number of line segments where it exceeds ExcessTolerance
        /// </summary>
        public double MaxExcess;
        public int UncertifiedSegments;
        /// <summary> Guaranteed: the smallest straight 3D distance of the lines to the sources (exact, segments) </summary>
        public double MinLineDistance;
        /// <summary>
        /// Guaranteed: the whole lines lie at least SafetyDistance from the sources and at most
        /// ExcessTolerance beyond it along the terrain
        /// </summary>
        public bool Certified;
        /// <summary>
        /// The lines keep the distance, certified, as far as the mode promises it: true after a successful Compute in Horizontal mode (at most Tolerance inside
        /// SafetyDistance) and in Guaranteed mode only if Certified (at least SafetyDistance, at most ExcessTolerance beyond it); false in AlongSurface
        /// mode always (no distance guarantee: a measurement by MeasureAlongSurface is not a certificate, so it does not set it) and after a Compute
        /// that returned false. Success alone does not say it (#1833); with no lines (sources off the terrain, a distance beyond it) it is true
        /// in Horizontal mode and, as Certified, in Guaranteed mode: there is nothing that could be wrong
        /// </summary>
        public bool DistanceGuaranteed;
        /// <summary> Guaranteed: points per edge used for the bound </summary>
        public int UsedSteinerPoints;
        /// <summary>
        /// AlongSurface with MeasureAlongSurface: the smallest measured distance along the terrain of a line point to the
        /// sources (see MeasureAlongSurface; below SafetyDistance: the line lies that much too close there); double.MaxValue
        /// with no line points; NaN unless AlongSurfaceMeasured
        /// </summary>
        public double MinLineGeodesic = double.NaN;
        /// <summary>
        /// AlongSurface with MeasureAlongSurface: the number of line points whose measured distance is below SafetyDistance;
        /// meaningless (0) unless AlongSurfaceMeasured
        /// </summary>
        public int LinePointsBelowSafetyDistance;
        /// <summary>
        /// AlongSurface with MeasureAlongSurface: true if the measurement ran to the end for every line point. False if it was
        /// off, or failed: a source point could not be inserted, the distance computation stopped (eg WindowLimit, degenerate
        /// triangles in the band, #1898), or a line point lies off the band or was not reached. Then MinLineGeodesic is NaN and
        /// LinePointsBelowSafetyDistance means nothing: read them only when this is true
        /// </summary>
        public bool AlongSurfaceMeasured;

        public TerrainSafetyLines(DMesh3 terrain, IEnumerable<int> sourceVertices, double distance)
        {
            Terrain = terrain;
            SafetyDistance = distance;
            // (an id that is not a vertex of the terrain, or a null terrain, is reported by Compute as InvalidInput; it threw here)
            foreach (int v in sourceVertices) {
                if (terrain != null && terrain.IsVertex(v)) SourcePoints.Add(terrain.GetVertex(v));
                else if (invalidSourceVertex == null) invalidSourceVertex = v;
            }
        }

        /// <summary> sources given as polylines (eg surveyed break lines) </summary>
        public TerrainSafetyLines(DMesh3 terrain, IEnumerable<List<Vector3d>> polylines, double distance)
        {
            Terrain = terrain;
            SafetyDistance = distance;
            polyLines = new List<List<Vector3d>>(polylines);
        }
        List<List<Vector3d>> polyLines;
        int? invalidSourceVertex;

        /// <summary>
        /// false (with no lines, no certificate, no outputs of an earlier Compute) if SafetyDistance is not
        /// positive and finite, the terrain is empty or a vertex of a triangle is not finite, a source point is not finite or a source segment is too
        /// long for its length to be finite, or the parameters of the mode are invalid: Tolerance must be positive
        /// (Horizontal; may be +infinity) or positive and finite (Guaranteed), ExcessTolerance (Guaranteed) must
        /// be positive (may be +infinity), EdgeLength and SafetyMargin (AlongSurface) must be finite. Also false if
        /// finite values need too much: see MaxCertifySteps, MaxSourcePoints and MaxRefinedTriangles.
        /// </summary>
        public bool Compute()
        {
            clear_outputs();
            tol = excessTol = 0;        // (here, not in clear_outputs: a TooLarge refusal after them keeps them, as the other failures)
            failStatus = Statuses.InvalidInput;
            // (an exception leaves Failed, not the status of an earlier Compute)
            Status = Statuses.Failed;
            Error = null;
            bool ok = false, returned = false;
            try {
                ok = compute();
                returned = true;
            } finally {
                // (set here, not before: a step of compute() that sets Error would hide that it threw)
                if (returned == false) Error = "an exception was thrown";
            }
            if (ok) Error = null;
            else if (Error == null) Error = failStatus.ToString();
            Status = ok ? Statuses.Success : failStatus;
            DistanceGuaranteed = ok && (Mode == Modes.Horizontal || (Mode == Modes.Guaranteed && Certified));
            return ok;
        }
        Statuses failStatus;

        // sets the status of a failure and its cause
        bool fail(Statuses s, string error) { failStatus = s; Error = error; return false; }

        bool compute()
        {
            if (Terrain == null || Terrain.TriangleCount == 0) return fail(Statuses.InvalidInput, "the terrain has no triangles");
            if (invalidSourceVertex != null) return fail(Statuses.InvalidInput, "source vertex " + invalidSourceVertex + " is not a vertex of the terrain");
            if (positive_finite(SafetyDistance) == false) return fail(Statuses.InvalidInput, "SafetyDistance must be positive and finite");
            tol = TolerancesRelativeToSafetyDistance ? SafetyDistance / 500 : Tolerance;
            excessTol = TolerancesRelativeToSafetyDistance ? SafetyDistance / 25 : ExcessTolerance;
            if (terrain_finite() == false) return fail(Statuses.InvalidInput, "a vertex of a terrain triangle is not finite");
            if (sources_finite() == false) return fail(Statuses.InvalidInput, "a source point is not finite, or a source segment's length is not");
            if (!(MaxTerrainSlope > 0)) return fail(Statuses.InvalidInput, "MaxTerrainSlope must be positive");
            if (Mode == Modes.Guaranteed)
                return compute_guaranteed();
            return (Mode == Modes.Horizontal) ? compute_horizontal() : compute_along_surface();
        }

        void clear_outputs()
        {
            Lines.Clear(); Excess.Clear(); OutlierVertices.Clear();
            segments = null;
            MaxExcess = 0; UncertifiedSegments = 0; MinLineDistance = 0; Certified = false; DistanceGuaranteed = false; UsedSteinerPoints = 0;
            CertificateLatticeCandidates = 0;
            CertifyRelaxations = 0; CertifyBudgetExhausted = false; MarginRuleSplits = 0; ReachableTriangles = 0;
            RefinedTerrain = null; RemeshedTerrain = null; Geodesic = null; CertificateMesh = null; CertificateMeshMilliseconds = 0;
            MinLineGeodesic = double.NaN; LinePointsBelowSafetyDistance = 0; AlongSurfaceMeasured = false;
        }

        // steps along the source segments at this spacing, as the densifying loops take them (in double: the casts
        // to int of these loops overflow, with different results on the runtimes)
        double source_steps(double spacing)
        {
            double steps = 0;
            if (polyLines != null)
                foreach (var line in polyLines)
                    for (int i = 0; i + 1 < line.Count; ++i)
                        steps += Math.Max(1, Math.Ceiling(line[i].Distance(line[i + 1]) / spacing));
            return steps;
        }

        // Triangles expected of refining the band within reach of the sources down to this edge length, in one pass
        // over the sources: a strip along the source segments, and discs around their ends and the points, one per
        // occupied cell of size reach, as points that lie together share their disc. In units of edge^2: the
        // squares can leave the range of double where the ratios do not. It still misses: the band counted twice
        // where source segments run together or across each other (too high, so a refusal of many segments on top
        // of each other is possible); the parts of the band off the terrain (too high, but never above the
        // terrain); the terrain being steeper than the horizontal band, and the grading of the splits around
        // it (too low: see the class comment); a little dependence of the cells on the frame.
        internal double expected_refined_triangles(double reach, double edge)
        {
            double perEdge2 = 0;
            foreach (int tid in Terrain.TriangleIndices()) {
                double area = Terrain.GetTriArea(tid);
                if (area > 0) perEdge2 += area / edge / edge;   // (no NaN from coordinates that overflow it)
            }
            var cells = new HashSet<Vector2d>();
            Action<Vector3d> occupy = (p) => cells.Add(new Vector2d(Math.Floor(p.x / reach), Math.Floor(p.y / reach)));
            foreach (Vector3d p in SourcePoints)
                occupy(p);
            double length = 0;
            if (polyLines != null)
                foreach (var line in polyLines)
                    for (int i = 0; i < line.Count; ++i) {
                        occupy(line[i]);
                        if (i + 1 < line.Count)
                            length += line[i].Distance(line[i + 1]);
                    }
            double r = reach / edge;
            double band = 2 * r * (length / edge) + Math.PI * r * r * cells.Count;
            return 2 * Math.Min(perEdge2, band * area_ratio_near_sources(reach));
        }

        // 3D area / horizontal area of the terrain triangles that come within reach of the sources (horizontally),
        // at least 1: the refinement splits by 3D edge length, so steep terrain needs that many more triangles
        double area_ratio_near_sources(double reach)
        {
            if (segments == null)
                build_segments();
            if (segments.Count == 0)
                return 1;
            double area3 = 0, areaXY = 0;
            foreach (int tid in Terrain.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                Terrain.GetTriVertices(tid, ref a, ref b, ref c);
                Vector2d m = (a.xy + b.xy + c.xy) / 3;
                double rad = Math.Max(m.Distance(a.xy), Math.Max(m.Distance(b.xy), m.Distance(c.xy)));
                if (horizontal_distance(m, reach + rad) > reach + rad) continue;
                double axy = 0.5 * Math.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
                area3 += Terrain.GetTriArea(tid);
                areaXY += axy;
            }
            double ratio = area3 / areaXY;
            // (no triangle near: 0 / 0; vertical triangles only: infinity, refused)
            return double.IsNaN(ratio) ? 1 : Math.Max(1, ratio);
        }

        bool refinement_too_large(double reach, double edge)
        {
            if (expected_refined_triangles(reach, edge) <= MaxRefinedTriangles)
                return false;
            fail(Statuses.TooLarge, "the refinement near the sources would exceed MaxRefinedTriangles");
            return true;
        }

        // NoData and outlier vertices on the edges within reach of the sources (horizontally); fails with their status
        bool has_outliers(double reach)
        {
            if (segments == null)
                build_segments();
            var noData = new SortedSet<int>();
            var outliers = new SortedSet<int>();
            foreach (int eid in Terrain.EdgeIndices()) {
                Index2i ev = Terrain.GetEdgeV(eid);
                Vector3d a = Terrain.GetVertex(ev.a), b = Terrain.GetVertex(ev.b);
                double r = reach + 0.5 * a.xy.Distance(b.xy);
                if (horizontal_distance(0.5 * (a.xy + b.xy), r) > r) continue;
                if (a.z == NoDataValue) noData.Add(ev.a);
                if (b.z == NoDataValue) noData.Add(ev.b);
                if (Math.Abs(a.z - b.z) > MaxTerrainSlope * a.xy.Distance(b.xy))
                    outliers.Add(spikier(ev.a, ev.b));
            }
            if (noData.Count > 0) {
                OutlierVertices.AddRange(noData);
                fail(Statuses.NoDataVertex, noData.Count + " vertices within reach of the sources have the NoDataValue height (see OutlierVertices)");
                return true;
            }
            if (outliers.Count > 0) {
                OutlierVertices.AddRange(outliers);
                fail(Statuses.OutlierVertex, outliers.Count + " vertices within reach of the sources are steeper than MaxTerrainSlope to a neighbour (see OutlierVertices)");
                return true;
            }
            return false;
        }

        // of the two ends of a steep edge, the one farther in height from the median of its neighbours
        int spikier(int va, int vb)
        {
            Func<int, double> dev = (v) => {
                var zs = new List<double>();
                foreach (int nb in Terrain.VtxVerticesItr(v)) zs.Add(Terrain.GetVertex(nb).z);
                zs.Sort();
                double med = zs.Count == 0 ? 0 : zs[zs.Count / 2];
                return Math.Abs(Terrain.GetVertex(v).z - med);
            };
            double da = dev(va), db = dev(vb);
            return (da > db || (da == db && va < vb)) ? va : vb;
        }

        /// <summary> (tests) p lies on the segment (a, b) up to 64 ulps of its coordinates (2^-46 of their magnitude): see certify </summary>
        internal static bool OnEdgeUpToRounding(Vector3d a, Vector3d b, Vector3d p)
        {
            double tol = Math.Max(a.MaxAbs, b.MaxAbs) * 1.4210854715202004e-14;
            return new Segment3d(a, b).DistanceSquared(p) <= tol * tol;
        }

        static bool positive_finite(double x)
        {
            return x > 0 && double.IsInfinity(x) == false;
        }

        // (the splits near a vertex that is not finite would never end: an edge to it never gets short)
        bool terrain_finite()
        {
            // (vertices without triangles do not count: they are not part of the surface)
            foreach (int tid in Terrain.TriangleIndices()) {
                Index3i t = Terrain.GetTriangle(tid);
                for (int j = 0; j < 3; ++j) {
                    Vector3d p = Terrain.GetVertex(t[j]);
                    if (MathUtil.IsFinite(p.x) == false || MathUtil.IsFinite(p.y) == false || MathUtil.IsFinite(p.z) == false) return false;
                }
            }
            return true;
        }

        // Segments: an infinite length
        // would need about 2^31 densification steps, and their positions would be NaN.
        bool sources_finite()
        {
            foreach (Vector3d p in SourcePoints)
                if (p.IsFinite == false) return false;
            if (polyLines != null)
                foreach (var line in polyLines)
                    for (int i = 0; i < line.Count; ++i) {
                        if (line[i].IsFinite == false) return false;
                        if (i > 0 && MathUtil.IsFinite(line[i - 1].Distance(line[i])) == false) return false;
                    }
            return true;
        }


        // horizontal distance to the source segments (single points are degenerate segments)
        List<Segment2d> segments;
        List<Segment3d> segments3;
        PointHashGrid2d<int> segmentGrid;
        double maxSegLength;

        void build_segments()
        {
            segments = new List<Segment2d>();
            segments3 = new List<Segment3d>();
            var lines = new List<List<Vector3d>>();
            if (polyLines != null) lines.AddRange(polyLines);
            foreach (Vector3d p in SourcePoints) lines.Add(new List<Vector3d>() { p });
            maxSegLength = 0;
            foreach (var line in lines) {
                if (line.Count == 1) { segments.Add(new Segment2d(line[0].xy, line[0].xy)); segments3.Add(new Segment3d(line[0], line[0])); }
                for (int i = 0; i + 1 < line.Count; ++i) {
                    segments.Add(new Segment2d(line[i].xy, line[i + 1].xy));
                    segments3.Add(new Segment3d(line[i], line[i + 1]));
                    maxSegLength = Math.Max(maxSegLength, line[i].xy.Distance(line[i + 1].xy));
                }
            }
            segmentGrid = new PointHashGrid2d<int>(SafetyDistance + 0.5 * maxSegLength + MathUtil.Epsilon, -1);
            for (int k = 0; k < segments.Count; ++k)
                segmentGrid.InsertPointUnsafe(k, segments[k].Center);
        }

        // horizontal distance to the nearest source segment if it is at most radius, else MaxValue
        double horizontal_distance(Vector2d q, double radius)
        {
            // segments are binned by their midpoint, their points are within half their length of it
            var near = segmentGrid.FindNearestInRadius(q, radius + 0.5 * maxSegLength + MathUtil.Epsilon,
                (k) => Math.Sqrt(segments[k].DistanceSquared(q)));
            return (near.Key >= 0 && near.Value <= radius) ? near.Value : double.MaxValue;
        }

        // straight 3D distance to the nearest source segment if it is at most radius, else MaxValue (at
        // least the horizontal one, so the segments are found as in horizontal_distance)
        double distance_3d(Vector3d q, double radius)
        {
            var near = segmentGrid.FindNearestInRadius(q.xy, radius + 0.5 * maxSegLength + MathUtil.Epsilon,
                (k) => Math.Sqrt(segments3[k].DistanceSquared(q)));
            return (near.Key >= 0 && near.Value <= radius) ? near.Value : double.MaxValue;
        }

        // Split the edges that come within reach of the sources until they are at most maxLength long. Splits at edge
        // midpoints do not change the surface. The reach is measured in the metric of the mode's field: horizontally
        // (Horizontal, AlongSurface), in 3D (Guaranteed, its level is a 3D distance, #2037). This is what bounds the chords of
        // the line (see compute_horizontal): every edge with a point within reach is split, and with marginRule a longer edge AB
        // is split also where the margins of its ends beyond reach, d(A) - reach + d(B) - reach, add up to at most |AB| (in the
        // same metric; d clamped at reach + |AB|): an edge that stays longer then has margins of more than its length.
        // longestFirst (Horizontal, Guaranteed; #2044): the edges are split in the order of their 3D length, the longest first (ties: the
        // exact double length, then the smaller edge id), not in the order of a queue. Whether an edge is split depends on its ends only,
        // so the order changes the triangles, not the rule: the splits of a queue cut a long edge's triangles again and again from its
        // side (needles, and many more triangles and graph nodes for certify); in length order an edge is split only when no longer edge
        // waits for a split. This is the longest-edge order of Rivara (1984) without its angle bound: an edge outside the reach is never
        // split, so a triangle at the border of the refined zone can be split at an edge that is not its longest (and its new median can
        // be longer than the split edge); the bound is not claimed, the gain is measured (benchmarks/TerrainSafetySlope)
        DMesh3 refine_near_sources(double maxLength, double reach, bool reach3d = false, bool marginRule = false, bool longestFirst = false)
        {
            MarginRuleSplits = 0;
            DMesh3 mesh = new DMesh3(Terrain);
            var queue = longestFirst ? null : new Queue<int>();
            var heap = longestFirst ? new MinHeap() : null;
            Action<int> push = (e) => {
                if (!longestFirst) { queue.Enqueue(e); return; }
                Index2i v = mesh.GetEdgeV(e);
                heap.Enqueue(e, -mesh.GetVertex(v.a).Distance(mesh.GetVertex(v.b)));
            };
            foreach (int e in mesh.EdgeIndices()) push(e);
            while (longestFirst ? heap.Count > 0 : queue.Count > 0) {
                // (every entry is current: an edge is split only when its own entry is taken, and the edges a split makes or shortens are pushed with
                // their new lengths)
                int eid; double key;
                if (longestFirst) heap.TryDequeue(out eid, out key); else eid = queue.Dequeue();
                if (mesh.IsEdge(eid) == false) continue;
                Index2i ev = mesh.GetEdgeV(eid);
                Vector3d a = mesh.GetVertex(ev.a), b = mesh.GetVertex(ev.b);
                double len = a.Distance(b);
                if (len <= maxLength) continue;
                // lower bound of the edge's distance: midpoint distance minus half the length
                bool in3d = reach3d && ReachHorizontalInGuaranteed == false;
                // the length in the metric of the mode (xy: Horizontal, AlongSurface; 3D: Guaranteed) and the midpoint distance, queried
                // to reach + that length (the margin rule below needs that much; beyond it neither test can split)
                double l = in3d ? len : a.xy.Distance(b.xy), far = reach + l;
                double dm = in3d ? distance_3d(0.5 * (a + b), far) : horizontal_distance(0.5 * (a.xy + b.xy), far);
                bool split = dm <= reach + 0.5 * l;
                // the margins of the ends: a distance to several sources (a polyline, several crests) is not convex, and the midpoint
                // test alone does not bound them (#2037); the distance is 1-Lipschitz, which the chord bound needs. Only for an edge
                // longer than maxLength in the metric (a shorter one is within the bound as it is), and only where it can fire:
                // margins of at most l put the midpoint within reach + l (d(M) <= (d(A) + d(B)) / 2 + l / 2)
                if (!split && marginRule && SkipMarginRule == false && l > maxLength && dm <= far) {
                    double da = Math.Min(in3d ? distance_3d(a, far) : horizontal_distance(a.xy, far), far);
                    double db = Math.Min(in3d ? distance_3d(b, far) : horizontal_distance(b.xy, far), far);
                    if ((da - reach) + (db - reach) <= l) { split = true; MarginRuleSplits++; }
                }
                if (!split) continue;
                DMesh3.EdgeSplitInfo info;
                if (mesh.SplitEdge(eid, out info) != MeshResult.Ok) continue;
                push(eid); push(info.eNewBN); push(info.eNewCN);
                if (info.eNewDN >= 0) push(info.eNewDN);
            }
            return mesh;
        }

        bool compute_horizontal()
        {
            Lines.Clear();
            build_segments();
            if (segments.Count == 0) return fail(Statuses.InvalidInput, "no sources");
            if (!(tol > 0)) return fail(Statuses.InvalidInput, "Tolerance must be positive (Horizontal)");
            // the line points are exact on the edges; between them a chord of an arc of radius
            // SafetyDistance (around convex corners and line ends) lies inside it by its sagitta, which is at most
            // Tolerance for a chord of up to 2 sqrt(Tolerance (2 SafetyDistance - Tolerance)) (exact, not the first-order
            // len^2 / (8 SafetyDistance), which let a chord of that length go Tolerance^2 / (2 SafetyDistance) further, and
            // 0.134 SafetyDistance where the cap below applied for a Tolerance above SafetyDistance / 8); a chord inside a
            // triangle crossed by the line, V inside and A, B outside, is at most that length (#2037): VA and VB have a point at
            // distance SafetyDistance, so they are split down to it; if AB is too (or is no longer), |PQ| <= max(|VA|, |VB|, |AB|)
            // (in Horizontal mode the lengths in xy: the split length is the 3D one, at least the xy one);
            // if AB is longer and not split, the margins of A and B beyond the distance add up to more than |AB| (the refinement
            // splits it otherwise, refine_near_sources), and the distance to any set of sources is 1-Lipschitz, so |PA| >= the margin
            // of A, |QB| >= that of B: |PQ| <= |VA| + |VB| - |PA| - |QB| < 2 maxLength - |AB| < maxLength. The sagitta bound holds
            // for the distance to any union of convex sources. An edge whose split fails (SplitEdge) stays long, outside this
            // argument (Guaranteed mode refuses a line inside the distance). The edges are split to that length, and at most to
            // SafetyDistance (a chord of SafetyDistance has a sagitta of 0.134 SafetyDistance, below a Tolerance from SafetyDistance on)
            double maxLength = MaxChordLength(SafetyDistance, tol);
            if (has_outliers(SafetyDistance) || refinement_too_large(SafetyDistance, maxLength))
                return false;
            RefinedTerrain = refine_near_sources(maxLength, SafetyDistance, marginRule: true, longestFirst: !RefineInQueueOrder);
            double D = SafetyDistance;
            Func<Vector3d, double> field = (p) => Math.Min(horizontal_distance(p.xy, 2 * D), 2 * D) - D;
            var iso = new MeshIsoCurves(RefinedTerrain, field) {
                RootMode = MeshIsoCurves.RootfindingModes.Bisection, RootModeSteps = 40, WantGraphEdgeInfo = true
            };
            iso.Compute();
            drop_touching_edges(iso, field);
            chain_graph(iso.Graph);
            return true;
        }

        /// <summary> (tests) the reach of the refinement in Guaranteed mode measured horizontally, as before #2037: the seam that reaches the safe-side guard </summary>
        internal bool ReachHorizontalInGuaranteed;
        /// <summary> (tests, measurements) the margin rule of the refinement off, as before #2037; and the splits it made in the last refinement </summary>
        internal bool SkipMarginRule;
        internal int MarginRuleSplits;
        /// <summary> (tests, measurements) the refinement of Horizontal and Guaranteed mode in the queue order of before #2044 </summary>
        internal bool RefineInQueueOrder;
        /// <summary> (tests, measurements) the relaxations of the last Compute's certificate </summary>
        internal long CertifyRelaxations;
        // the most seeds a pass of certify makes (one per step of the densified source lines and per source point; a seed whose triangle is not
        // found is skipped), set before the first pass
        double seedBound;
        /// <summary> (tests) build the certificate's AABB tree in every pass, as before #2068: the tree is the same in every pass and is built once </summary>
        internal bool RebuildCertifyTreePerPassForTests;
        /// <summary> (tests, measurements) the certificate on RefinedTerrain, as before #2068; and the mesh it ran on and the time of building M </summary>
        internal bool CertifyOnRefinedTerrainForTests;
        /// <summary> (tests) a smaller radius of the certificate mesh, so that it does not cover the lines: their points get no bound (+infinity) </summary>
        internal double CertificateMeshRadiusForTests;
        /// <summary> (tests) no second run on the refined terrain where the certificate mesh did not certify </summary>
        internal bool SkipRefinedTerrainFallbackForTests;
        internal DMesh3 CertificateMesh;
        internal double CertificateMeshMilliseconds;

        // The certificate mesh M (#2068): the triangles of Terrain within radius (3D) of the sources, each triangulated in its own plane: its edges
        // divided uniformly into ceil(len / h) parts (Lerp from the lower vertex id, so both triangles of an edge get the same points, bit for
        // bit), a triangular lattice of spacing h inside (points at least h / 2 from the edges), constrained Delaunay of that ring and those
        // points (exact predicates, deterministic). M is a conforming subdivision of those triangles of Terrain: every point lies on its terrain
        // triangle (up to the rounding of Lerp and of the lift a + x e1 + y e2, as the Steiner points of certify), shared edges have the same
        // vertices, and each CDT stays inside its ring. So M is the same surface as Terrain and RefinedTerrain there, and the argument of
        // certify holds on it unchanged: a graph edge is a segment inside one convex triangle of M, a path on the surface; the seed's closest
        // point and a line point's location are points of the same surface (see certify and docs: issue #2068, the proof note). Triangles
        // farther than radius cannot hold a node within certify's cutoff (U is at least the 3D distance), so they are left out: fewer paths, an
        // upper bound still. Null (the certificate then runs on RefinedTerrain) where a triangle of Terrain is degenerate or its CDT fails.
        // Under a scaling by 2^k every step scales exactly (the counts ceil(len / h), the unit frame, the lattice in units of h, the exact CDT)
        DMesh3 build_certificate_mesh(double h, double radius)
        {
            try {
                return build_certificate_mesh_or_throw(h, radius);
            } catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is CertificateMeshException) {
                return null;
            }
        }
        sealed class CertificateMeshException : Exception { public CertificateMeshException(string m) : base(m) { } }

        DMesh3 build_certificate_mesh_or_throw(double h, double radius)
        {
            DMesh3 T0 = Terrain;
            var M = new DMesh3();
            var vmap = new Dictionary<int, int>();
            var emap = new Dictionary<int, int[]>();
            Func<int, int> vert = (v) => { int id; if (!vmap.TryGetValue(v, out id)) { id = M.AppendVertex(T0.GetVertex(v)); vmap[v] = id; } return id; };
            Func<int, int[]> edgePoints = (e) => {
                int[] pts;
                if (emap.TryGetValue(e, out pts)) return pts;
                Index2i ev = T0.GetEdgeV(e);
                int u = Math.Min(ev.a, ev.b), w = Math.Max(ev.a, ev.b);
                Vector3d A = T0.GetVertex(u), B = T0.GetVertex(w);
                int n = Math.Max(1, MathUtil.ToIntSaturating(Math.Ceiling(A.Distance(B) / h)));
                pts = new int[n + 1];
                pts[0] = vert(u); pts[n] = vert(w);
                for (int i = 1; i < n; ++i) pts[i] = M.AppendVertex(Vector3d.Lerp(A, B, (double)i / n));
                emap[e] = pts;
                return pts;
            };
            // the terrain triangles within radius: a box query per source piece (near_triangles), not every triangle against every source
            List<int> near = near_triangles(T0, new DMeshAABBTree3(T0, true), radius);
            // whole terrain triangles are meshed at spacing h: a terrain of large triangles (a few big flat ones) or of long thin ones would give far
            // more triangles than the refined terrain, which is split near the sources only; then the certificate runs on the refined terrain.
            // The estimate per triangle: a triangulation of nb boundary and ni inner points has 2 ni + nb - 2 triangles; nb = the sum of ceil(len / h)
            // over the edges, ni = the lattice points (one per 0.866 h^2) in the triangle inset by h/2, which is the triangle scaled by
            // (1 - h / (2 r)), r its inradius. A thin triangle (a needle) has no inner points but many boundary points: they count
            CertificateLatticeCandidates = 0;
            double estimate = 0;
            foreach (int t in near) {
                Index3i tv = T0.GetTriangle(t);
                Vector3d a = T0.GetVertex(tv.a), b = T0.GetVertex(tv.b), c = T0.GetVertex(tv.c);
                double lab = a.Distance(b), lbc = b.Distance(c), lca = c.Distance(a), area = T0.GetTriArea(t);
                double r = 2 * area / (lab + lbc + lca), f = r > 0 ? Math.Max(0, 1 - h / (2 * r)) : 0;      // (a degenerate triangle: no inner points)
                estimate += 2 * f * f * (area / h) / h / 0.8660254037844386 + Math.Ceiling(lab / h) + Math.Ceiling(lbc / h) + Math.Ceiling(lca / h);
            }
            if (!(estimate <= RefinedTerrain.TriangleCount)) return null;
            foreach (int t in near) {
                Index3i tv = T0.GetTriangle(t);
                Vector3d a = T0.GetVertex(tv.a), b = T0.GetVertex(tv.b), c = T0.GetVertex(tv.c);
                // (a degenerate terrain triangle is left out: fewer paths, a bound still; a line point on it lies on its edges, the edges of its
                // neighbours, or gets no bound)
                double lab = (b - a).Length, lac = (c - a).Length;
                if (!((b - a).Cross(c - a).Length > 1e-12 * lab * lac)) continue;
                // the boundary, counterclockwise a -> b -> c, as global ids
                var ring = new List<int>();
                int[] vs = { tv.a, tv.b, tv.c };
                for (int k = 0; k < 3; ++k) {
                    int v0 = vs[k], v1 = vs[(k + 1) % 3];
                    int e = T0.FindEdge(v0, v1);
                    int[] pts = edgePoints(e);
                    bool forward = Math.Min(v0, v1) == v0;
                    for (int i = 0; i < pts.Length - 1; ++i) ring.Add(forward ? pts[i] : pts[pts.Length - 1 - i]);
                }
                // (the unit frame by exact divisions, not Normalized, whose absolute epsilon would fail at small scales)
                Vector3d e1 = (b - a) / lab, o = (c - a) - (c - a).Dot(e1) * e1;
                Vector3d e2 = o / o.Length;
                Func<Vector3d, Vector2d> to2 = (P) => new Vector2d((P - a).Dot(e1), (P - a).Dot(e2));
                var input = new ConstrainedMesh2Input();
                var ids = new List<int>();
                foreach (int g in ring) { input.Points.Add(to2(M.GetVertex(g))); ids.Add(g); }
                input.Rings.Add(new Mesh2Ring(Enumerable.Range(0, ring.Count).ToArray(), false, 1));
                Vector2d A2 = to2(a), B2 = to2(b), C2 = to2(c);
                Func<Vector2d, Vector2d, Vector2d, double> dline = (P, U, W) => { Vector2d d = W - U; return Math.Abs(d.x * (P.y - U.y) - d.y * (P.x - U.x)) / d.Length; };
                // the rows of the lattice, each clipped to the triangle's x-interval at its height (A2 = 0, B2 on the x axis up to rounding, C2.y > 0):
                // a scan of the bounding box visited about (bounding box / area) more candidates on a needle. The inside test and the margin below
                // decide, so the points are those of the scan of the bounding box; the index of slack on each side is defensive (an accepted point
                // lies at least h/2 from every edge, far more than the rounding of the interval). Long indices (no wrap)
                double ymax = C2.y, dy = h * 0.8660254037844386;
                int interior0 = ids.Count;
                for (long j = 1; j * dy < ymax; ++j) {
                    double y = j * dy, off = (j % 2 == 1) ? 0.5 * h : 0;
                    double xl = C2.x * (y / C2.y), xr = B2.x + (C2.x - B2.x) * (y / C2.y);
                    long i0 = (long)Math.Floor((Math.Min(xl, xr) - off) / h) - 1, i1 = (long)Math.Ceiling((Math.Max(xl, xr) - off) / h) + 1;
                    for (long i = i0; i <= i1; ++i) {
                        ++CertificateLatticeCandidates;
                        var P = new Vector2d(i * h + off, y);
                        double s1 = (B2 - A2).Perp.Dot(P - A2), s2 = (C2 - B2).Perp.Dot(P - B2), s3 = (A2 - C2).Perp.Dot(P - C2);
                        bool inside = (s1 <= 0 && s2 <= 0 && s3 <= 0) || (s1 >= 0 && s2 >= 0 && s3 >= 0);
                        if (!inside) continue;
                        if (dline(P, A2, B2) < 0.5 * h || dline(P, B2, C2) < 0.5 * h || dline(P, C2, A2) < 0.5 * h) continue;
                        input.Points.Add(P);
                        ids.Add(M.AppendVertex(a + P.x * e1 + P.y * e2));
                    }
                }
                var res = new ConstrainedDelaunayMesh2().Compute(input);
                if (res.Status != Triangulation2Status.Success) throw new CertificateMeshException("certificate mesh: " + res.FailureDetail);
                var cm = res.Mesh;
                var outToGlobal = new int[cm.Vertices.Count];
                for (int k = 0; k < outToGlobal.Length; ++k) outToGlobal[k] = -1;
                for (int k = 0; k < cm.InputCount; ++k) outToGlobal[cm.InputToVertex[k]] = ids[k];
                foreach (Index3i ct in cm.Triangles) {
                    if (outToGlobal[ct.a] < 0 || outToGlobal[ct.b] < 0 || outToGlobal[ct.c] < 0) throw new CertificateMeshException("certificate mesh: a new vertex");
                    if (M.AppendTriangle(outToGlobal[ct.a], outToGlobal[ct.b], outToGlobal[ct.c]) < 0) throw new CertificateMeshException("certificate mesh: a triangle not appended");
                }
            }
            if (M.TriangleCount == 0) throw new CertificateMeshException("certificate mesh: no terrain triangle within reach");
            return M;
        }
        /// <summary> (tests) the lattice points the last certificate mesh build tested (its work on the insides of the triangles) </summary>
        internal long CertificateLatticeCandidates;
        /// <summary> (tests) the triangles within reach of the certificate's passes, the T of relaxation_bound, of the last Compute </summary>
        internal int ReachableTriangles;

        /// <summary>
        /// the longest chord of a circle of radius d whose sagitta (the distance of its middle inside the circle) is at most tol,
        /// and at most d: 2 sqrt(tol (2 d - tol)) below d, d from tol = d on (+infinity: d); the edge length the Horizontal mode refines to
        /// </summary>
        internal static double MaxChordLength(double d, double tol)
        {
            if (!(tol < d)) return d;
            // in units of d: no underflow or overflow of tol (2 d - tol) at extreme scales, and exact under a scaling by 2^k
            double t = tol / d;
            return d * Math.Min(2 * Math.Sqrt(t * (2 - t)), 1);
        }

        bool compute_guaranteed()
        {
            build_segments();
            if (segments.Count == 0) return fail(Statuses.InvalidInput, "no sources");
            if (positive_finite(tol) == false) return fail(Statuses.InvalidInput, "Tolerance must be positive and finite (Guaranteed)");
            if (!(excessTol > 0)) return fail(Statuses.InvalidInput, "ExcessTolerance must be positive (Guaranteed)");
            if (!(MaxCertifyRelaxations >= 0)) return fail(Statuses.InvalidInput, "MaxCertifyRelaxations must not be NaN or negative (Guaranteed)");
            // as Horizontal, with the 3D distance (a lower bound of the distance along the terrain); the
            // chords between the line points lie at most Tolerance inside the level, so outside SafetyDistance
            // (the exact chord length, #2028: the first-order sqrt(8 level tol) let them dip below it)
            double level = SafetyDistance + tol;
            // (a sagitta 1e-6 Tolerances short of the Tolerance: the chords of the full length reach the level - Tolerance = SafetyDistance
            // exactly, and the rounding of the line points must not put a correct line inside it, which the guard below refuses)
            double maxLength = MaxChordLength(level, tol * (1 - 1e-6));
            if (has_outliers(level))
                return false;
            if (refinement_too_large(level, maxLength))
                return false;
            if (!(source_steps(0.25 * maxLength) <= MaxCertifySteps))
                return fail(Statuses.TooLarge, "the certificate would need more than MaxCertifySteps steps along the sources");
            MinLineDistance = double.MaxValue;
            RefinedTerrain = refine_near_sources(maxLength, level, reach3d: true, marginRule: true, longestFirst: !RefineInQueueOrder);
            Func<Vector3d, double> field = (p) => Math.Min(distance_3d(p, 2 * level), 2 * level) - level;
            var iso = new MeshIsoCurves(RefinedTerrain, field) {
                RootMode = MeshIsoCurves.RootfindingModes.Bisection, RootModeSteps = 40, WantGraphEdgeInfo = true
            };
            iso.Compute();
            drop_touching_edges(iso, field);
            chain_graph(iso.Graph);
            // (only now are the lines known)
            if (!(certify_samples() <= MaxCertifySteps)) {
                clear_outputs();
                return fail(Statuses.TooLarge, "the certificate would need more than MaxCertifySteps samples along the lines");
            }
            // safe side, for the whole line: the smallest 3D distance of its segments to the sources (exact)
            foreach (var line in Lines)
                for (int i = 0; i + 1 < line.Count; ++i)
                    MinLineDistance = Math.Min(MinLineDistance, segment_distance_3d(line[i], line[i + 1], 2 * level));
            // the safe side is the promise of this mode, also without the certificate: a line inside SafetyDistance is refused,
            // whatever RequireCertified says (the refinement makes it unreachable, #2037; this guards the invariant). The lines
            // stay, for inspection
            if (!(MinLineDistance >= SafetyDistance)) {
                set_nothing_bounded();
                return fail(Statuses.NotCertified, "a line lies inside SafetyDistance (MinLineDistance " + MinLineDistance.ToString("R", CultureInfo.InvariantCulture)
                    + " < " + SafetyDistance.ToString("R", CultureInfo.InvariantCulture) + "): the safe side of Guaranteed mode does not hold (an internal error)");
            }
            // excess: upper bounds of the distance along the terrain, for the whole lines. The graph paths
            // zigzag (eg 0.4 m too long on flat ground with 3 points per edge, where the line lies 0.01 m
            // beyond the distance): more points per edge while not certified
            // the graph has MaxVertexID + MaxEdgeID * S nodes: counted in double (the int sum overflowed for a large SteinerPoints and threw,
            // Failed instead of TooLarge, #1786); a doubling that would exceed MaxCertifySteps nodes is not made
            // the certificate's graph runs on a well-shaped subdivision of the terrain near the sources (#2068), not on RefinedTerrain:
            // the same surface (see build_certificate_mesh), so its paths bound the same distance; R is made of slivers on steep
            // terrain (3.0M triangles at slope 100, a median smallest angle of 4.6 degrees), whose graph needed many more points and passes
            var swM = System.Diagnostics.Stopwatch.StartNew();
            DMesh3 certMesh = CertifyOnRefinedTerrainForTests ? null : build_certificate_mesh(maxLength, CertificateMeshRadiusForTests > 0 ? CertificateMeshRadiusForTests : SafetyDistance + 2 * excessTol + 2 * maxLength);
            CertificateMeshMilliseconds = swM.Elapsed.TotalMilliseconds;
            CertificateMesh = certMesh ?? RefinedTerrain;
            certMesh = CertificateMesh;
            Func<int, bool> fits = (S) => (double)certMesh.MaxVertexID + (double)certMesh.MaxEdgeID * S <= MaxCertifySteps;
            int S0 = Math.Max(1, SteinerPoints);
            if (!fits(S0)) {
                clear_outputs();
                return fail(Statuses.TooLarge, "SteinerPoints " + S0 + " would give more than MaxCertifySteps graph nodes");
            }
            // the work of the passes is bounded too (#2044, #2068): a pass, the first one included, is not made when the relaxations so far plus the
            // most it can make (relaxation_bound) would exceed MaxCertifyRelaxations; the result then stays uncertified (Success, or NotCertified
            // with RequireCertified). Without a first pass nothing is bounded: every line point uncertified, the excess +infinity
            CertifyRelaxations = 0; CertifyBudgetExhausted = false;
            // (an empty polyline counts one seed it does not make: an over-count, safe for a bound)
            seedBound = source_steps(0.25 * maxLength) + (polyLines != null ? polyLines.Count : 0) + SourcePoints.Count;
            // the passes on one mesh (the budget counts the relaxations of every mesh the certificate ran on)
            // (a second mesh whose first pass the budget does not allow keeps the result of the first mesh)
            var mMaxByS = new Dictionary<int, double>();
            var mUncertByS = new Dictionary<int, int>();
            Action<DMesh3, bool> run = (mesh, second) => {
                Func<int, bool> fitsMesh = (S) => (double)mesh.MaxVertexID + (double)mesh.MaxEdgeID * S <= MaxCertifySteps;
                // (one tree for every pass and for the count of the triangles a pass can reach: it depends on the mesh only)
                var tree = new DMeshAABBTree3(mesh, true);
                int reach = reachable_triangles(mesh, tree, SafetyDistance + 2 * excessTol + maxLength);
                int reachBefore = ReachableTriangles;
                ReachableTriangles = reach;
                if (!(CertifyRelaxations + relaxation_bound(S0) <= MaxCertifyRelaxations)) {
                    CertifyBudgetExhausted = true;
                    if (second) ReachableTriangles = reachBefore;
                    else set_nothing_bounded();
                    return;
                }
                CertificateMesh = mesh;
                for (int S = S0; ; S *= 2) {
                    certify(mesh, maxLength, S, RebuildCertifyTreePerPassForTests ? new DMeshAABBTree3(mesh, true) : tree);
                    if (!second) { mMaxByS[S] = MaxExcess; mUncertByS[S] = UncertifiedSegments; }
                    if (Certified || 2L * S > MaxSteinerPoints || !fitsMesh(2 * S)) break;
                    // Heuristic (#2101): on steep terrain RefinedTerrain has slivers and is already worse than M at the
                    // same Steiner density (e.g. slope 30 at S=3: 0.294 vs 0.188); stop doubling the fallback instead of
                    // spending S=6,12 on a sliver graph whose result will be discarded. Do not stop while M's MaxExcess
                    // at S is +Infinity (clamped at cutoff): the comparison says nothing there even if R has slightly
                    // more uncertified segments at S.
                    if (second && mMaxByS.TryGetValue(S, out double mMaxAtS)
                        && MathUtil.IsFinite(mMaxAtS)
                        && !(MaxExcess < mMaxAtS) && UncertifiedSegments >= mUncertByS[S]) break;
                    if (!(CertifyRelaxations + relaxation_bound(2 * S) <= MaxCertifyRelaxations)) { CertifyBudgetExhausted = true; break; }
                }
            };
            run(certMesh, false);
            // the certificate mesh can certify less than the refined terrain at a tight ExcessTolerance (its triangles are larger where the
            // refined terrain is split near the sources: a coarser graph at the same points per edge): if M did not certify and the budget did
            // not stop it, the certificate runs again on the refined terrain, and that result is reported (#2068)
            // R's result replaces M's only if it is certified or better (fewer uncertified segments, or as many and a lower MaxExcess): a budget
            // can stop R's doubling below the points M reached, and its coarser result must not replace a better one
            bool secondRunStopped = false;
            if (!Certified && !CertifyBudgetExhausted && !ReferenceEquals(certMesh, RefinedTerrain) && !SkipRefinedTerrainFallbackForTests
                && (double)RefinedTerrain.MaxVertexID + (double)RefinedTerrain.MaxEdgeID * S0 <= MaxCertifySteps) {
                var mExcess = Excess.Select(e => e.ToList()).ToList();
                double mMax = MaxExcess;
                int mUncertified = UncertifiedSegments, mUsed = UsedSteinerPoints, mReach = ReachableTriangles;
                run(RefinedTerrain, true);
                secondRunStopped = CertifyBudgetExhausted;
                if (!Certified && ReferenceEquals(CertificateMesh, RefinedTerrain)
                    && !(UncertifiedSegments < mUncertified || (UncertifiedSegments == mUncertified && MaxExcess < mMax))) {
                    Excess.Clear(); Excess.AddRange(mExcess);
                    MaxExcess = mMax; UncertifiedSegments = mUncertified; UsedSteinerPoints = mUsed; ReachableTriangles = mReach;
                    CertificateMesh = certMesh;
                }
            }
            // (MinLineDistance >= SafetyDistance here: the guard above)
            if (Certified == false && RequireCertified)
                fail(Statuses.NotCertified, "a line point is not certified (RequireCertified): MaxExcess " + MaxExcess + " above ExcessTolerance"
                    + (secondRunStopped ? " (the certificate's work budget stopped its second run, on the refined terrain)"
                    : CertifyBudgetExhausted ? (UsedSteinerPoints == 0 ? " (the certificate's work budget would be exceeded by its first pass)"
                        : " (the certificate's work budget ran out at SteinerPoints " + UsedSteinerPoints + ")") : ""));
            return Certified || RequireCertified == false;
        }

        // (nothing is bounded: every line point uncertified, the excess unknown)
        void set_nothing_bounded()
        {
            Excess.Clear();
            foreach (var line in Lines) Excess.Add(Enumerable.Repeat(double.PositiveInfinity, line.Count).ToList());
            MaxExcess = double.PositiveInfinity;
            UncertifiedSegments = Lines.Sum(l => Math.Max(0, l.Count - 1));
        }

        // the most relaxations a pass of certify with S points per edge makes: a node is settled once and relaxes the 3 + 3 S nodes of each
        // triangle it lies on. A settled node has U <= cutoff, and U is at least its 3D distance to a source sample (a straight path from it),
        // so it lies on a triangle within 3D distance cutoff of the sources (ReachableTriangles, T). Their vertices lie on at most 3 T of them, the S
        // points of an edge on its (at most 2) triangles, at most 3 T S in all: 9 T (1 + S)^2, and the seeds, 3 (1 + S) each (at most
        // seedBound: the same points for every S)
        internal double relaxation_bound(int S)
        {
            return 9.0 * ReachableTriangles * (1.0 + S) * (1.0 + S) + 3.0 * (1.0 + S) * seedBound;
        }

        // the triangles of m within 3D distance cutoff of the source segments and points, counted once each: a box query per source in the tree,
        // then the exact distance in a frame centred on the source (no cancellation at large coordinates), with a margin of 1e-6 of the cutoff
        // and the segment's length: it only absorbs rounding (of the distance and of the pieces below) and only counts more; the count bounds
        // the work budget, not the certificate. A segment is queried in pieces of at most cutoff: the box of a long diagonal segment covers
        // about its length squared of terrain
        int reachable_triangles(DMesh3 m, DMeshAABBTree3 tree, double cutoff)
        {
            return near_triangles(m, tree, cutoff).Count;
        }

        // the triangles of m within 3D distance cutoff of the sources (see reachable_triangles), in ascending order of their ids
        List<int> near_triangles(DMesh3 m, DMeshAABBTree3 tree, double cutoff)
        {
            var seen = new bool[m.MaxTriangleID];
            var ids = new List<int>();
            Action<Vector3d, Vector3d, double> visit = (p0, p1, r) => {
                var box = new AxisAlignedBox3d(p0); box.Contain(p1); box.Expand(r);
                var traversal = new DMeshAABBTree3.TreeTraversal() {
                    NextBoxDF = (b, depth) => b.Intersects(box),
                    NextTriangleF = (t) => {
                        if (seen[t]) return;
                        Index3i tv = m.GetTriangle(t);
                        var tri = new Triangle3d(m.GetVertex(tv.a) - p0, m.GetVertex(tv.b) - p0, m.GetVertex(tv.c) - p0);
                        double d;
                        if (p0 == p1) {
                            var dq = new DistPoint3Triangle3(Vector3d.Zero, tri);
                            dq.GetSquared();
                            d = dq.TriangleClosest.Length;
                        } else
                            d = new DistSegment3Triangle3(new Segment3d(Vector3d.Zero, p1 - p0), tri).Get();
                        if (d <= r) { seen[t] = true; ids.Add(t); }
                    }
                };
                tree.DoTraversal(traversal);
            };
            Action<Vector3d, Vector3d> segment = (a, b) => {
                double len = a.Distance(b), r = cutoff + 1e-6 * (cutoff + len);
                int n = (int)Math.Max(1, Math.Min(1 << 20, Math.Ceiling(len / cutoff)));
                for (int i = 0; i < n; ++i)
                    visit(i == 0 ? a : Vector3d.Lerp(a, b, (double)i / n), i + 1 == n ? b : Vector3d.Lerp(a, b, (double)(i + 1) / n), r);
            };
            double rp = cutoff + 1e-6 * cutoff;
            if (polyLines != null)
                foreach (var line in polyLines) {
                    for (int i = 0; i + 1 < line.Count; ++i) segment(line[i], line[i + 1]);
                    if (line.Count == 1) visit(line[0], line[0], rp);
                }
            foreach (Vector3d p in SourcePoints) visit(p, p, rp);
            ids.Sort();
            return ids;
        }

        // samples of one pass of certify along the lines
        double certify_samples()
        {
            double h = excessTol / 8, samples = 0;
            foreach (var line in Lines)
                for (int i = 0; i + 1 < line.Count; ++i)
                    samples += Math.Max(1, Math.Ceiling(line[i].Distance(line[i + 1]) / h));
            return samples;
        }

        // smallest 3D distance of the segment pq to the source segments (if below radius, else MaxValue)
        double segment_distance_3d(Vector3d p, Vector3d q, double radius)
        {
            Vector3d m = 0.5 * (p + q);
            double half = 0.5 * p.Distance(q);
            var near = segmentGrid.FindNearestInRadius(m.xy, radius + half + 0.5 * maxSegLength + MathUtil.Epsilon,
                (k) => segment_segment_distance(p, q, segments3[k].P0, segments3[k].P1));
            return (near.Key >= 0) ? near.Value : double.MaxValue;
        }

        // distance between the segments p1q1 and p2q2 (Ericson, Real-Time Collision Detection 5.1.9)
        static double segment_segment_distance(Vector3d p1, Vector3d q1, Vector3d p2, Vector3d q2)
        {
            Vector3d d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
            double a = d1.Dot(d1), e = d2.Dot(d2), f = d2.Dot(r);
            double s, t;
            if (a <= 1e-300 && e <= 1e-300) return p1.Distance(p2);
            if (a <= 1e-300) {
                s = 0; t = MathUtil.Clamp(f / e, 0, 1);
            } else {
                double c = d1.Dot(r);
                if (e <= 1e-300) {
                    t = 0; s = MathUtil.Clamp(-c / a, 0, 1);
                } else {
                    double b = d1.Dot(d2), denom = a * e - b * b;
                    s = (denom > 0) ? MathUtil.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                    t = (b * s + f) / e;
                    if (t < 0) { t = 0; s = MathUtil.Clamp(-c / a, 0, 1); }
                    else if (t > 1) { t = 1; s = MathUtil.Clamp((b - c) / a, 0, 1); }
                }
            }
            return (p1 + s * d1).Distance(p2 + t * d2);
        }

        // Upper bounds of the distance along the mesh (the refined terrain, same surface): Dijkstra over the
        // vertices and SteinerPoints points on each edge, linked straight through each triangle (paths on
        // the surface), from the densified sources (straight to the nodes of the triangles they lie in).
        // Every line segment lies in one triangle; it is sampled every ExcessTolerance / 8, and between
        // samples a and b (distance h) the bound is (U(a) + U(b) + h) / 2 (the distance is 1-Lipschitz along
        // the surface), so the whole segment is certified.
        void certify(DMesh3 m, double maxLength, int S, DMeshAABBTree3 spatial)
        {
            const double MinNormal = 2.2250738585072014e-308; // 2^-1022
            // (Certified is set at the end: the allocations below can throw, see S26 in ROBUSTNESS_SWEEP.md)
            bool certified = true;
            Excess.Clear(); MaxExcess = 0; UncertifiedSegments = 0;
            UsedSteinerPoints = S;
            int V = m.MaxVertexID;
            int E = m.MaxEdgeID;
            int T = m.MaxTriangleID;
            int N = V + E * S;
            double cutoff = SafetyDistance + 2 * excessTol + maxLength;
            double cutoffUp = ExactInterval.Up(cutoff);
            var U = new double[N];
            for (int k = 0; k < N; ++k) U[k] = double.PositiveInfinity;

            // Cache vertex positions and lazily cache each touched edge's S contiguous Steiner positions,
            // edge-triangle adjacency, and each touched triangle's vertex/edge triples. Uses the exact same
            // Lerp formula as before so every node position and distance is bit-identical.
            var vpos = new Vector3d[V];
            foreach (int vid in m.VertexIndices()) vpos[vid] = m.GetVertex(vid);
            var fracs = new double[S];
            for (int k = 0; k < S; ++k) fracs[k] = (k + 1.0) / (S + 1);
            var edgeOff = new int[E];       // 0 = uncached, otherwise (offset + 1) into edgePos
            var edgeT = new Index2i[E];
            var edgeV = new Index2i[E];
            int edgePosCount = 0;
            int initCap = (int)Math.Min(Math.Max((long)S * 1024, (long)Math.Min(E, 4096) * S), Math.Max(1L, (long)N - V));
            var edgePos = new Vector3d[Math.Max(S, initCap)];
            var triV = new Index3i[T];
            var triE = new Index3i[T];
            var triCached = new bool[T];

            var pq = new IndexedMinHeap(N);
            long relaxations = 0;
            int nodesPerTri = 3 + 3 * S;

            // sources: the densified source lines, projected onto the terrain (+ their distance to it)
            var lines = new List<List<Vector3d>>();
            if (polyLines != null) lines.AddRange(polyLines);
            foreach (Vector3d p in SourcePoints) lines.Add(new List<Vector3d>() { p });
            foreach (var line in lines)
                for (int i = 0; i < line.Count; ++i) {
                    int steps = (i + 1 < line.Count) ? Math.Max(1, MathUtil.ToIntSaturating(Math.Ceiling(line[i].Distance(line[i + 1]) / (0.25 * maxLength)))) : 1;
                    for (int k = 0; k < steps; ++k) {
                        Vector3d s = (i + 1 < line.Count) ? Vector3d.Lerp(line[i], line[i + 1], (double)k / steps) : line[i];
                        // (the radius is a distance to the surface, the same on any subdivision of it: the closest point of the surface does not
                        // depend on its triangles, #2068; a source farther than maxLength from the terrain gets no seed, as before)
                        int tid = spatial.FindNearestTriangle(s, maxLength);
                        if (tid < 0) continue;
                        Vector3d sp = MeshQueries.TriangleDistance(m, tid, s).TriangleClosest;
                        double off = s.Distance(sp);
                        if (!triCached[tid])
                            cache_certify_tri(m, tid, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E, triV, triE, triCached);
                        relaxations += nodesPerTri;
                        Index3i tv = triV[tid], te = triE[tid];
                        for (int j = 0; j < 3; ++j) {
                            int q = tv[j];
                            double d = off + sp.Distance(vpos[q]);
                            if (d < U[q] && d <= cutoff) { U[q] = d; pq.EnqueueOrDecrease(q, d); }
                        }
                        for (int j = 0; j < 3; ++j) {
                            int e = te[j];
                            int qBase = V + e * S, pBase = edgeOff[e] - 1;
                            for (int r = 0; r < S; ++r) {
                                int q = qBase + r;
                                double d = off + sp.Distance(edgePos[pBase + r]);
                                if (d < U[q] && d <= cutoff) { U[q] = d; pq.EnqueueOrDecrease(q, d); }
                            }
                        }
                    }
                }
            var done = new bool[N];
            var incident = new List<int>();
            while (pq.Count > 0) {
                int id; double d;
                pq.TryDequeue(out id, out d);
                if (done[id] || d > U[id]) continue;
                done[id] = true;
                if (d > cutoff) break;
                double maxLim = cutoffUp - d;
                double maxLimUp = maxLim * 1.000000000001;
                double maxLim2 = maxLimUp * maxLimUp;
                if (id < V) {
                    Vector3d vp = vpos[id];
                    double px = vp.x, py = vp.y, pz = vp.z;
                    foreach (int t in m.VtxTrianglesItr(id)) {
                        if (!triCached[t])
                            cache_certify_tri(m, t, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E, triV, triE, triCached);
                        relaxations += nodesPerTri;
                        relax_certify_tri(t, V, S, d, px, py, pz, cutoff, maxLim2, MinNormal, U, vpos, edgeOff, edgePos, triV, triE, pq, -1, -1, -1);
                    }
                } else {
                    int rel = id - V;
                    int e = rel / S;
                    int eOff = edgeOff[e] - 1;
                    if (eOff < 0)
                        eOff = cache_certify_edge(m, e, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E);
                    Vector3d ep = edgePos[eOff + (rel - e * S)];
                    double px = ep.x, py = ep.y, pz = ep.z;
                    Index2i et = edgeT[e];
                    int t0 = et.a;
                    if (!triCached[t0])
                        cache_certify_tri(m, t0, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E, triV, triE, triCached);
                    relaxations += nodesPerTri;
                    relax_certify_tri(t0, V, S, d, px, py, pz, cutoff, maxLim2, MinNormal, U, vpos, edgeOff, edgePos, triV, triE, pq, -1, -1, -1);
                    int t1 = et.b;
                    if (t1 >= 0) {
                        if (!triCached[t1])
                            cache_certify_tri(m, t1, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E, triV, triE, triCached);
                        relaxations += nodesPerTri;
                        // t0 already relaxed edge e and its two endpoint vertices from the exact same (px, py, pz, d)
                        Index2i ev = edgeV[e];
                        relax_certify_tri(t1, V, S, d, px, py, pz, cutoff, maxLim2, MinNormal, U, vpos, edgeOff, edgePos, triV, triE, pq, e, ev.a, ev.b);
                    }
                }
            }
            // a point on the surface: through the triangle it lies in (and the one across the edge it lies on)
            Func<Vector3d, double> bound = (p) => {
                double best = double.PositiveInfinity;
                int tid = spatial.FindNearestTriangle(p);
                if (tid < 0) return best;
                // p must lie on that triangle (up to the rounding of the coordinates, as for the edges below): the straight |p q| is a path
                // on the surface only from a point of the triangle. A point off the mesh (a mesh that does not cover the line, #2068) has no
                // bound here (+infinity, uncertified), not a bound below its distance
                {
                    Index3i tv = m.GetTriangle(tid);
                    Vector3d ta = vpos[tv.a], tb = vpos[tv.b], tc = vpos[tv.c];
                    // (64 ulps of the coordinates, or of the triangle's size over the square of the sine of its smallest angle, whichever is larger:
                    // the closest point of a thin triangle is computed with that error, in its plane)
                    double sin2 = min_sine_squared(ta, tb, tc);
                    double size = Math.Max(ta.Distance(tb), Math.Max(tb.Distance(tc), tc.Distance(ta)));
                    double tol = Math.Max(Math.Max(ta.MaxAbs, Math.Max(tb.MaxAbs, tc.MaxAbs)), sin2 > 0 ? size / sin2 : double.PositiveInfinity) * 1.4210854715202004e-14;
                    // (the distance to the closest point: the squared distance of DistPoint3Triangle3 cancels to about eps |p|^2 for a point in
                    // the plane, 1e-8 here, far above the rounding of the coordinates)
                    var dq = new DistPoint3Triangle3(p, new Triangle3d(ta, tb, tc));
                    dq.GetSquared();
                    if (!(p.DistanceSquared(dq.TriangleClosest) <= tol * tol)) return best;
                }
                incident.Clear();
                incident.Add(tid);
                Index3i te0 = m.GetTriEdges(tid);
                for (int j = 0; j < 3; ++j) {
                    Index2i ev = m.GetEdgeV(te0[j]);
                    // on the edge up to rounding: 64 ulps of the edge's coordinates (2^-46 of their magnitude). Treating a point as off the
                    // edge is safe (the bound then goes through its own triangle only); treating it as on the edge when it is not lets a chord
                    // cut across the fold, below any path on the surface. The tolerance 1e-18 * (1 + |p|^2) was 5.7 mm at UTM coordinates
                    // and made the upper bound up to 7 mm too low there (#1786)
                    if (OnEdgeUpToRounding(vpos[ev.a], vpos[ev.b], p)) {
                        Index2i et = m.GetEdgeT(te0[j]);
                        int other = (et.a == tid) ? et.b : et.a;
                        if (other >= 0) incident.Add(other);
                    }
                }
                for (int ti = 0; ti < incident.Count; ++ti) {
                    int t = incident[ti];
                    if (!triCached[t])
                        cache_certify_tri(m, t, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E, triV, triE, triCached);
                    Index3i tv = triV[t], te = triE[t];
                    for (int j = 0; j < 3; ++j) {
                        int q = tv[j];
                        if (done[q]) best = Math.Min(best, U[q] + p.Distance(vpos[q]));
                    }
                    for (int j = 0; j < 3; ++j) {
                        int e = te[j];
                        int qBase = V + e * S, pBase = edgeOff[e] - 1;
                        for (int r = 0; r < S; ++r) {
                            int q = qBase + r;
                            if (done[q]) best = Math.Min(best, U[q] + p.Distance(edgePos[pBase + r]));
                        }
                    }
                }
                return (best <= cutoff) ? best : double.PositiveInfinity;
            };
            double h = excessTol / 8;
            foreach (var line in Lines) {
                var ex = new List<double>(line.Count);
                double prev = bound(line[0]);
                ex.Add(prev - SafetyDistance);
                for (int i = 0; i + 1 < line.Count; ++i) {
                    int n = Math.Max(1, MathUtil.ToIntSaturating(Math.Ceiling(line[i].Distance(line[i + 1]) / h)));
                    double step = line[i].Distance(line[i + 1]) / n;
                    double segMax = 0;
                    for (int k = 1; k <= n; ++k) {
                        double next = bound(Vector3d.Lerp(line[i], line[i + 1], (double)k / n));
                        segMax = Math.Max(segMax, 0.5 * (prev + next + step) - SafetyDistance);
                        prev = next;
                    }
                    ex.Add(prev - SafetyDistance);
                    MaxExcess = Math.Max(MaxExcess, segMax);
                    if (!(segMax <= excessTol)) {
                        UncertifiedSegments++;
                        certified = false;
                    }
                }
                Excess.Add(ex);
            }
            Certified = certified;
            CertifyRelaxations += relaxations;
        }

        static int cache_certify_edge(DMesh3 m, int e, int S, Vector3d[] vpos, double[] fracs,
            int[] edgeOff, Index2i[] edgeT, Index2i[] edgeV, ref Vector3d[] edgePos, ref int edgePosCount, int E)
        {
            int off1 = edgeOff[e];
            if (off1 != 0) return off1 - 1;
            int off = edgePosCount;
            int need = off + S;
            if (need > edgePos.Length) {
                long cap = Math.Max((long)need, (long)edgePos.Length * 2);
                if (cap > (long)E * S) cap = (long)E * S;
                Array.Resize(ref edgePos, (int)cap);
            }
            Index2i ev = m.GetEdgeV(e);
            edgeV[e] = ev;
            edgeT[e] = m.GetEdgeT(e);
            Vector3d ea = vpos[ev.a], eb = vpos[ev.b];
            for (int k = 0; k < S; ++k)
                edgePos[off + k] = Vector3d.Lerp(ea, eb, fracs[k]);
            edgePosCount = need;
            edgeOff[e] = off + 1;
            return off;
        }

        static void cache_certify_tri(DMesh3 m, int tid, int S, Vector3d[] vpos, double[] fracs,
            int[] edgeOff, Index2i[] edgeT, Index2i[] edgeV, ref Vector3d[] edgePos, ref int edgePosCount, int E,
            Index3i[] triV, Index3i[] triE, bool[] triCached)
        {
            triV[tid] = m.GetTriangle(tid);
            Index3i te = m.GetTriEdges(tid);
            triE[tid] = te;
            if (edgeOff[te.a] == 0) cache_certify_edge(m, te.a, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E);
            if (edgeOff[te.b] == 0) cache_certify_edge(m, te.b, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E);
            if (edgeOff[te.c] == 0) cache_certify_edge(m, te.c, S, vpos, fracs, edgeOff, edgeT, edgeV, ref edgePos, ref edgePosCount, E);
            triCached[tid] = true;
        }

        // Relax all 3 + 3*S nodes of triangle t from settled node (px, py, pz) at distance d,
        // skipping skipEdge and its endpoints (skipV0, skipV1) when already relaxed via the twin triangle.
        // Checking uq <= d subsumes done[q] (every settled node already has U[q] <= d) with one array read.
        static void relax_certify_tri(int t, int V, int S, double d, double px, double py, double pz,
            double cutoff, double maxLim2, double minNormal, double[] U, Vector3d[] vpos,
            int[] edgeOff, Vector3d[] edgePos, Index3i[] triV, Index3i[] triE, IndexedMinHeap pq,
            int skipEdge, int skipV0, int skipV1)
        {
            Index3i tv = triV[t];
            for (int j = 0; j < 3; ++j) {
                int q = tv[j];
                if (q == skipV0 || q == skipV1) continue;
                double uq = U[q];
                if (uq <= d) continue;
                double lim2;
                if (uq < double.PositiveInfinity) {
                    double lim = uq - d;
                    if (!(lim > 0)) continue;
                    double limUp = lim * 1.000000000001;
                    lim2 = limUp * limUp;
                } else {
                    lim2 = maxLim2;
                }
                Vector3d qp = vpos[q];
                double dx = qp.x - px, dy = qp.y - py, dz = qp.z - pz;
                double d2 = dx * dx + dy * dy + dz * dz;
                if (lim2 >= minNormal && d2 > lim2) continue;
                double nd = d + Math.Sqrt(d2);
                if (nd < uq && nd <= cutoff) { U[q] = nd; pq.EnqueueOrDecrease(q, nd); }
            }
            Index3i te = triE[t];
            for (int j = 0; j < 3; ++j) {
                int e = te[j];
                if (e == skipEdge) continue;
                int qBase = V + e * S;
                int pBase = edgeOff[e] - 1;
                for (int r = 0; r < S; ++r) {
                    int q = qBase + r;
                    double uq = U[q];
                    if (uq <= d) continue;
                    double lim2;
                    if (uq < double.PositiveInfinity) {
                        double lim = uq - d;
                        if (!(lim > 0)) continue;
                        double limUp = lim * 1.000000000001;
                        lim2 = limUp * limUp;
                    } else {
                        lim2 = maxLim2;
                    }
                    Vector3d qp = edgePos[pBase + r];
                    double dx = qp.x - px, dy = qp.y - py, dz = qp.z - pz;
                    double d2 = dx * dx + dy * dy + dz * dz;
                    if (lim2 >= minNormal && d2 > lim2) continue;
                    double nd = d + Math.Sqrt(d2);
                    if (nd < uq && nd <= cutoff) { U[q] = nd; pq.EnqueueOrDecrease(q, nd); }
                }
            }
        }

        // the square of the sine of the smallest angle of the triangle abc (0 if degenerate)
        static double min_sine_squared(Vector3d a, Vector3d b, Vector3d c)
        {
            double ab = a.DistanceSquared(b), bc = b.DistanceSquared(c), ca = c.DistanceSquared(a);
            double cross2 = (b - a).Cross(c - a).LengthSquared;       // (4 area^2: sin^2 at a vertex = cross2 / (product of its two sides squared))
            double m = Math.Max(ab * ca, Math.Max(ab * bc, bc * ca));
            return m > 0 ? cross2 / m : 0;
        }

        // 4-ary indexed min-heap of (key, id) with in-place decrease-key (zero duplicate entries) and deterministic
        // tie-breaking by smaller id, matching MinHeap's exact dequeue order. Packing (Key, Id) into one 16-byte
        // struct keeps all four children contiguous in a single 64-byte cache line.
        class IndexedMinHeap
        {
            struct Entry { public double Key; public int Id; }
            Entry[] entries = new Entry[256];
            readonly int[] pos;     // 0 = not in heap, otherwise (heap index + 1)
            int count;
            public IndexedMinHeap(int maxId) { pos = new int[maxId]; }
            public int Count { get { return count; } }
            public void EnqueueOrDecrease(int id, double key)
            {
                int i;
                int p1 = pos[id];
                if (p1 != 0) {
                    i = p1 - 1;
                    if (!(key < entries[i].Key)) return;
                } else {
                    if (count == entries.Length) {
                        long next = Math.Min((long)entries.Length * 2, pos.Length);
                        Array.Resize(ref entries, (int)next);
                    }
                    i = count++;
                }
                while (i > 0) {
                    int p = (i - 1) >> 2;
                    Entry pe = entries[p];
                    if (!(key < pe.Key || (key == pe.Key && id < pe.Id))) break;
                    entries[i] = pe;
                    pos[pe.Id] = i + 1;
                    i = p;
                }
                entries[i] = new Entry { Key = key, Id = id };
                pos[id] = i + 1;
            }
            public bool TryDequeue(out int id, out double key)
            {
                Entry top = entries[0];
                id = top.Id; key = top.Key;
                pos[id] = 0;
                int n = --count;
                if (n > 0) {
                    Entry last = entries[n];
                    double lk = last.Key; int lid = last.Id;
                    int i = 0;
                    while (true) {
                        long c0L = ((long)i << 2) + 1;
                        if (c0L >= n) break;
                        int c0 = (int)c0L;
                        int m = c0;
                        Entry me = entries[c0];
                        int cEnd = (int)Math.Min(c0L + 4, n);
                        for (int c = c0 + 1; c < cEnd; ++c) {
                            Entry ce = entries[c];
                            if (ce.Key < me.Key || (ce.Key == me.Key && ce.Id < me.Id)) { m = c; me = ce; }
                        }
                        if (!(me.Key < lk || (me.Key == lk && me.Id < lid))) break;
                        entries[i] = me;
                        pos[me.Id] = i + 1;
                        i = m;
                    }
                    entries[i] = last;
                    pos[lid] = i + 1;
                }
                return true;
            }
        }

        // binary min-heap of (key, id) with lazy deletion (netstandard2.0 has no PriorityQueue); equal keys by the smaller id, so the order
        // of the dequeued pairs does not depend on the heap's history (the refinement's order; certify's distances do not depend on it)
        class MinHeap
        {
            double[] keys = new double[64];
            int[] ids = new int[64];
            int count;
            public int Count { get { return count; } }
            public void Enqueue(int id, double key)
            {
                if (count == keys.Length) {
                    long next = Math.Min((long)keys.Length * 2, int.MaxValue);
                    Array.Resize(ref keys, (int)next);
                    Array.Resize(ref ids, (int)next);
                }
                int i = count++;
                while (i > 0) {
                    int p = (i - 1) >> 1;
                    double pk = keys[p];
                    if (!(key < pk || (key == pk && id < ids[p]))) break;
                    keys[i] = pk; ids[i] = ids[p];
                    i = p;
                }
                keys[i] = key; ids[i] = id;
            }
            public bool TryDequeue(out int id, out double key)
            {
                id = ids[0]; key = keys[0];
                int n = --count;
                if (n > 0) {
                    double lk = keys[n]; int lid = ids[n];
                    int i = 0;
                    while (true) {
                        long lL = ((long)i << 1) + 1;
                        if (lL >= n) break;
                        int l = (int)lL;
                        int m = l;
                        double mk = keys[l]; int mid = ids[l];
                        long rL = lL + 1;
                        if (rL < n) {
                            int r = (int)rL;
                            double rk = keys[r]; int rid = ids[r];
                            if (rk < mk || (rk == mk && rid < mid)) { m = r; mk = rk; mid = rid; }
                        }
                        if (!(mk < lk || (mk == lk && mid < lid))) break;
                        keys[i] = mk; ids[i] = mid;
                        i = m;
                    }
                    keys[i] = lk; ids[i] = lid;
                }
                return true;
            }
        }

        bool compute_along_surface()
        {
            Lines.Clear();
            // (0 and negative mean the default; a NaN would pass as the default too, +infinity in SafetyMargin
            // as a line out of reach: success with no lines)
            if (MathUtil.IsFinite(EdgeLength) == false || MathUtil.IsFinite(SafetyMargin) == false)
                return fail(Statuses.InvalidInput, "EdgeLength and SafetyMargin must be finite (AlongSurface)");
            double h = (EdgeLength > 0) ? EdgeLength : SafetyDistance / 8;
            if (h <= 0)
                return fail(Statuses.InvalidInput, "the edge length is not positive (AlongSurface)");
            if (has_outliers(3 * SafetyDistance + 2 * h))
                return false;
            if (!(source_steps(0.5 * h) <= MaxSourcePoints))
                return fail(Statuses.TooLarge, "the densified sources would have more than MaxSourcePoints points");
            if (refinement_too_large(3 * SafetyDistance + 2 * h, h))
                return false;

            // source points: densified polylines and the given points
            var pts = new List<Vector3d>(SourcePoints);
            if (polyLines != null)
                foreach (var line in polyLines)
                    for (int i = 0; i + 1 < line.Count || (line.Count == 1 && i == 0); ++i) {
                        Vector3d a = line[i], b = (i + 1 < line.Count) ? line[i + 1] : line[i];
                        int steps = Math.Max(1, MathUtil.ToIntSaturating(Math.Ceiling(a.Distance(b) / (0.5 * h))));
                        for (int k = 0; k <= steps; ++k)
                            pts.Add(Vector3d.Lerp(a, b, (double)k / steps));
                    }
            if (pts.Count == 0)
                return fail(Statuses.InvalidInput, "no sources");

            // only the band within 3 x SafetyDistance of the sources matters (the distance along the
            // surface is at least the straight distance; the margin keeps the band boundary, where the
            // heat method is less accurate, away from the line): cut it out, then remesh it uniformly
            // with the break lines and its boundary kept
            double band = 3 * SafetyDistance + 2 * h;
            // large (survey) triangles near the sources are split first, so the band is not whole triangles
            build_segments();
            DMesh3 refined = refine_near_sources(2 * h, band);
            var grid = new PointHashGrid3d<int>(band, -1);
            for (int i = 0; i < pts.Count; ++i)
                grid.InsertPointUnsafe(i, pts[i]);
            var band_tris = new MeshFaceSelection(refined);
            var seeds = new List<int>();
            foreach (int tid in refined.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                refined.GetTriVertices(tid, ref a, ref b, ref c);
                Vector3d m = (a + b + c) / 3;
                double rad = Math.Max(m.Distance(a), Math.Max(m.Distance(b), m.Distance(c)));
                var near = grid.FindNearestInRadius(m, band + rad, (i) => pts[i].Distance(m));
                if (near.Key < 0) continue;
                band_tris.Select(tid);
                if (near.Value <= rad + h) seeds.Add(tid);
            }
            // the band cut out of the triangles can touch itself at vertices (bowties) and leave islands of
            // triangles that are near a source in space but not connected to it on the terrain. The heat
            // method gives arbitrary distances on islands without a source (they then made spurious lines,
            // depending on rounding, eg at UTM coordinates), and the remesher degenerates at bowties: keep
            // the bowtie-free part connected to the sources
            band_tris.RemoveBowties();
            seeds.RemoveAll((tid) => band_tris.IsSelected(tid) == false);
            var keep = new MeshFaceSelection(refined);
            if (seeds.Count > 0)
                keep.FloodFill(seeds.ToArray(), (tid) => band_tris.IsSelected(tid));
            if (keep.Count == 0)
                return true;        // no terrain near the sources
            RemeshedTerrain = new DSubmesh3(refined, keep).SubMesh;
            // (MeasureAlongSurface: the same band before the remeshing, connected to the sources and bowtie-free)
            DMesh3 measureBand = MeasureAlongSurface ? new DSubmesh3(refined, keep).SubMesh : null;
            var remesher = new Remesher(RemeshedTerrain);
            MeshConstraintUtil.PreserveBoundaryAndFeatures(remesher, FeatureAngle);
            remesher.SetTargetEdgeLength(h);
            remesher.SmoothSpeedT = 0.5;
            // (#1898) refuse a collapse that leaves a flat triangle (and a smoothing move that turns one over): the band's break lines and its
            // boundary are constrained, so a collapse along such a straight line could leave three collinear corners, all fixed, that no later
            // pass removes. Zero-area triangles have no cotangent weights for the heat method, and PolyhedralGeodesicDistance refuses them
            remesher.PreventNormalFlips = true;
            // (#1921) a split whose midpoint rounds onto a vertex of the cap beside the edge leaves a zero-length edge, in frames of small cells at large coordinates
            remesher.PreventCoincidentSplits = true;
            for (int k = 0; k < 8; ++k)
                remesher.BasicRemeshPass();
            // a last pass without smoothing collapses / flips away triangles the last smoothing made degenerate
            remesher.EnableSmoothing = false;
            remesher.BasicRemeshPass();
            DMesh3 mesh = RemeshedTerrain;

            // sources mapped to the nearest vertices; sources off the terrain are ignored
            var spatial = new DMeshAABBTree3(mesh, true);
            var sources = new HashSet<int>();
            foreach (Vector3d p in pts) {
                int tid = spatial.FindNearestTriangle(p, h);
                if (tid < 0) continue;
                Index3i t = mesh.GetTriangle(tid);
                int best = t.a;
                foreach (int v in new[] { t.b, t.c })
                    if (mesh.GetVertex(v).DistanceSquared(p) < mesh.GetVertex(best).DistanceSquared(p)) best = v;
                sources.Add(best);
            }

            if (sources.Count == 0)
                return true;        // all sources off the terrain
            Geodesic = new MeshGeodesicDistance(mesh) { TimeFactor = 0.25 };
            if (Geodesic.Compute(sources) == false)
                return fail(Statuses.Failed, "the distance along the surface (MeshGeodesicDistance) failed");
            double[] dist = Geodesic.Distance;
            double level = SafetyDistance + ((SafetyMargin >= 0) ? SafetyMargin : 0.35 * h);
            var iso = new MeshIsoCurves(mesh, (v) => 0) {
                // NaN: not reachable from a source
                VertexValueF = (vid) => double.IsNaN(dist[vid]) ? SafetyDistance : dist[vid] - level,
                RootMode = MeshIsoCurves.RootfindingModes.SingleLerp
            };
            iso.Compute();
            chain_graph(iso.Graph);
            if (MeasureAlongSurface)
                measure_along_surface(measureBand, pts, band, h);
            return true;
        }

        // MeasureAlongSurface: the distance along the refined terrain (not remeshed) from the source points, by
        // PolyhedralGeodesicDistance: the source points are inserted as vertices into a copy (a corner within 1e-9 x h is
        // taken as it is, a point within 1e-9 x h of an edge splits the edge, any other point pokes its triangle), and each
        // line point, projected onto the copy, gets the distance of the window propagation at its point (TracePath)
        void measure_along_surface(DMesh3 refined, List<Vector3d> pts, double band, double h)
        {
            // (refined: the band cut out of the refined terrain, unchanged; mesh: its copy that gets the source points)
            var mesh = new DMesh3(refined, false, MeshComponents.None);
            var tree0 = new DMeshAABBTree3(refined, true);
            // the triangles of the copy by the triangle of refined they come from (ids of refined stay valid in the copy)
            var parts = new Dictionary<int, List<int>>();
            foreach (int t in refined.TriangleIndices()) parts[t] = new List<int> { t };
            var origin = new Dictionary<int, int>();
            var sources = new HashSet<int>();
            // a source point within 1e-4 x h of a corner is taken at the corner, within 1e-4 x h of an edge at the edge: closer
            // pokes or splits make slivers that the window propagation does not get through (WindowLimit); the measured distance
            // then starts up to 1e-4 x h from the source point
            double eps = 1e-4 * h;
            foreach (Vector3d p in pts) {
                int t0 = tree0.FindNearestTriangle(p, h);   // (sources farther than h from the band are off the terrain, as in the main path)
                if (t0 < 0) continue;
                // the candidates: the parts of t0 and of its neighbours (a point near an edge of t0)
                var cand = new List<int>(parts[t0]);
                Index3i nb = refined.GetTriNeighbourTris(t0);
                for (int k = 0; k < 3; ++k) if (nb[k] >= 0) cand.AddRange(parts[nb[k]]);
                int best = -1; double bestD = double.MaxValue; Vector3d bary = Vector3d.Zero;
                foreach (int t in cand) {
                    Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                    mesh.GetTriVertices(t, ref a, ref b, ref c);
                    var d = new DistPoint3Triangle3(p, new Triangle3d(a, b, c)).Compute();
                    if (d.DistanceSquared < bestD) { bestD = d.DistanceSquared; best = t; bary = d.TriangleBaryCoords; }
                }
                if (best < 0) continue;
                Index3i tv = mesh.GetTriangle(best);
                Vector3d q = bary.x * mesh.GetVertex(tv.a) + bary.y * mesh.GetVertex(tv.b) + bary.z * mesh.GetVertex(tv.c);
                int vNear = -1;
                for (int k = 0; k < 3; ++k) if (mesh.GetVertex(tv[k]).Distance(q) <= eps) vNear = tv[k];
                if (vNear >= 0) { sources.Add(vNear); continue; }
                int from = origin.TryGetValue(best, out int o) ? o : best;
                int edgeK = -1;
                for (int k = 0; k < 3; ++k) {
                    Vector3d ea = mesh.GetVertex(tv[k]), eb = mesh.GetVertex(tv[(k + 1) % 3]);
                    if (new Segment3d(ea, eb).DistanceSquared(q) <= eps * eps) edgeK = k;
                }
                if (edgeK >= 0) {
                    int va = tv[edgeK], vb = tv[(edgeK + 1) % 3];
                    int eid = mesh.FindEdge(va, vb);
                    Index2i et = mesh.GetEdgeT(eid);
                    double tpar = mesh.GetVertex(va).Distance(q) / mesh.GetVertex(va).Distance(mesh.GetVertex(vb));
                    Index2i ev = mesh.GetEdgeV(eid);
                    if (ev.a != va) tpar = 1 - tpar;
                    if (mesh.SplitEdge(eid, out DMesh3.EdgeSplitInfo info, tpar) != MeshResult.Ok) return;
                    int o0 = origin.TryGetValue(et.a, out int x0) ? x0 : et.a;
                    parts[o0].Add(info.eNewT2); origin[info.eNewT2] = o0;
                    if (et.b >= 0 && info.eNewT3 >= 0) {
                        int o1 = origin.TryGetValue(et.b, out int x1) ? x1 : et.b;
                        parts[o1].Add(info.eNewT3); origin[info.eNewT3] = o1;
                    }
                    sources.Add(info.vNew);
                } else {
                    if (mesh.PokeTriangle(best, bary, out DMesh3.PokeTriangleInfo info) != MeshResult.Ok) return;
                    parts[from].Add(info.new_t1); origin[info.new_t1] = from;
                    parts[from].Add(info.new_t2); origin[info.new_t2] = from;
                    sources.Add(info.new_vid);
                }
            }
            if (sources.Count == 0) return;
            var list = new List<int>(sources);
            list.Sort();
            var pg = new PolyhedralGeodesicDistance(mesh) { MaxDistance = band };
            PolyhedralGeodesicStatus st = pg.Compute(list);
            if (st != PolyhedralGeodesicStatus.Ok && st != PolyhedralGeodesicStatus.PartiallyReached) return;
            var tree = new DMeshAABBTree3(mesh, true);
            double min = double.MaxValue;
            int below = 0;
            foreach (var line in Lines)
                foreach (Vector3d p in line) {
                    int tid = tree.FindNearestTriangle(p);
                    double dp = double.MaxValue;
                    if (tid >= 0) {
                        Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                        mesh.GetTriVertices(tid, ref a, ref b, ref c);
                        var d = new DistPoint3Triangle3(p, new Triangle3d(a, b, c)).Compute();
                        PolyhedralGeodesicPath path = pg.TracePath(tid, d.TriangleBaryCoords);
                        if (path.Status == PolyhedralGeodesicPathStatus.Ok && path.Distance < double.MaxValue) dp = path.Distance;
                    }
                    // a line point that is off the band, unreached or not traced: the measurement failed (it is no safe point)
                    if (!(dp < double.MaxValue)) { LinePointsBelowSafetyDistance = 0; return; }
                    min = Math.Min(min, dp);
                    if (dp < SafetyDistance) below++;
                }
            MinLineGeodesic = min;
            LinePointsBelowSafetyDistance = below;
            AlongSurfaceMeasured = true;
        }

        // The line is the border of the region within the distance (field < 0); a value of exactly 0 counts as outside.
        // MeshIsoCurves adds a terrain edge whose two ends are both at 0 as an OnEdge segment from each triangle at it
        // that is not on one side, and one arbitrary edge of a triangle whose three values are 0 (#1793). Where the
        // level runs along terrain edges (sources on grid lines, a distance of whole cells) that gave chords across
        // triangles and lines split at their corners. Such a segment is kept only if a triangle at its terrain edge
        // has a vertex within the distance: then it borders that region.
        void drop_touching_edges(MeshIsoCurves iso, Func<Vector3d, double> field)
        {
            DMesh3 mesh = iso.Mesh;
            var drop = new List<int>();
            foreach (int eid in iso.Graph.EdgeIndices()) {
                MeshIsoCurves.GraphEdgeInfo info = iso.GraphEdges[eid];
                if (info.caseType != MeshIsoCurves.TriangleCase.OnEdge)
                    continue;
                int me = info.mesh_edges.a;
                Index2i ev = mesh.GetEdgeV(me), et = mesh.GetEdgeT(me);
                bool borders = false;
                for (int k = 0; k < 2 && !borders; ++k) {
                    int t = k == 0 ? et.a : et.b;
                    if (t < 0) continue;
                    Index3i tri = mesh.GetTriangle(t);
                    for (int j = 0; j < 3; ++j)
                        if (tri[j] != ev.a && tri[j] != ev.b && field(mesh.GetVertex(tri[j])) < 0) borders = true;
                }
                if (!borders) drop.Add(eid);
            }
            foreach (int eid in drop)
                iso.Graph.RemoveEdge(eid, true);
        }

        // chain the iso segments into polylines: every edge exactly once; lines run between end points
        // and junctions (degree != 2), the rest are closed loops
        void chain_graph(DGraph3 g)
        {
            var used = new HashSet<int>();
            foreach (int v in g.VertexIndices()) {
                if (g.GetVtxEdgeCount(v) == 2) continue;
                foreach (int eid in g.VtxEdgesItr(v))
                    if (used.Contains(eid) == false)
                        add_line(walk(g, v, eid, used));
            }
            foreach (int eid in g.EdgeIndices())
                if (used.Contains(eid) == false)
                    add_line(walk(g, g.GetEdgeV(eid).a, eid, used));
        }

        void add_line(List<Vector3d> line)
        {
            if (line.Count > 1) Lines.Add(line);
        }

        static List<Vector3d> walk(DGraph3 g, int start, int eid, HashSet<int> used)
        {
            var line = new List<Vector3d>() { g.GetVertex(start) };
            int cur = start;
            while (true) {
                used.Add(eid);
                Index2i ev = g.GetEdgeV(eid);
                int next = (ev.a == cur) ? ev.b : ev.a;
                line.Add(g.GetVertex(next));
                if (next == start || g.GetVtxEdgeCount(next) != 2)
                    break;
                int ne = -1;
                foreach (int e in g.VtxEdgesItr(next))
                    if (used.Contains(e) == false) { ne = e; break; }
                if (ne < 0)
                    break;
                cur = next; eid = ne;
            }
            return line;
        }
    }
}
