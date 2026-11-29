using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace g3
{
    public class DCurveProjectionTarget : IProjectionTarget
    {
        public DCurve3 Curve;


        public DCurveProjectionTarget(DCurve3 curve)
        {
            this.Curve = curve;
        }

        // the library's own targets (MeshTopology.AddRemeshConstraints, PreserveBoundaryLoops, MeshLoopClosure): curve is a
        // new curve only the target holds, so a box hierarchy over its segments is built here (#1796: the linear scan made a
        // remesh with long crease loops quadratic). Project returns the linear scan's point bit for bit (ties: the lowest
        // segment); if the curve is changed after all (another Curve, Timestamp, vertex count or Closed), it scans again.
        // The public constructor keeps the linear scan: a caller may edit a list taken with SetVertices(list, true). A caller
        // who reaches a library target through the constraints (VertexConstraint.Target) and edits Curve.Vertices' list in
        // place, or resets Timestamp, would get the old geometry from the index; nothing in the library does either.
        internal DCurveProjectionTarget(DCurve3 curve, bool indexed)
        {
            this.Curve = curve;
            if (indexed)
                index = SegmentIndex.Build(curve);
        }

        readonly SegmentIndex index;
        internal SegmentIndex Index => index;

        public Vector3d Project(Vector3d vPoint, int identifier = -1)
        {
            if (index != null && index.Matches(Curve))
                return index.Project(vPoint);

            Vector3d vNearest = Vector3d.Zero;
            double fNearestSqr = double.MaxValue;

            int N = Curve.VertexCount;
            int NStop = (Curve.Closed) ? N : N - 1;
            for ( int i = 0; i < NStop; ++i ) {
                Segment3d seg = new Segment3d(Curve[i], Curve[(i + 1) % N]);
                Vector3d pt = seg.NearestPoint(vPoint);
                double dsqr = pt.DistanceSquared(vPoint);
                if (dsqr < fNearestSqr) {
                    fNearestSqr = dsqr;
                    vNearest = pt;
                }
            }

            return (fNearestSqr < double.MaxValue) ? vNearest : vPoint;
        }

        // A binary hierarchy of boxes over runs of consecutive segments (a polyline is spatially coherent along its order).
        // Read-only after Build, so Project is thread-safe (the remesher projects in parallel). The search evaluates each
        // segment with the linear scan's own expression and keeps the smallest value, ties to the lowest index, so it returns
        // the scan's point. A node is skipped only if its box, grown by an absolute slack far above the rounding of
        // Segment3d.NearestPoint (whose point can lie an ulp or so outside the segment's exact box), is farther than the best
        // value so far: the computed point then lies in the grown box, and the box distance takes the same per-axis squares
        // in the same order as Vector3d.DistanceSquared, so by monotone rounding it is at most the segment's computed value
        // and no segment that could reach or tie the minimum is skipped. The relative margin of far() is a second guard.
        // The slack scales with the largest coordinate: far from the origin, short segments get fat boxes and the search
        // evaluates more segments (still the scan's result). Bit for bit on SSE2 doubles (x64, ARM64).
        internal sealed class SegmentIndex
        {
            internal const int MinSegments = 32, LeafSize = 8;
            readonly DCurve3 curve; readonly int stamp, vertexCount; readonly bool closed;
            readonly Vector3d[] v;          // the curve's vertices at Build
            readonly int segments;
            readonly AxisAlignedBox3d[] box;
            readonly int[] lo, hi, left, right;
            int count;

            SegmentIndex(DCurve3 c, int nseg)
            {
                curve = c; stamp = c.Timestamp; vertexCount = c.VertexCount; closed = c.Closed;
                v = new Vector3d[vertexCount];
                for (int i = 0; i < vertexCount; ++i) v[i] = c[i];
                segments = nseg;
                int cap = 2 * (nseg / (LeafSize / 2) + 1);       // (halving runs of more than LeafSize gives leaves of at least LeafSize / 2)
                box = new AxisAlignedBox3d[cap]; lo = new int[cap]; hi = new int[cap]; left = new int[cap]; right = new int[cap];
            }

            // null if the curve has fewer than MinSegments segments (the scan is as fast there)
            internal static SegmentIndex Build(DCurve3 c)
            {
                int N = c.VertexCount, nseg = c.Closed ? N : N - 1;
                if (nseg < MinSegments)
                    return null;
                var ix = new SegmentIndex(c, nseg);
                double m = 0;
                foreach (Vector3d p in ix.v)
                    m = Math.Max(m, Math.Max(Math.Abs(p.x), Math.Max(Math.Abs(p.y), Math.Abs(p.z))));
                // NearestPoint's interior point Center + t * Direction is off the true segment by a few ulps of the coordinates;
                // the slack is 2^-30 of the largest coordinate (a power of two: 2^k scales give the same nodes and choices)
                double slack = m * (1.0 / (1L << 30));
                ix.build(0, nseg, slack);
                return ix;
            }

            int build(int a, int b, double slack)
            {
                int id = count++;
                lo[id] = a; hi[id] = b;
                if (b - a <= LeafSize) {
                    var bb = AxisAlignedBox3d.Empty;
                    for (int i = a; i < b; ++i) { bb.Contain(v[i]); bb.Contain(v[(i + 1) % vertexCount]); }
                    bb.Expand(slack);
                    box[id] = bb; left[id] = right[id] = -1;
                    return id;
                }
                int mid = a + (b - a) / 2;
                int l = build(a, mid, slack), r = build(mid, b, slack);
                left[id] = l; right[id] = r;
                var u = box[l]; u.Contain(box[r]); box[id] = u;
                return id;
            }

            internal bool Matches(DCurve3 c)
            {
                return c == curve && c.Timestamp == stamp && c.VertexCount == vertexCount && c.Closed == closed;
            }

            internal Vector3d Project(Vector3d p)
            {
                return Project(p, out _);
            }

            // evaluated: the segments evaluated (tests: the search is sublinear)
            internal Vector3d Project(Vector3d p, out int evaluated)
            {
                double best = double.MaxValue; int bestSeg = -1; Vector3d bestPt = Vector3d.Zero;
                evaluated = 0;
                search(0, ref p, ref best, ref bestSeg, ref bestPt, ref evaluated);
                return (best < double.MaxValue) ? bestPt : p;
            }

            // (a NaN distance never prunes: comparisons with NaN are false)
            static bool far(double boxDistSqr, double best)
            {
                return boxDistSqr > best + best * 1e-9;
            }

            void search(int id, ref Vector3d p, ref double best, ref int bestSeg, ref Vector3d bestPt, ref int evaluated)
            {
                if (far(box[id].DistanceSquared(p), best))
                    return;
                if (left[id] < 0) {
                    for (int i = lo[id]; i < hi[id]; ++i) {
                        Segment3d seg = new Segment3d(v[i], v[(i + 1) % vertexCount]);
                        Vector3d pt = seg.NearestPoint(p);
                        double dsqr = pt.DistanceSquared(p);
                        ++evaluated;
                        if (dsqr < best || (dsqr == best && bestSeg >= 0 && i < bestSeg)) {
                            best = dsqr; bestSeg = i; bestPt = pt;
                        }
                    }
                    return;
                }
                int a = left[id], b = right[id];
                if (box[b].DistanceSquared(p) < box[a].DistanceSquared(p)) { int t = a; a = b; b = t; }
                search(a, ref p, ref best, ref bestSeg, ref bestPt, ref evaluated);
                search(b, ref p, ref best, ref bestSeg, ref bestPt, ref evaluated);
            }
        }
    }
}
