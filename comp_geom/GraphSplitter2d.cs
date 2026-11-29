using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace g3
{
    /// <summary>
    /// This class is used to bisect an existing DGraph2 with infinite lines.
    /// This is easier than inserting new segments, which can be done using Arrangement2d.
    /// 
    /// Computations are done in double precision. Use at your own risk.
    /// 
    /// [TODO]
    ///   - computation of signs for a split-line is currently O(N). If inserting many
    ///     parallel lines, can improve this using standard sorting.
    /// </summary>
    public class GraphSplitter2d
    {
        public DGraph2 Graph;

        /// <summary>
        /// tolerance for WhichSide(vtx) tests (an absolute distance; with RelativeOnVertexTol, its value for a graph whose larger side is in [1, 2))
        /// </summary>
        public double OnVertexTol = MathUtil.Epsilonf;

        /// <summary>
        /// Off (default): OnVertexTol is an absolute distance, as in 1.0.324 (at a small scale a line close to the vertices of the graph counts
        /// as through them: a 5 x 5 grid of the unit square at 2^-10 drops a line 5e-5 of the domain from a column, #1847). On: the tolerances
        /// follow the size of the graph, so a graph scaled by a power of two gets the same splits, scaled, bit for bit (while the floor below
        /// is not capped, ie the coordinates stay below about 2^25 * OnVertexTol / MathUtil.Epsilonf in magnitude, 3.4e7 for the default; far
        /// from the origin the cap keeps the tolerance of a unit-size graph that of the default path instead):
        ///   - the on-line tolerance is OnVertexTol * 2^e, e the binary exponent of the larger side of the graph's bounding box (OnVertexTol itself
        ///     for a larger side in [1, 2)), but at least 16 rounding units of the largest coordinate (a small graph far from the origin, whose
        ///     coordinates are rounded more coarsely than that), and this floor at most OnVertexTol;
        ///   - an edge along the line counts as degenerate below a squared length of MathUtil.Epsilon in the graph's unit scale (the edge
        ///     scaled by 2^-e, exactly; instead of MathUtil.Epsilon in the graph's units);
        ///   - the crossing of an edge whose ends are on different sides is taken from the signed distances of its ends (not IntrLine2Segment2,
        ///     whose segment normalization is absolute: an edge shorter than 1.5e-8 would have no direction and make InsertLine throw); an edge with
        ///     an infinite end throws, as on the default path.
        /// </summary>
        public bool RelativeOnVertexTol { get; set; } = false;

        /// <summary>
        /// default ID for new edges, can override in specific functions
        /// </summary>
        public int InsertedEdgesID = 1;

        /// <summary>
        /// when inserting new segments, we check if their midpoint passes this test
        /// </summary>
        public Func<Vector2d, bool> InsideTestF = null;


        public GraphSplitter2d(DGraph2 graph)
        {
            Graph = graph;
        }

        /// <summary>
        /// split all graph edges that intersect line, and insert segments
        /// connecting these points
        /// </summary>
        public void InsertLine(Line2d line, int insert_edges_id = -1)
        {
            if (insert_edges_id == -1)
                insert_edges_id = InsertedEdgesID;
            do_split(line, true, insert_edges_id);
        }





        DVector<int> EdgeSigns = new DVector<int>();

        // the squared length of the edge ab scaled by 2^-e (exact scalings: no overflow or underflow of the square at any scale of the graph)
        static double UnitLengthSquared(Vector2d a, Vector2d b, int e)
        {
            double dx = ExactPoint3.ScaleB(b.x, -e) - ExactPoint3.ScaleB(a.x, -e), dy = ExactPoint3.ScaleB(b.y, -e) - ExactPoint3.ScaleB(a.y, -e);
            return dx * dx + dy * dy;
        }

        // the determinant of Line2d.WhichSide (the signed distance for a unit direction)
        internal static double SignedDistance(Line2d line, Vector2d p)
        {
            return (p.x - line.Origin.x) * line.Direction.y - line.Direction.x * (p.y - line.Origin.y);
        }

        struct edge_hit
        {
            public int hit_eid;
            public Index2i vtx_signs;
            public int hit_vid;
            public Vector2d hit_pos;
            public double line_t;
        }

        List<edge_hit> hits = new List<edge_hit>();

        /// <summary>
        /// the binary exponent of the larger side of the bounding box of the vertices (0 for an empty or a one-point graph or one without a finite
        /// size), and the largest coordinate magnitude (0 then)
        /// </summary>
        internal static int ExtentExponent(DGraph2 graph, out double magnitude)
        {
            magnitude = 0;
            if (graph.VertexCount == 0) return 0;
            AxisAlignedBox2d box = graph.GetBounds();
            double side = Math.Max(box.Width, box.Height);
            double mag = Math.Max(Math.Max(Math.Abs(box.Min.x), Math.Abs(box.Min.y)), Math.Max(Math.Abs(box.Max.x), Math.Abs(box.Max.y)));
            if (!(side > 0) || double.IsInfinity(side) || double.IsNaN(mag) || double.IsInfinity(mag)) return 0;
            magnitude = mag;
            int shift = 0;
            if (side < 2.2250738585072014E-308) { side *= 18446744073709551616.0; shift = 64; }      // a subnormal side: normalized by 2^64 (exact)
            return (int)((BitConverter.DoubleToInt64Bits(side) >> 52) & 0x7FF) - 1023 - shift;
        }

        protected virtual void do_split(Line2d line, bool insert_edges, int insert_gid)
        {
            if (EdgeSigns.Length < Graph.MaxVertexID)
                EdgeSigns.resize(Graph.MaxVertexID);
            // the tolerances (RelativeOnVertexTol): as given, or relative to the size of the graph
            bool relative = RelativeOnVertexTol;
            double onVertexTol = OnVertexTol;
            int unitExponent = 0;
            if (relative) {
                double magnitude;
                unitExponent = ExtentExponent(Graph, out magnitude);
                double floor = Math.Min(16 * MathUtil.Epsilon * magnitude, OnVertexTol);
                onVertexTol = Math.Max(ExactPoint3.ScaleB(OnVertexTol, unitExponent), floor);
            }
            foreach ( int vid in Graph.VertexIndices()) {
                EdgeSigns[vid] = line.WhichSide(Graph.GetVertex(vid), onVertexTol);
            }


            hits.Clear();
            foreach ( int eid in Graph.EdgeIndices() ) {
                Index2i ev = Graph.GetEdgeV(eid);
                Index2i signs = new Index2i(EdgeSigns[ev.a], EdgeSigns[ev.b]);
                if (signs.a * signs.b > 0)
                    continue;   // both positive or negative, ignore

                edge_hit hit = new edge_hit() { hit_eid = eid, vtx_signs = signs, hit_vid = -1 };
                Vector2d a = Graph.GetVertex(ev.a);
                Vector2d b = Graph.GetVertex(ev.b);

                // parallel-edge case (both are zero)
                if (signs.a == signs.b) {
                    if ( (relative ? UnitLengthSquared(a, b, unitExponent) : a.DistanceSquared(b)) > MathUtil.Epsilon ) {
                        // we need to somehow not insert a new segment for this span below. 
                        // so, insert two hit points for the ray-interval, with same eid.
                        // This will result in this span being skipped by the same-eid test below
                        // *however*, if other edges self-intersect w/ this segment, this will *not work*
                        // and duplicate edges will be inserted
                        hit.hit_vid = ev.a;
                        hit.line_t = line.Project(a);
                        hits.Add(hit);
                        hit.hit_vid = ev.b;
                        hit.line_t = line.Project(b);
                        hits.Add(hit);
                    } else {
                        // degenerate edge - fall through to a == 0 case below
                        signs.b = 1;
                    }
                }

                if ( signs.a == 0 ) {
                    hit.hit_pos = a;
                    hit.hit_vid = ev.a;
                    hit.line_t = line.Project(a);
                } else if (signs.b == 0 ) {
                    hit.hit_pos = b;
                    hit.hit_vid = ev.b;
                    hit.line_t = line.Project(b);
                } else if (relative) {
                    // the ends are on different sides beyond the tolerance: the crossing from their signed distances (a scale-free interpolation)
                    double da = SignedDistance(line, a), db = SignedDistance(line, b);
                    double t = da / (da - db);
                    hit.hit_pos = a + t * (b - a);
                    if (!hit.hit_pos.IsFinite)
                        throw new Exception("GraphSplitter2d.Split: signs are different but ray did not it?");     // (an infinite end: as on the default path)
                    hit.line_t = line.Project(hit.hit_pos);
                } else {
                    // (the tolerance route, as before the exact decision: the sides of the vertices were decided with OnVertexTol, and a
                    // vertex within rounding of the line must not make Find() miss; an IntervalThreshold above 0 selects it)
                    IntrLine2Segment2 intr = new IntrLine2Segment2(line, new Segment2d(a, b)) { IntervalThreshold = double.Epsilon };
                    if (intr.Find() == false)
                        throw new Exception("GraphSplitter2d.Split: signs are different but ray did not it?");
                    if ( intr.IsSimpleIntersection ) {
                        hit.hit_pos = intr.Point;
                        hit.line_t = intr.Parameter;
                    } else {
                        throw new Exception("GraphSplitter2d.Split: got parallel edge case!");
                    }
                }
                hits.Add(hit);
            }

            // sort by increasing ray-t
            hits.Sort((hit0, hit1) => { return hit0.line_t.CompareTo(hit1.line_t); });

            // insert segments between successive intersection points
            int N = hits.Count;
            for ( int i = 0; i < N-1; ++i ) {
                int j = i + 1;
                // note: skipping parallel segments depends on this eid == eid test (see above)
                if (hits[i].line_t == hits[j].line_t || hits[i].hit_eid == hits[j].hit_eid)
                    continue;

                int vi = hits[i].hit_vid;
                int vj = hits[j].hit_vid;
                if (vi == vj && vi >= 0)
                    continue;

                if (vi >= 0 && vj >= 0) { 
                    int existing = Graph.FindEdge(vi, vj);
                    if (existing >= 0 )
                        continue;
                }

                if (vi == -1) {
                    DGraph2.EdgeSplitInfo split;
                    var result = Graph.SplitEdge(hits[i].hit_eid, out split);
                    if (result != MeshResult.Ok)
                        throw new Exception("GraphSplitter2d.Split: first edge split failed!");
                    vi = split.vNew;
                    Graph.SetVertex(vi, hits[i].hit_pos);
                    edge_hit tmp = hits[i]; tmp.hit_vid = vi; hits[i] = tmp;
                }

                if ( vj == -1) {
                    DGraph2.EdgeSplitInfo split;
                    var result = Graph.SplitEdge(hits[j].hit_eid, out split);
                    if (result != MeshResult.Ok)
                        throw new Exception("GraphSplitter2d.Split: second edge split failed!");
                    vj = split.vNew;
                    Graph.SetVertex(vj, hits[j].hit_pos);
                    edge_hit tmp = hits[j]; tmp.hit_vid = vj; hits[j] = tmp;
                }

                // check if we actually want to add this segment
                if ( InsideTestF != null ) {
                    Vector2d midpoint = 0.5 * (Graph.GetVertex(vi) + Graph.GetVertex(vj));
                    if (InsideTestF(midpoint) == false)
                        continue;
                }

                if (insert_edges)
                    Graph.AppendEdge(vi, vj, insert_gid);
            }


        }



    }
}
