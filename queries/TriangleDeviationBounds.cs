// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;

namespace g3
{
    /// <summary>
    /// Upper bounds of the distance from the points of a triangle to a target mesh, given the distances
    /// of its corners and their nearest target triangles (Sacht and Jacobson, "Cascading upper bounds for
    /// triangle soup Pompeiu-Hausdorff distance", SGP 2024, with plane splits for adjacent target
    /// triangles). Used by MeshHausdorffDistance, and by IsWithin() to decide whether a triangle lies
    /// within a tolerance of the target (eg in the Reducer).
    /// </summary>
    public class TriangleDeviationBounds
    {
        public DMesh3 Target;

        public TriangleDeviationBounds(DMesh3 target)
        {
            Target = target;
        }

        /// <summary>
        /// upper bound of the distance to Target over the triangle (p0, p1, p2); d_i are the corner distances
        /// and n_i their nearest target triangles. Refinement stops early once the bound is below threshold.
        /// </summary>
        public double UpperBound(Vector3d p0, Vector3d p1, Vector3d p2, double d0, double d1, double d2,
            int n0, int n1, int n2, double threshold)
        {
            if (Certified)
                return certified_upper(p0, p1, p2, d0, d1, d2, n0, n1, n2, threshold);
            double dmax = Math.Max(d0, Math.Max(d1, d2));
            // the distance to a single target triangle is convex: its max over the triangle is at a corner
            if (n0 == n1 && n1 == n2)
                return dmax;
            // ... also on any convex piece of the triangle. Try single nearest triangles, and splits of the
            // triangle by a plane between two of them (each side bounded by its own triangle)
            Corners corners = new Corners() { P0 = p0, P1 = p1, P2 = p2, D0 = d0, D1 = d1, D2 = d2, N0 = n0, N1 = n1, N2 = n2 };
            List<int> cand = new List<int>(3) { n0 };
            if (n1 != n0) cand.Add(n1);
            if (n2 != n0 && n2 != n1) cand.Add(n2);
            List<Vector3d> poly = new List<Vector3d>(3) { p0, p1, p2 };
            double u0 = polygon_bound(poly, cand, 0, ref corners, threshold);

            // triangle inequality from a corner
            double e01 = p0.Distance(p1), e12 = p1.Distance(p2), e20 = p2.Distance(p0);
            double u1 = Math.Min(d0 + Math.Max(e01, e20), Math.Min(d1 + Math.Max(e01, e12), d2 + Math.Max(e12, e20)));

            // every point is within the covering radius of some corner
            double u2 = dmax + covering_radius(e01, e12, e20);

            double u = Math.Min(u0, Math.Min(u1, u2));
            if (PatchBound && !(u <= threshold) && (PatchMinTargetSize <= 0 || corner_triangle_size(n0, n1, n2) >= PatchMinTargetSize * threshold))
                // (never below the largest corner distance, a distance of a point of the triangle)
                u = Math.Min(u, Math.Max(dmax, patch_bound(p0, p1, p2, n0, n1, n2)));
            return u;
        }

        /// <summary>
        /// also try the patch bound (patch_bound): for triangles that span many target triangles of a nearly flat
        /// region (eg a coarse mesh against the fine one it was reduced from). Off by default; MeshHausdorffDistance.PatchBound
        /// </summary>
        internal bool PatchBound = false;

        /// <summary>
        /// (with PatchBound, not with Certified) the patch bound also covers a triangle that boundary edges of the patch only touch
        /// from outside: an edge of the triangle along a boundary or a crease of Target, a corner on one (point 4 of patch_bound's
        /// comment). Without it every such piece is refused and split down to the size of the target triangles. Off by default (the
        /// bounds of the other users stay as they are, bit for bit); the Reducer's MaxDeviation check sets it (issue 1317)
        /// </summary>
        internal bool PatchTouchingEdges = false;

        /// <summary>
        /// (with PatchBound, not with Certified) if above 0, UpperBound tries the patch bound only where the target triangles at the
        /// corners are at least this many thresholds in size (the square root of the doubled area of the largest). Over target
        /// triangles much smaller than the threshold a patch has very many of them, while plain subdivision stops at pieces of about
        /// the threshold's size (the triangle inequality from a corner), so the patch costs more than it saves there
        /// (benchmarks/ReducerBenchmark, "flat": 0.8x at a tolerance of 2.5 to 4 triangle sizes). A choice of what to try: every
        /// value returned is a bound. 0 (default): always tried; the Reducer's MaxDeviation check sets 1
        /// </summary>
        internal double PatchMinTargetSize = 0;

        // the size of the largest of the corners' nearest triangles: the square root of its doubled area
        internal double corner_triangle_size(int n0, int n1, int n2)
        {
            return Math.Sqrt(Math.Max(doubled_area(n0), Math.Max(doubled_area(n1), doubled_area(n2))));
        }

        // (0 for an id that is no triangle of Target: no nearest triangle, -1)
        double doubled_area(int tid)
        {
            if (Target.IsTriangle(tid) == false) return 0;
            Index3i tv = Target.GetTriangle(tid);
            Vector3d a = Target.GetVertex(tv.a);
            return (Target.GetVertex(tv.b) - a).Cross(Target.GetVertex(tv.c) - a).Length;
        }

        /// <summary>
        /// (internal, MeshHausdorffDistance.CertifiedUpper) UpperBound is certified: never below the largest exact distance over the
        /// exact triangle with the given double corners, rounding included, if d_i are certified upper bounds of the corners' distances
        /// to their triangles n_i (CertifiedTriangleBounds.PointTriangleUpper). With PatchBound the patch bound used is
        /// certified_patch_bound (derived error bounds, no estimated slack; #848), not patch_bound. docs/design/HAUSDORFF_CERTIFIED_UPPER.md
        /// </summary>
        internal bool Certified = false;

        /// <summary>
        /// (internal, MeshHausdorffDistance) the float cascade measures a corner's distance to a candidate triangle as the length to
        /// its closest point, |p - c|, instead of the square root of the squared-distance form, which cancels near the surface to about
        /// 2^-26 E (#873). Off by default (other uses, eg IsWithin in the Reducer, keep their values bit for bit)
        /// </summary>
        internal bool PointDistance = false;

        // the certified cascade (B6): the corner bound for a single nearest triangle; otherwise the smallest of u0 (the float cascade picks
        // the pieces and candidates, whose leaves are then bounded with certified distances: any choice is a valid bound, B2/B3), u1 (B4)
        // and u2 (B5). A NaN anywhere counts as +infinity
        double certified_upper(Vector3d p0, Vector3d p1, Vector3d p2, double d0, double d1, double d2, int n0, int n1, int n2, double threshold)
        {
            double dmax = CertifiedTriangleBounds.max(d0, CertifiedTriangleBounds.max(d1, d2));
            if (n0 == n1 && n1 == n2)
                return dmax;
            Corners corners = new Corners() { P0 = p0, P1 = p1, P2 = p2, D0 = d0, D1 = d1, D2 = d2, N0 = n0, N1 = n1, N2 = n2 };
            List<int> cand = new List<int>(3) { n0 };
            if (n1 != n0) cand.Add(n1);
            if (n2 != n0 && n2 != n1) cand.Add(n2);
            var root = new Piece(3);
            root.Add(p0, 0); root.Add(p1, 0); root.Add(p2, 0);
            var leaves = new List<(Piece, int)>();
            witness_bound(root, cand, 0, ref corners, threshold, leaves);
            double u0 = 0;
            foreach (var (piece, tid) in leaves)
                u0 = CertifiedTriangleBounds.max(u0, certified_max_distance(piece, tid, ref corners));

            double e01 = CertifiedTriangleBounds.LengthUpper(p0, p1), e12 = CertifiedTriangleBounds.LengthUpper(p1, p2),
                e20 = CertifiedTriangleBounds.LengthUpper(p2, p0);
            double u1 = Math.Min(CertifiedTriangleBounds.up(d0 + CertifiedTriangleBounds.max(e01, e20)),
                Math.Min(CertifiedTriangleBounds.up(d1 + CertifiedTriangleBounds.max(e01, e12)), CertifiedTriangleBounds.up(d2 + CertifiedTriangleBounds.max(e12, e20))));
            double u2 = CertifiedTriangleBounds.up(dmax + CertifiedTriangleBounds.CoveringUpper(p0, p1, p2, e01, e12, e20));
            // (each is +infinity, never NaN, where it cannot be bounded)
            double u = Math.Min(u0, Math.Min(u1, u2));
            // the patch bound with every step certified (#848), never below the corners' certified distances (dmax)
            if (PatchBound && !(u <= threshold))
                u = Math.Min(u, CertifiedTriangleBounds.max(dmax, certified_patch_bound(p0, p1, p2, n0, n1, n2)));
            return u;
        }

        // a convex piece of the triangle: its points as doubles and, per point, a bound of its distance from the exact point it stands
        // for (0 for the corners; a cut point is rounded, B3)
        internal sealed class Piece
        {
            public readonly List<Vector3d> P;
            public readonly List<double> Off;
            public Piece(int n) { P = new List<Vector3d>(n); Off = new List<double>(n); }
            public void Add(Vector3d p, double off) { P.Add(p); Off.Add(off); }
            public int Count => P.Count;
        }

        // polygon_bound's choice in floats, recording the leaves (piece, candidate) of the option it adopts: the whole piece with its
        // best candidate, or both sides of an adopted split, recursively. Options it does not adopt leave no leaves (a superset of the
        // adopted leaves would be sound, a subset not). Returns the float value of the adopted option
        double witness_bound(Piece piece, List<int> cand, int depth, ref Corners corners, double threshold, List<(Piece, int)> leaves)
        {
            double best = double.MaxValue; int bestTid = cand[0];
            foreach (int tid in cand) {
                double m = max_distance(piece.P, tid, ref corners);
                if (m < best) { best = m; bestTid = tid; }
            }
            List<(Piece, int)> adopted = null;
            if (!(cand.Count < 2 || depth >= 2 || best <= threshold))
                for (int i = 0; i < cand.Count; ++i)
                    for (int j = i + 1; j < cand.Count; ++j) {
                        Vector3d origin, normal;
                        if (separating_plane(cand[i], cand[j], out origin, out normal) == false)
                            continue;
                        Piece pi, pj;
                        if (certified_clip(piece, origin, normal, out pi, out pj) == false)
                            continue;
                        List<int> ci = new List<int>(), cj = new List<int>();
                        foreach (int c in cand)
                            ((c == cand[i] || (c != cand[j] && normal.Dot(Target.GetTriCentroid(c) - origin) >= 0)) ? ci : cj).Add(c);
                        var li = new List<(Piece, int)>();
                        double bi = (pi.Count > 0) ? witness_bound(pi, ci, depth + 1, ref corners, threshold, li) : 0;
                        if (!(bi < best)) continue;
                        var lj = new List<(Piece, int)>();
                        double bj = (pj.Count > 0) ? witness_bound(pj, cj, depth + 1, ref corners, threshold, lj) : 0;
                        double b = Math.Max(bi, bj);
                        if (b < best) {
                            best = b;
                            li.AddRange(lj);
                            adopted = li;
                        }
                    }
            if (adopted == null) leaves.Add((piece, bestTid));
            else leaves.AddRange(adopted);
            return best;
        }

        // B3: the split of a convex piece by the plane, with the cut points' rounding: a point goes to the side of its computed sign,
        // zero to both, a cut point (on the edge, at the computed parameter) to both; the pieces cover the piece for any signs, as long
        // as each sign is defined: a NaN sign rejects the split (false), since that point would be in neither piece
        internal static bool certified_clip(Piece poly, Vector3d origin, Vector3d normal, out Piece pos, out Piece neg)
        {
            int n = poly.Count;
            pos = neg = null;
            var dist = new double[n];
            for (int k = 0; k < n; ++k) {
                dist[k] = normal.Dot(poly.P[k] - origin);
                if (double.IsNaN(dist[k])) return false;
            }
            split(poly, dist, out pos, out neg);
            return true;
        }

        // the split by given signed distances of the points (not NaN): any signs, consistent with a plane or not (B3 coverage)
        internal static void split(Piece poly, double[] dist, out Piece pos, out Piece neg)
        {
            int n = poly.Count;
            pos = new Piece(n + 2); neg = new Piece(n + 2);
            for (int k = 0; k < n; ++k) {
                int k1 = (k + 1) % n;
                Vector3d a = poly.P[k], b = poly.P[k1];
                double da = dist[k], db = dist[k1];
                if (da >= 0) pos.Add(a, poly.Off[k]);
                if (da <= 0) neg.Add(a, poly.Off[k]);
                if ((da > 0 && db < 0) || (da < 0 && db > 0)) {
                    double lambda = da / (da - db);
                    if (!(lambda >= 0)) lambda = 0;
                    if (lambda > 1) lambda = 1;
                    Vector3d x = a + lambda * (b - a);
                    // |x - x*| <= its rounding + max(off_a, off_b) (the exact cut point is on the exact edge, at the same lambda)
                    double off = CertifiedTriangleBounds.up(CertifiedTriangleBounds.CutRounding(a, b, lambda, x)
                        + CertifiedTriangleBounds.max(poly.Off[k], poly.Off[k1]));
                    pos.Add(x, off); neg.Add(x, off);
                }
            }
        }

        // B2: the largest certified distance to triangle tid over the piece's points, each plus its off (convexity and 1-Lipschitz); a
        // corner of the triangle with tid as its nearest reuses its certified distance (plus its off, which a cut point equal to it by
        // value carries)
        internal double certified_max_distance(Piece piece, int tid, ref Corners k)
        {
            if (!Target.IsTriangle(tid))
                return double.PositiveInfinity;
            Index3i tv = Target.GetTriangle(tid);
            Triangle3d tri = new Triangle3d(Target.GetVertex(tv.a), Target.GetVertex(tv.b), Target.GetVertex(tv.c));
            double m = 0;
            for (int j = 0; j < piece.Count; ++j) {
                Vector3d p = piece.P[j];
                double d;
                if (p == k.P0 && k.N0 == tid) d = k.D0;
                else if (p == k.P1 && k.N1 == tid) d = k.D1;
                else if (p == k.P2 && k.N2 == tid) d = k.D2;
                else {
                    Vector3d closest, bary;
                    DistPoint3Triangle3.DistanceSqr(ref p, ref tri, out closest, out bary);
                    d = CertifiedTriangleBounds.PointTriangleUpper(p, tri.V0, tri.V1, tri.V2, bary.y, bary.z);
                }
                if (piece.Off[j] != 0) d = CertifiedTriangleBounds.up(d + piece.Off[j]);
                m = CertifiedTriangleBounds.max(m, d);
            }
            return m;
        }

        /// <summary> the patch bound gives up when the patch has more target triangles </summary>
        internal int MaxPatchTriangles = 256;
        /// <summary> the patch bound leaves out target triangles steeper than this (height range / projected size) </summary>
        const double MaxPatchSlope = 1000;
        /// <summary> the patch bound leaves out triangles thinner than this (doubled area / longest edge squared) </summary>
        const double MinPatchShape = 1e-4;

        // Upper bound from the target triangles under the triangle Q = (p0, p1, p2), seen along its normal n.
        // Why it is an upper bound of max over x in Q of d(x, Target):
        //  1. Projection: let Q' and t' be the projections of Q and of a target triangle t onto Q's plane, h the
        //     height along n. If t' is not degenerate, every y in t' has exactly one point z of t above it, and h is
        //     linear on t, so for y in Q' and t': |h(z)| <= the largest |h| at the corners of the clipped polygon
        //     t' with Q' (h is 0 on Q). If every x in Q has such a z (Q' covered by the t' of a set S), then
        //     d(x, Target) <= |x - z| = |h(z)| <= max over S of those corner heights.
        //  2. Coverage of Q' by S: S takes only triangles whose t' is positively oriented (doubled area above 1e-9
        //     of its box squared, so slivers and triangles seen edge on are left out) and not steeper than
        //     MaxPatchSlope. Let w(y) be the number of t' in S that contain y. Crossing an edge of a triangle of S,
        //     w changes only if that edge is a boundary edge: no neighbour, a neighbour not in S, or a neighbour of
        //     inconsistent orientation (the edge traversed the same way). Across an edge with the other orientation
        //     both positive t' lie on opposite sides, so one is left and one entered: w stays. DMesh3 has at most two
        //     triangles per edge, so this covers every edge; around a vertex all of whose edges are of the second
        //     kind the closed fan of positive triangles covers a disc (winding at least 1). Triangle soups (no shared
        //     edges) have only boundary edges and get no bound. So w is constant on any connected set that no
        //     boundary edge meets. If no boundary edge comes within `margin` of Q' (Q' is convex, so connected) and
        //     some clipped polygon is not empty (w >= 1 somewhere on Q'), then w >= 1 on all of Q': covered.
        //     Triangles that are not taken into S (box, orientation, slope) only add boundary edges, which are
        //     checked, so leaving one out can make the bound infinite, never wrong.
        //  3. Rounding (an estimate, not a derived error bound; the other bounds of the cascade carry no slack):
        //     everything is relative to p0; a slack of 16 * MaxPatchSlope ulps of the coordinates, times the shape
        //     factor of Q (longest edge squared / doubled area, about 1 / sin of its smallest angle), for the rounding
        //     of the projections and of the heights interpolated at the clip points (whose error grows with the
        //     slope of t and with 1 / angle at the corners of Q); thin Q (MinPatchShape) and steep t (MaxPatchSlope)
        //     are left out, so the slack stays below about 1e-7 of the coordinates. margin (1e-9 of Q's size) is
        //     for the 2D tests. The result is also never below the corners' distances (UpperBound).
        //  4. Boundary edges that touch Q' (PatchTouchingEdges): let E be Q' eroded by g = margin, the points of Q' at
        //     least g inside of all three edge lines (convex; not empty, because the inradius of a Q that passes
        //     MinPatchShape is above 3e-5 of its size). A boundary edge whose two end points are both less than g / 2
        //     inside of the same edge line of Q' lies in a half plane that does not meet E (the g / 2 between the two
        //     is for the rounding of the 2D tests, about 1e-15 of Q's size); every other boundary edge must stay more
        //     than margin away from Q', as in point 2. Then no boundary edge meets E, so w is constant on E, and it is
        //     at least 1 if one point of E is covered: the centroid of Q' is tested against the triangles of S (a
        //     centroid that the rounded test puts on an edge of a triangle of S has a covered point of E next to it).
        //     Every x in Q' is within r = g / sin(a / 2) of E, a the smallest angle of Q' (the corner of Q' is the
        //     farthest point), and sin(a / 2) >= sin(a) / 2 >= 1 / (2 shape), shape as in point 3. So with y in E
        //     nearest to x and z the point of Target above y: d(x, Target) <= |x - y| + |h(z)| <= 2 g shape + hmax
        //     (hmax is taken over the clip with all of Q', which contains E).
        // S grows from the corners' nearest triangles over shared edges, at most MaxPatchTriangles. +Infinity if
        // the coverage cannot be shown.
        internal double patch_bound(Vector3d p0, Vector3d p1, Vector3d p2, int n0, int n1, int n2)
        {
            Vector3d e1 = p1 - p0, e2 = p2 - p0;
            Vector3d nrm = e1.Cross(e2);
            double len1 = e1.Length, nlen = nrm.Length;
            double scale = Math.Max(len1, Math.Max(e2.Length, (p2 - p1).Length));
            // thin triangles are left out: the clip points at a corner of angle a move by about eps / a, so the
            // rounding of the heights grows with 1 / a (wrap-resolution bounds review: a = 2e-12 gave a bound
            // 1.6e-6 too low); the slack below grows with the same factor
            if (!(nlen > MinPatchShape * scale * scale) || !(len1 > 0))
                return double.PositiveInfinity;
            nrm /= nlen;
            Vector3d ux = e1 / len1, uy = nrm.Cross(ux);
            Vector2d q0 = Vector2d.Zero, q1 = new Vector2d(len1, 0), q2 = new Vector2d(e2.Dot(ux), e2.Dot(uy));
            double margin = 1e-9 * scale;
            AxisAlignedBox2d box = new AxisAlignedBox2d(q0); box.Contain(q1); box.Contain(q2);
            box.Expand(margin);

            // state of the target triangles seen: 1 = in S, 2 = rejected
            var state = new Dictionary<int, byte>();
            var inS = new List<int>();
            var stack = new Stack<int>();
            foreach (int s in new int[] { n0, n1, n2 })
                if (s >= 0 && Target.IsTriangle(s) && state.ContainsKey(s) == false) { state[s] = 0; stack.Push(s); }
            double hmax = 0, rmax = 0;
            bool hasHeight = false;
            // (PatchTouchingEdges) is the centroid of the triangle in a triangle of S?
            Vector2d centroid = (q0 + q1 + q2) / 3;
            bool centroidCovered = false;
            var clipped = new List<Vector3d>(9);
            var tmp = new List<Vector3d>(9);
            while (stack.Count > 0) {
                int tid = stack.Pop();
                Index3i tv = Target.GetTriangle(tid);
                Vector3d a = Target.GetVertex(tv.a) - p0, b = Target.GetVertex(tv.b) - p0, c = Target.GetVertex(tv.c) - p0;
                // (x, y) in the plane, z = height
                Vector3d ta = new Vector3d(a.Dot(ux), a.Dot(uy), a.Dot(nrm)), tb = new Vector3d(b.Dot(ux), b.Dot(uy), b.Dot(nrm)),
                    tc = new Vector3d(c.Dot(ux), c.Dot(uy), c.Dot(nrm));
                AxisAlignedBox2d tbox = new AxisAlignedBox2d(ta.xy); tbox.Contain(tb.xy); tbox.Contain(tc.xy);
                double area2 = (tb.x - ta.x) * (tc.y - ta.y) - (tb.y - ta.y) * (tc.x - ta.x);
                double tscale = Math.Max(tbox.Width, tbox.Height);
                // the slope of the height over the projection: |gradient| = |normal (x, y)| / normal z, normal z = area2.
                // Steep triangles, seen almost edge on, are left out: the rounding of the clipped heights grows with
                // the slope, which the slack below covers up to MaxPatchSlope
                Vector3d tn = (tb - ta).Cross(tc - ta);
                double slope = Math.Sqrt(tn.x * tn.x + tn.y * tn.y);
                if (tbox.Intersects(box) == false || !(area2 > 1e-9 * tscale * tscale) || !(slope <= MaxPatchSlope * area2)) {
                    state[tid] = 2;
                    continue;
                }
                state[tid] = 1;
                inS.Add(tid);
                rmax = Math.Max(rmax, Math.Max(a.Length, Math.Max(b.Length, c.Length)));
                if (inS.Count > MaxPatchTriangles)
                    return double.PositiveInfinity;
                // heights over the part of the projection inside the triangle
                clipped.Clear(); clipped.Add(ta); clipped.Add(tb); clipped.Add(tc);
                clip2(clipped, tmp, q0, q1); clip2(tmp, clipped, q1, q2); clip2(clipped, tmp, q2, q0);
                foreach (Vector3d v in tmp) {
                    hmax = Math.Max(hmax, Math.Abs(v.z));
                    hasHeight = true;
                }
                if (edge_side(ta.xy, tb.xy, centroid) >= 0 && edge_side(tb.xy, tc.xy, centroid) >= 0 && edge_side(tc.xy, ta.xy, centroid) >= 0)
                    centroidCovered = true;
                Index3i nb = Target.GetTriNeighbourTris(tid);
                for (int k = 0; k < 3; ++k)
                    if (nb[k] >= 0 && state.ContainsKey(nb[k]) == false) { state[nb[k]] = 0; stack.Push(nb[k]); }
            }
            // (no part of the triangle over S: not covered)
            if (hasHeight == false)
                return double.PositiveInfinity;
            // no boundary edge of S may meet the triangle (with PatchTouchingEdges: the triangle eroded by margin, point 4)
            bool touching = false;
            foreach (int tid in inS) {
                Index3i tv = Target.GetTriangle(tid);
                Index3i nb = Target.GetTriNeighbourTris(tid);
                for (int k = 0; k < 3; ++k) {
                    byte st;
                    // (an edge between triangles of S of inconsistent orientation counts as a boundary edge: both
                    // can lie on the same side of it)
                    if (nb[k] >= 0 && state.TryGetValue(nb[k], out st) && st == 1 && traverses(Target.GetTriangle(nb[k]), tv[(k + 1) % 3], tv[k]))
                        continue;
                    Vector3d a = Target.GetVertex(tv[k]) - p0, b = Target.GetVertex(tv[(k + 1) % 3]) - p0;
                    Vector2d sa = new Vector2d(a.Dot(ux), a.Dot(uy)), sb = new Vector2d(b.Dot(ux), b.Dot(uy));
                    if (segment_meets_triangle(sa, sb, q0, q1, q2, margin) == false)
                        continue;
                    if (PatchTouchingEdges == false || centroidCovered == false
                        || !(outside_edge(q0, q1, sa, sb, margin) || outside_edge(q1, q2, sa, sb, margin) || outside_edge(q2, q0, sa, sb, margin)))
                        return double.PositiveInfinity;
                    touching = true;
                }
            }
            // slack for the rounding of the projections and the clipped heights (relative to the coordinates, which
            // are taken relative to p0, and to the slope)
            double shape = scale * scale / nlen;       // about 1 / sin of the smallest angle, at most 1 / MinPatchShape
            double bound = hmax + 16 * MaxPatchSlope * shape * MathUtil.Epsilon * (scale + rmax + hmax);
            // (point 4: the points of the triangle outside of its eroded part)
            return touching ? bound + 2 * margin * shape : bound;
        }

        // ---- the certified patch bound (#848; docs/design/CERTIFIED_PATCH_BOUND.md) ----

        /// <summary>
        /// An enclosure [lo, hi] of lambda = P_a / (P_a - P_b) in [0, 1], the parameter of the crossing of the edge (a, b) of t' with a line,
        /// P_a, P_b the exact orientations of a and b against that line (CertifiedDet3 enclosures), if their signs are certified opposite
        /// (either order; both are negated then, which is exact, and lambda is the same function of the negated pair). lambda(P, R) =
        /// P / (P - R) increases in P and in R on P >= 0 >= R, so lo is its value at the lower ends, hi at the upper ends. Where
        /// P_1 - R_1 overflows, hi = 1.
        /// </summary>
        internal static bool lambda_enclosure(CertifiedDet3 pa, CertifiedDet3 pb, out double lo, out double hi)
        {
            lo = 0; hi = 1;
            int sa = pa.Sign, sb = pb.Sign;
            if (sa == 0 || sb == 0 || sa == sb) return false;
            // with the signs made P > 0 > R: P in [P0, P1], R in [R0, R1]
            double P0, P1, R0, R1;
            if (sa > 0) { P0 = pa.Lo; P1 = pa.Hi; R0 = pb.Lo; R1 = pb.Hi; }
            else { P0 = -pa.Hi; P1 = -pa.Lo; R0 = -pb.Hi; R1 = -pb.Lo; }
            lo = ExactInterval.Down(P0 / CertifiedTriangleBounds.up(P0 - R0));
            if (!(lo > 0)) lo = 0;
            double den = P1 - R1;
            if (den < double.PositiveInfinity) hi = Math.Min(1, CertifiedTriangleBounds.up(P1 / ExactInterval.Down(den)));
            return true;
        }

        // what is known of a target vertex v relative to Q = (p0, p1, p2): the sign of the projected orientation of (p_j, p_j+1, v) (v is
        // strictly left of the edge j of Q', that is inside its side, if +1), and lazily the value bound of det[e1, e2, v - p0]
        sealed class PatchVertex
        {
            public Vector3d P;
            public CertifiedDet3 Q0, Q1, Q2;
            public CertifiedDet3 H;
            public bool HasH;
            public CertifiedDet3 Q(int j) { return (j == 0) ? Q0 : ((j == 1) ? Q1 : Q2); }
            public bool Inside => Q0.Sign > 0 && Q1.Sign > 0 && Q2.Sign > 0;
            public bool Outside => Q0.Sign < 0 || Q1.Sign < 0 || Q2.Sign < 0;
        }

        // a target triangle of S with the rows of its edges and the signs of its edges against the corners of Q
        sealed class PatchTriangle
        {
            public int Tid;
            public PatchVertex V0, V1, V2;
            public Vector3d E0, E1, E2;                      // fl(v[k+1] - v[k])
            public double Dt;                                // a lower bound of T(a, b, c) > 0
            public CertifiedDet3[] Side;                     // Side[3 k + i]: orientation of (v[k], v[k+1], p_i); null until needed
            public PatchVertex V(int k) { return (k == 0) ? V0 : ((k == 1) ? V1 : V2); }
            public Vector3d Edge(int k) { return (k == 0) ? E0 : ((k == 1) ? E1 : E2); }
        }

        /// <summary>
        /// The patch bound with every step certified (#848): never below the largest distance from a point of the exact triangle with the
        /// given double corners to Target, rounding included, or +infinity. Same argument as patch_bound (points 1 and 2 of its comment,
        /// real arithmetic), with no frame and no margin: all orientation tests are signs of the 3x3 determinants T(p, q, r) =
        /// det[q - p, r - p, w] of input doubles, w = fl(e1 x e2) (any double vector would do), with a derived running error bound
        /// (CertifiedDet3); a doubtful sign counts as "not shown". The heights are bounded at a superset of the vertices of the clipped
        /// polygons, by the exact gap formulas. Section numbers: docs/design/CERTIFIED_PATCH_BOUND.md
        /// </summary>
        internal double certified_patch_bound(Vector3d p0, Vector3d p1, Vector3d p2, int n0, int n1, int n2)
        {
            Vector3d[] p = { p0, p1, p2 };
            // the rounded rows (each one rounding per entry, section 3): the edges of Q in order, e1 = p1 - p0, e2 = p2 - p0
            Vector3d e1 = p1 - p0, e2 = p2 - p0;
            Vector3d[] erow = { e1, p2 - p1, p0 - p2 };
            Vector3d w = e1.Cross(e2);
            if (!w.IsFinite) return double.PositiveInfinity;
            // Q must be positively oriented along w: T(p0, p1, p2) > 0 (section 4, step 1)
            CertifiedDet3 tq = CertifiedDet3.Compute(e1, e2, w);
            if (tq.Sign <= 0) return double.PositiveInfinity;
            double dq = tq.Lo;
            if (!(dq > 0)) return double.PositiveInfinity;
            double wlen = CertifiedTriangleBounds.LengthUpper(Vector3d.Zero, w);
            double fw = CertifiedTriangleBounds.up(wlen / dq);            // |gap| <= fw |det[e1, e2, z - p0]| (section 6)
            if (!(fw < double.PositiveInfinity)) return double.PositiveInfinity;

            // the box test that limits the growth of S is a heuristic in doubles (any choice of S is sound, section 4): the
            // projection of the triangles onto the plane of Q along w
            double len1 = e1.Length, wl = w.Length;
            if (!(len1 > 0) || !(wl > 0)) return double.PositiveInfinity;
            Vector3d unit = w / wl;
            Vector3d ux = e1 / len1, uy = unit.Cross(ux);
            Vector2d q0 = Vector2d.Zero, q1 = new Vector2d(len1, 0), q2 = new Vector2d(e2.Dot(ux), e2.Dot(uy));
            double scale = Math.Max(len1, Math.Max(e2.Length, erow[1].Length));
            AxisAlignedBox2d box = new AxisAlignedBox2d(q0); box.Contain(q1); box.Contain(q2);
            box.Expand(1e-9 * scale);

            // the orientation of (v[k], v[k+1], p_i) of the triangle t of S: negative if p_i is certainly outside that edge of t'
            CertifiedDet3 side(PatchTriangle t, int k, int i)
            {
                if (t.Side == null) t.Side = new CertifiedDet3[9];
                // (a computed result has E > 0: at least the underflow term A, or +infinity; E == 0 is an unset entry)
                if (t.Side[3 * k + i].E == 0)
                    t.Side[3 * k + i] = CertifiedDet3.Compute(t.Edge(k), p[i] - t.V(k).P, w);
                return t.Side[3 * k + i];
            }
            // an upper bound of |det[e1, e2, v - p0]| = |N_Q . (v - p0)| (section 6)
            double valueH(PatchVertex v)
            {
                if (!v.HasH) { v.H = CertifiedDet3.Compute(e1, e2, v.P - p0); v.HasH = true; }
                return v.H.AbsUpper;
            }
            // g_V: an upper bound of the gap |z - x| at the vertex z = v of a target triangle, x the point of Q below it
            double gapV(PatchVertex v) { return CertifiedTriangleBounds.up(fw * valueH(v)); }
            // g_C: the gap at the crossing of the edge (a, b) of t' with the line of the edge j of Q' (section 6): the larger of the two
            // vertices' gaps (any lambda in [0, 1]), or, where the signs of a and b against that line are certainly opposite, the
            // gap at the enclosed lambda = P_a / (P_a - P_b), the smaller of the two
            double gapC(PatchVertex a, PatchVertex b, int j)
            {
                double first = CertifiedTriangleBounds.max(gapV(a), gapV(b));
                CertifiedDet3 pa = a.Q(j), pb = b.Q(j);
                if (!lambda_enclosure(pa, pb, out double lo, out double hi)) return first;
                double sA = valueH(a), sB = valueH(b);
                double tight = CertifiedTriangleBounds.up(fw * CertifiedTriangleBounds.up(
                    CertifiedTriangleBounds.up(CertifiedTriangleBounds.up(1 - lo) * sA) + CertifiedTriangleBounds.up(hi * sB)));
                return Math.Min(first, tight);
            }

            var verts = new Dictionary<int, PatchVertex>();
            PatchVertex vertex(int vid)
            {
                if (verts.TryGetValue(vid, out PatchVertex pv)) return pv;
                pv = new PatchVertex() { P = Target.GetVertex(vid) };
                pv.Q0 = CertifiedDet3.Compute(erow[0], pv.P - p0, w);
                pv.Q1 = CertifiedDet3.Compute(erow[1], pv.P - p1, w);
                pv.Q2 = CertifiedDet3.Compute(erow[2], pv.P - p2, w);
                verts[vid] = pv;
                return pv;
            }

            // state of the target triangles seen: 0 = pushed, 1 = in S, 2 = rejected
            var state = new Dictionary<int, byte>();
            var inS = new List<PatchTriangle>();
            var stack = new Stack<int>();
            foreach (int s in new int[] { n0, n1, n2 })
                if (s >= 0 && Target.IsTriangle(s) && state.ContainsKey(s) == false) { state[s] = 0; stack.Push(s); }
            while (stack.Count > 0) {
                int tid = stack.Pop();
                Index3i tv = Target.GetTriangle(tid);
                Vector3d a = Target.GetVertex(tv.a), b = Target.GetVertex(tv.b), c = Target.GetVertex(tv.c);
                Vector3d ra = a - p0, rb = b - p0, rc = c - p0;
                Vector2d sa = new Vector2d(ra.Dot(ux), ra.Dot(uy)), sb = new Vector2d(rb.Dot(ux), rb.Dot(uy)), sc = new Vector2d(rc.Dot(ux), rc.Dot(uy));
                AxisAlignedBox2d tbox = new AxisAlignedBox2d(sa); tbox.Contain(sb); tbox.Contain(sc);
                // t joins S only if T(a, b, c) > 0 for certain (section 4, step 2); slivers and triangles seen edge on are left out
                Vector3d eab = b - a, ebc = c - b, eca = a - c;
                CertifiedDet3 tt = default;
                bool take = tbox.Intersects(box);
                if (take) {
                    tt = CertifiedDet3.Compute(eab, -eca, w);
                    take = tt.Sign > 0 && tt.Lo > 0;
                }
                if (!take) { state[tid] = 2; continue; }
                state[tid] = 1;
                if (inS.Count >= MaxPatchTriangles)
                    return double.PositiveInfinity;
                var pt = new PatchTriangle() { Tid = tid, E0 = eab, E1 = ebc, E2 = eca, Dt = tt.Lo, V0 = vertex(tv.a), V1 = vertex(tv.b), V2 = vertex(tv.c) };
                inS.Add(pt);
                Index3i nb = Target.GetTriNeighbourTris(tid);
                for (int k = 0; k < 3; ++k)
                    if (nb[k] >= 0 && state.ContainsKey(nb[k]) == false) { state[nb[k]] = 0; stack.Push(nb[k]); }
            }
            if (inS.Count == 0)
                return double.PositiveInfinity;

            // no boundary edge of S may meet Q' (section 4, step 3): a certified strict separation
            foreach (PatchTriangle t in inS) {
                Index3i tv = Target.GetTriangle(t.Tid);
                Index3i nb = Target.GetTriNeighbourTris(t.Tid);
                for (int k = 0; k < 3; ++k) {
                    byte st;
                    // (an edge between triangles of S of inconsistent orientation counts as a boundary edge: both can lie on the same side)
                    if (nb[k] >= 0 && state.TryGetValue(nb[k], out st) && st == 1 && traverses(Target.GetTriangle(nb[k]), tv[(k + 1) % 3], tv[k]))
                        continue;
                    PatchVertex a = t.V(k), b = t.V((k + 1) % 3);
                    bool separated = false;
                    // the segment strictly outside one edge of Q'
                    for (int j = 0; j < 3 && !separated; ++j)
                        separated = a.Q(j).Sign < 0 && b.Q(j).Sign < 0;
                    // or Q' strictly on one side of the line of the segment
                    if (!separated) {
                        int s0 = side(t, k, 0).Sign, s1 = side(t, k, 1).Sign, s2 = side(t, k, 2).Sign;
                        separated = s0 != 0 && s0 == s1 && s1 == s2;
                    }
                    if (!separated)
                        return double.PositiveInfinity;
                }
            }

            // a witness that Q' meets some t' of S (section 4, step 4): a vertex strictly inside Q', or a corner of Q strictly inside a t'
            bool witness = false;
            foreach (PatchTriangle t in inS)
                if (t.V0.Inside || t.V1.Inside || t.V2.Inside) { witness = true; break; }
            for (int ti = 0; ti < inS.Count && !witness; ++ti)
                for (int i = 0; i < 3 && !witness; ++i)
                    witness = side(inS[ti], 0, i).Sign > 0 && side(inS[ti], 1, i).Sign > 0 && side(inS[ti], 2, i).Sign > 0;
            if (!witness)
                return double.PositiveInfinity;

            // the gaps at a superset of the vertices of the clipped polygons (section 6)
            double result = 0;
            foreach (PatchTriangle t in inS) {
                // all three vertices strictly inside Q': the clipped polygon is t' itself
                if (t.V0.Inside && t.V1.Inside && t.V2.Inside) {
                    for (int k = 0; k < 3; ++k)
                        result = CertifiedTriangleBounds.max(result, gapV(t.V(k)));
                    continue;
                }
                // t' certainly outside one edge of Q': it adds nothing
                bool outside = false;
                for (int j = 0; j < 3 && !outside; ++j)
                    outside = t.V0.Q(j).Sign < 0 && t.V1.Q(j).Sign < 0 && t.V2.Q(j).Sign < 0;
                if (outside) continue;
                // (V) the vertices of t' that are not certainly outside Q'
                for (int k = 0; k < 3; ++k)
                    if (!t.V(k).Outside)
                        result = CertifiedTriangleBounds.max(result, gapV(t.V(k)));
                // (Q) the corners of Q' that are not certainly outside t'
                for (int i = 0; i < 3; ++i) {
                    if (side(t, 0, i).Sign < 0 || side(t, 1, i).Sign < 0 || side(t, 2, i).Sign < 0) continue;
                    // |gap| = |w| |det[b - a, c - a, p_i - a]| / T(a, b, c), the corner's point above it in the plane of t
                    CertifiedDet3 h = CertifiedDet3.Compute(t.E0, -t.E2, p[i] - t.V0.P);
                    double g = CertifiedTriangleBounds.up(CertifiedTriangleBounds.up(wlen * h.AbsUpper) / t.Dt);
                    result = CertifiedTriangleBounds.max(result, g);
                }
                // (C) the crossings of an edge of t' with an edge of Q', unless they are certainly disjoint
                for (int k = 0; k < 3; ++k) {
                    PatchVertex a = t.V(k), b = t.V((k + 1) % 3);
                    for (int j = 0; j < 3; ++j) {
                        int sa = a.Q(j).Sign, sb = b.Q(j).Sign;
                        if (sa != 0 && sa == sb) continue;
                        int sj = side(t, k, j).Sign, sj1 = side(t, k, (j + 1) % 3).Sign;
                        if (sj != 0 && sj == sj1) continue;
                        result = CertifiedTriangleBounds.max(result, gapC(a, b, j));
                    }
                }
            }
            return result;
        }

        // does the triangle t have the edge a -> b in its order?
        static bool traverses(Index3i t, int a, int b)
        {
            return (t.a == a && t.b == b) || (t.b == a && t.c == b) || (t.c == a && t.a == b);
        }

        // doubled signed area of (a, b, p): positive if p is left of a -> b
        static double edge_side(Vector2d a, Vector2d b, Vector2d p)
        {
            return (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
        }

        // clip the polygon (x, y, height) to the left side of the line a -> b (Sutherland-Hodgman); the height is
        // interpolated linearly
        static void clip2(List<Vector3d> poly, List<Vector3d> outPoly, Vector2d a, Vector2d b)
        {
            outPoly.Clear();
            int n = poly.Count;
            for (int k = 0; k < n; ++k) {
                Vector3d p = poly[k], r = poly[(k + 1) % n];
                double dp = edge_side(a, b, p.xy), dr = edge_side(a, b, r.xy);
                if (dp >= 0) outPoly.Add(p);
                if ((dp > 0 && dr < 0) || (dp < 0 && dr > 0))
                    outPoly.Add(p + (dp / (dp - dr)) * (r - p));
            }
        }

        // are both end points of the segment ab less than margin / 2 inside of the line pq (the inside is on its left)?
        internal static bool outside_edge(Vector2d p, Vector2d q, Vector2d a, Vector2d b, double margin)
        {
            double limit = 0.5 * margin * p.Distance(q);
            return edge_side(p, q, a) < limit && edge_side(p, q, b) < limit;
        }

        // does the segment (a, b) come within margin of the closed triangle (q0, q1, q2) (counter-clockwise)?
        static bool segment_meets_triangle(Vector2d a, Vector2d b, Vector2d q0, Vector2d q1, Vector2d q2, double margin)
        {
            // an end point inside, or the segment within margin of an edge
            if (edge_side(q0, q1, a) >= 0 && edge_side(q1, q2, a) >= 0 && edge_side(q2, q0, a) >= 0) return true;
            return segment_distance(a, b, q0, q1) <= margin || segment_distance(a, b, q1, q2) <= margin
                || segment_distance(a, b, q2, q0) <= margin;
        }

        static double segment_distance(Vector2d a, Vector2d b, Vector2d c, Vector2d d)
        {
            double s1 = edge_side(a, b, c), s2 = edge_side(a, b, d), s3 = edge_side(c, d, a), s4 = edge_side(c, d, b);
            if (((s1 > 0 && s2 < 0) || (s1 < 0 && s2 > 0)) && ((s3 > 0 && s4 < 0) || (s3 < 0 && s4 > 0)))
                return 0;
            return Math.Min(Math.Min(point_segment(c, a, b), point_segment(d, a, b)), Math.Min(point_segment(a, c, d), point_segment(b, c, d)));
        }

        static double point_segment(Vector2d p, Vector2d a, Vector2d b)
        {
            Vector2d ab = b - a;
            double l2 = ab.LengthSquared;
            double t = (l2 > 0) ? MathUtil.Clamp((p - a).Dot(ab) / l2, 0, 1) : 0;
            return p.Distance(a + t * ab);
        }


        /// <summary>
        /// Certified interval [lower, upper] of the largest distance to Target over the triangle (a, b, c):
        /// lower is the distance of a point of the triangle (a corner or a subdivision point, returned in
        /// worst), and no point of the triangle is farther than upper. Branch and bound as in
        /// MeshHausdorffDistance, restricted to this triangle: the piece with the largest upper bound is split
        /// into 4 until upper - lower &lt;= tol or after maxSubdivisions splits (then false, with a wider but
        /// still valid interval). d_i and n_i are the corner distances and nearest triangles in spatial, whose
        /// mesh must be Target. Sequential and deterministic, so it can run in parallel over triangles.
        /// Non-finite corners give NaN. A piece whose bound is NaN (rounding in a degenerate piece) counts as
        /// unbounded, so upper can be +Infinity if it cannot be resolved within the budget.
        /// </summary>
        public bool MaxDistance(DMeshAABBTree3 spatial, Vector3d a, Vector3d b, Vector3d c, double da, double db, double dc,
            int na, int nb, int nc, double tol, int maxSubdivisions, out double lower, out double upper, out Vector3d worst)
        {
            if (spatial.Mesh != Target)
                throw new ArgumentException("TriangleDeviationBounds.MaxDistance: spatial is not built on Target");
            worst = a;
            lower = upper = double.NaN;
            if (!(a.IsFinite && b.IsFinite && c.IsFinite) || !(MathUtil.IsFinite(da) && MathUtil.IsFinite(db) && MathUtil.IsFinite(dc)))
                return false;
            lower = da;
            if (db > lower) { lower = db; worst = b; }
            if (dc > lower) { lower = dc; worst = c; }

            var heap = new DeviationMaxHeap<Item>();
            Item root = new Item() { P0 = a, P1 = b, P2 = c, D0 = da, D1 = db, D2 = dc, N0 = na, N1 = nb, N2 = nc };
            push(heap, root, lower);
            int splits = 0;
            while (heap.Count > 0 && heap.TopKey > lower + tol && splits < maxSubdivisions) {
                Item t = heap.Pop();
                splits++;
                Vector3d m01 = 0.5 * (t.P0 + t.P1), m12 = 0.5 * (t.P1 + t.P2), m20 = 0.5 * (t.P2 + t.P0);
                double d01, d12, d20; int n01, n12, n20;
                query(spatial, m01, double.MaxValue, out d01, out n01);
                query(spatial, m12, double.MaxValue, out d12, out n12);
                query(spatial, m20, double.MaxValue, out d20, out n20);
                if (d01 > lower) { lower = d01; worst = m01; }
                if (d12 > lower) { lower = d12; worst = m12; }
                if (d20 > lower) { lower = d20; worst = m20; }
                push(heap, new Item() { P0 = t.P0, P1 = m01, P2 = m20, D0 = t.D0, D1 = d01, D2 = d20, N0 = t.N0, N1 = n01, N2 = n20 }, lower);
                push(heap, new Item() { P0 = m01, P1 = t.P1, P2 = m12, D0 = d01, D1 = t.D1, D2 = d12, N0 = n01, N1 = t.N1, N2 = n12 }, lower);
                push(heap, new Item() { P0 = m20, P1 = m12, P2 = t.P2, D0 = d20, D1 = d12, D2 = t.D2, N0 = n20, N1 = n12, N2 = t.N2 }, lower);
                push(heap, new Item() { P0 = m01, P1 = m12, P2 = m20, D0 = d01, D1 = d12, D2 = d20, N0 = n01, N1 = n12, N2 = n20 }, lower);
            }
            // pieces dropped or still in the heap below lower cannot exceed it (lower only grows)
            upper = Math.Max(lower, (heap.Count > 0) ? heap.TopKey : 0);
            // the same test as the loop, so that a stop by it always counts as converged
            return !(upper > lower + tol);
        }

        /// <summary>
        /// MaxDistance with a certified upper bound (#1814): upper is never below the exact largest distance to Target over the exact
        /// triangle (a, b, c), rounding included. The scheme of MeshHausdorffDistance.OneSided, on one triangle: the corner bounds
        /// ua, ub, uc are certified upper bounds of the corners' distances to their triangles na, nb, nc
        /// (CertifiedTriangleBounds.PointTriangleUpper), a subdivision point is the rounded midpoint of its parents
        /// (gs.HausdorffRounding.Midpoint) and carries the bound off of how far it may be from the exact triangle (MidOff), each piece's
        /// bound is the certified cascade (Certified) plus its largest off (gs.HausdorffRounding.TriangleUpper), and upper is the
        /// largest of lower, the bounds of the pieces not refined further and of the stuck ones; a piece dropped because its bound is
        /// at most lower is covered by lower. lower stays the largest computed (floating-point) distance of a corner or subdivision
        /// point, da, db, dc being the corners' computed distances. Needs Certified and PointDistance. Sequential and deterministic.
        /// </summary>
        internal bool MaxDistanceCertified(DMeshAABBTree3 spatial, Vector3d a, Vector3d b, Vector3d c, double da, double db, double dc,
            double ua, double ub, double uc, int na, int nb, int nc, double tol, int maxSubdivisions,
            out double lower, out double upper, out Vector3d worst)
        {
            if (spatial.Mesh != Target)
                throw new ArgumentException("TriangleDeviationBounds.MaxDistanceCertified: spatial is not built on Target");
            if (!Certified || !PointDistance)
                throw new InvalidOperationException("TriangleDeviationBounds.MaxDistanceCertified needs Certified and PointDistance");
            worst = a;
            lower = upper = double.NaN;
            if (!(a.IsFinite && b.IsFinite && c.IsFinite) || !(MathUtil.IsFinite(da) && MathUtil.IsFinite(db) && MathUtil.IsFinite(dc)))
                return false;
            lower = da;
            if (db > lower) { lower = db; worst = b; }
            if (dc > lower) { lower = dc; worst = c; }
            // a corner bound that is not finite (an overflow in PointTriangleUpper): unresolved, counted as far (+infinity), not as non-finite input
            if (!(MathUtil.IsFinite(ua) && MathUtil.IsFinite(ub) && MathUtil.IsFinite(uc))) {
                upper = double.PositiveInfinity;
                return false;
            }

            var heap = new DeviationMaxHeap<Item>();
            double stuck = 0;
            push_certified(heap, new Item() { P0 = a, P1 = b, P2 = c, D0 = ua, D1 = ub, D2 = uc, N0 = na, N1 = nb, N2 = nc }, lower);
            int splits = 0;
            while (heap.Count > 0 && heap.TopKey > lower + tol && splits < maxSubdivisions) {
                Item t = heap.Pop();
                splits++;
                double e01, e12, e20;
                Vector3d m01 = gs.HausdorffRounding.Midpoint(t.P0, t.P1, out e01), m12 = gs.HausdorffRounding.Midpoint(t.P1, t.P2, out e12), m20 = gs.HausdorffRounding.Midpoint(t.P2, t.P0, out e20);
                double o01 = gs.HausdorffRounding.MidOff(t.O0, t.O1, e01), o12 = gs.HausdorffRounding.MidOff(t.O1, t.O2, e12), o20 = gs.HausdorffRounding.MidOff(t.O2, t.O0, e20);
                double d01, d12, d20, u01, u12, u20; int n01, n12, n20;
                certified_query(spatial, m01, out d01, out n01, out u01);
                certified_query(spatial, m12, out d12, out n12, out u12);
                certified_query(spatial, m20, out d20, out n20, out u20);
                if (d01 > lower) { lower = d01; worst = m01; }
                if (d12 > lower) { lower = d12; worst = m12; }
                if (d20 > lower) { lower = d20; worst = m20; }
                Item[] children = {
                    new Item() { P0 = t.P0, P1 = m01, P2 = m20, D0 = t.D0, D1 = u01, D2 = u20, N0 = t.N0, N1 = n01, N2 = n20, O0 = t.O0, O1 = o01, O2 = o20 },
                    new Item() { P0 = m01, P1 = t.P1, P2 = m12, D0 = u01, D1 = t.D1, D2 = u12, N0 = n01, N1 = t.N1, N2 = n12, O0 = o01, O1 = t.O1, O2 = o12 },
                    new Item() { P0 = m20, P1 = m12, P2 = t.P2, D0 = u20, D1 = u12, D2 = t.D2, N0 = n20, N1 = n12, N2 = t.N2, O0 = o20, O1 = o12, O2 = t.O2 },
                    new Item() { P0 = m01, P1 = m12, P2 = m20, D0 = u01, D1 = u12, D2 = u20, N0 = n01, N1 = n12, N2 = n20, O0 = o01, O1 = o12, O2 = o20 } };
                foreach (Item ch in children) {
                    double ub2 = CertifiedPieceUpper(ch.P0, ch.P1, ch.P2, ch.D0, ch.D1, ch.D2, ch.N0, ch.N1, ch.N2, ch.O0, ch.O1, ch.O2, lower);
                    if (ub2 <= lower)
                        continue;
                    // (a piece that cannot be split in doubles, or whose corners may be off by more than the tolerance: its gap cannot
                    // close, as in MeshHausdorffDistance.OneSided; its bound is kept in upper)
                    bool same = (ch.P0 == t.P0 && ch.P1 == t.P1 && ch.P2 == t.P2) || (ch.P0 == t.P1 && ch.P1 == t.P2 && ch.P2 == t.P0) || (ch.P0 == t.P2 && ch.P1 == t.P0 && ch.P2 == t.P1);
                    if (same || Math.Max(ch.O0, Math.Max(ch.O1, ch.O2)) > tol)
                        stuck = Math.Max(stuck, double.IsNaN(ub2) ? double.MaxValue : ub2);
                    else
                        heap.Push(double.IsNaN(ub2) ? double.PositiveInfinity : ub2, ch);
                }
            }
            // pieces dropped or still in the heap below lower cannot exceed it (lower only grows)
            upper = Math.Max(Math.Max(lower, stuck), (heap.Count > 0) ? heap.TopKey : 0);
            return !(upper > lower + tol);
        }

        /// <summary>
        /// gs.HausdorffRounding.TriangleUpper for the certified cascade, with a shortcut that only skips work: the cascade's value is the
        /// smallest of u0 (the witness pieces), u1 and u2, each a certified bound by itself. If the smaller of the cheap u1, u2 plus the
        /// off already reaches threshold, the piece is not refined or kept either way (the full minimum is at most as large), so that
        /// valid bound is returned without computing u0; otherwise the value is exactly TriangleUpper's.
        /// </summary>
        internal double CertifiedPieceUpper(Vector3d p0, Vector3d p1, Vector3d p2, double d0, double d1, double d2, int n0, int n1, int n2,
            double o0, double o1, double o2, double threshold)
        {
            double o = Math.Max(o0, Math.Max(o1, o2));
            if (!(n0 == n1 && n1 == n2)) {
                double dmax = CertifiedTriangleBounds.max(d0, CertifiedTriangleBounds.max(d1, d2));
                double e01 = CertifiedTriangleBounds.LengthUpper(p0, p1), e12 = CertifiedTriangleBounds.LengthUpper(p1, p2),
                    e20 = CertifiedTriangleBounds.LengthUpper(p2, p0);
                double u1 = Math.Min(CertifiedTriangleBounds.up(d0 + CertifiedTriangleBounds.max(e01, e20)),
                    Math.Min(CertifiedTriangleBounds.up(d1 + CertifiedTriangleBounds.max(e01, e12)), CertifiedTriangleBounds.up(d2 + CertifiedTriangleBounds.max(e12, e20))));
                double u2 = CertifiedTriangleBounds.up(dmax + CertifiedTriangleBounds.CoveringUpper(p0, p1, p2, e01, e12, e20));
                double uq = Math.Min(u1, u2);
                double bq = (o > 0) ? gs.HausdorffRounding.Up(uq + o) : uq;
                if (bq <= threshold)
                    return bq;
            }
            double u = UpperBound(p0, p1, p2, d0, d1, d2, n0, n1, n2, threshold);
            return (o > 0) ? gs.HausdorffRounding.Up(u + o) : u;
        }

        void push_certified(DeviationMaxHeap<Item> heap, Item t, double lower)
        {
            double ub = CertifiedPieceUpper(t.P0, t.P1, t.P2, t.D0, t.D1, t.D2, t.N0, t.N1, t.N2, t.O0, t.O1, t.O2, lower);
            if (!(ub <= lower))
                heap.Push(double.IsNaN(ub) ? double.PositiveInfinity : ub, t);
        }

        // as MeshHausdorffDistance.OneSided.query: the computed distance (the length to the closest point) and a certified upper bound of it
        void certified_query(DMeshAABBTree3 spatial, Vector3d p, out double d, out int tid, out double u)
        {
            tid = spatial.FindNearestTriangleByClosestPoint(p, out d);
            DistPoint3Triangle3 q = MeshQueries.TriangleDistance(Target, tid, p);
            u = CertifiedTriangleBounds.PointTriangleUpper(p, q.Triangle.V0, q.Triangle.V1, q.Triangle.V2, q.TriangleBaryCoords.y, q.TriangleBaryCoords.z);
        }

        // push a piece unless its upper bound shows that it cannot exceed lower
        void push(DeviationMaxHeap<Item> heap, Item t, double lower)
        {
            double ub = UpperBound(t.P0, t.P1, t.P2, t.D0, t.D1, t.D2, t.N0, t.N1, t.N2, lower);
            if (!(ub <= lower))
                heap.Push(double.IsNaN(ub) ? double.PositiveInfinity : ub, t);
        }



        /// <summary>
        /// Is every point of the triangle (a, b, c) within eps of Target? Conservative: answers false if
        /// that cannot be shown with maxDepth levels of subdivision.
        /// </summary>
        public bool IsWithin(DMeshAABBTree3 spatial, Vector3d a, Vector3d b, Vector3d c, double eps, int maxDepth = 10)
        {
            return IsWithin(spatial, a, b, c, eps, maxDepth, null);
        }

        /// <summary>
        /// Nearest-triangle results within one distance (MaxDist) in one tree, shared by the queries of several
        /// IsWithin calls and their callers' samples, eg the triangles of one Reducer collapse: they share corners and
        /// edge midpoints. Thread-safe; a result is the one the tree search gives for the same point, distance and
        /// tree, so the answers are the same as without the cache (a cache of another distance or tree is not used).
        /// </summary>
        internal sealed class QueryCache
        {
            internal readonly double MaxDist;
            internal readonly DMeshAABBTree3 Tree;
            internal readonly System.Collections.Concurrent.ConcurrentDictionary<Vector3d, (double d, int tid)> Results =
                new System.Collections.Concurrent.ConcurrentDictionary<Vector3d, (double d, int tid)>(4, 64);
            /// <summary> (tests) lookups and hits, and the hits of IsWithin calls </summary>
            internal int Lookups, Hits, IsWithinHits;
            internal QueryCache(DMeshAABBTree3 tree, double maxDist) { Tree = tree; MaxDist = maxDist; }

            /// <summary> stores the result of a tree search the caller made (FindNearestTriangle(p, out distSqr, MaxDist)) </summary>
            internal void Put(Vector3d p, int tid, double distSqr)
            {
                System.Threading.Interlocked.Increment(ref Lookups);
                Results.TryAdd(p, (distance(tid, distSqr), tid));
            }
        }

        // the distance as query_tree reports it
        static double distance(int tid, double distSqr) { return (tid >= 0) ? Math.Sqrt(distSqr) : double.MaxValue; }

        /// <summary> the nearest triangle of p within cache.MaxDist (-1 if none) and its distance (MaxValue if none) </summary>
        internal int NearestWithin(DMeshAABBTree3 spatial, Vector3d p, QueryCache cache, out double d)
        {
            int tid;
            query(spatial, p, cache.MaxDist, out d, out tid, cache.Tree == spatial ? cache : null);
            return tid;
        }

        /// <summary> IsWithin with the tree queries shared through cache (null: none; a cache of another distance is not used) </summary>
        internal bool IsWithin(DMeshAABBTree3 spatial, Vector3d a, Vector3d b, Vector3d c, double eps, int maxDepth, QueryCache cache)
        {
            return IsWithin(spatial, a, b, c, eps, maxDepth, cache, false);
        }

        // pieces the serial walk of IsWithin(.., parallel: true) takes before it hands the rest to several threads: a triangle that is
        // certified within this many pieces is not worth the cost of a parallel loop
        internal const int ParallelWarmupPieces = 64;

        /// <summary>
        /// IsWithin with the tree queries shared through cache. parallel: after ParallelWarmupPieces pieces the open pieces are
        /// checked on several threads. The answer is the same as of the serial walk, whatever the threads do: the walk takes the
        /// same pieces (a piece is split, passes or fails by its own corners alone), and the answer is true iff none of them fails
        /// (the first failure only ends the walk early), so it does not depend on the order or on the number of threads
        /// </summary>
        internal bool IsWithin(DMeshAABBTree3 spatial, Vector3d a, Vector3d b, Vector3d c, double eps, int maxDepth, QueryCache cache, bool parallel)
        {
            if (cache != null && (cache.MaxDist != eps || cache.Tree != spatial)) cache = null;
            Stack<Item> stack = new Stack<Item>();
            Item root = new Item() { P0 = a, P1 = b, P2 = c, Depth = 0, OnEdge = 7 };
            if (query(spatial, a, eps, out root.D0, out root.N0, cache, true) > eps) return false;
            if (query(spatial, b, eps, out root.D1, out root.N1, cache, true) > eps) return false;
            if (query(spatial, c, eps, out root.D2, out root.N2, cache, true) > eps) return false;
            stack.Push(root);
            if (!parallel)
                return walk(spatial, stack, eps, maxDepth, cache, int.MaxValue, null);
            if (!walk(spatial, stack, eps, maxDepth, cache, ParallelWarmupPieces, null))
                return false;
            if (stack.Count == 0)
                return true;
            // the open pieces, in rounds: each is walked for ParallelRoundPieces pieces on its own stack, what is left goes to the next round
            // (balanced work: the open pieces are of very different sizes); a failure of one walk stops the others at their next piece
            System.Threading.Interlocked.Increment(ref parallelHandoffs);
            Item[] open = stack.ToArray();
            bool failed = false;
            while (open.Length > 0 && !failed) {
                Item[][] rest = new Item[open.Length][];
                Item[] current = open;
                gParallel.ForRange(current.Length, (k) => {
                    if (System.Threading.Volatile.Read(ref failed))
                        return;
                    var own = new Stack<Item>();
                    own.Push(current[k]);
                    if (!walk(spatial, own, eps, maxDepth, cache, ParallelRoundPieces, () => System.Threading.Volatile.Read(ref failed)))
                        System.Threading.Volatile.Write(ref failed, true);
                    else if (own.Count > 0)
                        rest[k] = own.ToArray();
                });
                var next = new List<Item>();
                foreach (Item[] r in rest)
                    if (r != null) next.AddRange(r);
                open = next.ToArray();
            }
            return !failed;
        }

        long parallelHandoffs;
        /// <summary> (tests) the parallel walks that went past the warm-up and used several tasks </summary>
        internal long ParallelHandoffs => System.Threading.Interlocked.Read(ref parallelHandoffs);

        // the pieces a task walks in one round of the parallel walk
        internal const int ParallelRoundPieces = 128;

        // the loop of IsWithin: pops pieces until the stack is empty (true), a piece fails (false), or maxPieces pieces were taken (true,
        // the rest stays on the stack); stop(): another thread's walk has failed (the answer is then false anyway, what is returned is not used)
        bool walk(DMeshAABBTree3 spatial, Stack<Item> stack, double eps, int maxDepth, QueryCache cache, int maxPieces, Func<bool> stop)
        {
            int taken = 0;
            while (stack.Count > 0 && taken < maxPieces) {
                if (stop != null && (taken & 15) == 15 && stop())
                    return true;
                ++taken;
                Item t = stack.Pop();
                if (UpperBound(t.P0, t.P1, t.P2, t.D0, t.D1, t.D2, t.N0, t.N1, t.N2, eps) <= eps)
                    continue;
                if (t.Depth >= maxDepth)
                    return false;
                Vector3d m01 = 0.5 * (t.P0 + t.P1), m12 = 0.5 * (t.P1 + t.P2), m20 = 0.5 * (t.P2 + t.P0);
                double d01, d12, d20; int n01, n12, n20;
                int e = t.OnEdge;
                if (query(spatial, m01, eps, out d01, out n01, (e & 1) != 0 ? cache : null, true) > eps) return false;
                if (query(spatial, m12, eps, out d12, out n12, (e & 2) != 0 ? cache : null, true) > eps) return false;
                if (query(spatial, m20, eps, out d20, out n20, (e & 4) != 0 ? cache : null, true) > eps) return false;
                int depth = t.Depth + 1;
                stack.Push(new Item() { P0 = t.P0, P1 = m01, P2 = m20, D0 = t.D0, D1 = d01, D2 = d20, N0 = t.N0, N1 = n01, N2 = n20, Depth = depth, OnEdge = e & 5 });
                stack.Push(new Item() { P0 = m01, P1 = t.P1, P2 = m12, D0 = d01, D1 = t.D1, D2 = d12, N0 = n01, N1 = t.N1, N2 = n12, Depth = depth, OnEdge = e & 3 });
                stack.Push(new Item() { P0 = m20, P1 = m12, P2 = t.P2, D0 = d20, D1 = d12, D2 = t.D2, N0 = n20, N1 = n12, N2 = t.N2, Depth = depth, OnEdge = e & 6 });
                stack.Push(new Item() { P0 = m01, P1 = m12, P2 = m20, D0 = d01, D1 = d12, D2 = d20, N0 = n01, N1 = n12, N2 = n20, Depth = depth, OnEdge = 0 });
            }
            return true;
        }

        struct Item
        {
            public Vector3d P0, P1, P2;
            public double D0, D1, D2;
            public int N0, N1, N2;
            // (MaxDistanceCertified) how far the rounded corners may be from the exact triangle's points they stand for
            public double O0, O1, O2;
            public int Depth;
            // (IsWithin with a cache) which edges lie on the original triangle's edges: 1 = P0P1, 2 = P1P2, 4 = P2P0.
            // Only points there can be shared with another triangle; interior points skip the cache
            public int OnEdge;
        }

        // nearest triangle within maxDist (the tree search prunes everything farther); MaxValue if none
        double query(DMeshAABBTree3 spatial, Vector3d p, double maxDist, out double d, out int tid)
        {
            return query(spatial, p, maxDist, out d, out tid, null);
        }

        double query(DMeshAABBTree3 spatial, Vector3d p, double maxDist, out double d, out int tid, QueryCache cache, bool fromIsWithin = false)
        {
            if (cache != null) {
                (double d, int tid) r;
                System.Threading.Interlocked.Increment(ref cache.Lookups);
                if (cache.Results.TryGetValue(p, out r)) {
                    System.Threading.Interlocked.Increment(ref cache.Hits);
                    if (fromIsWithin) System.Threading.Interlocked.Increment(ref cache.IsWithinHits);
                    d = r.d; tid = r.tid; return d;
                }
                query_tree(spatial, p, maxDist, out d, out tid);
                cache.Results.TryAdd(p, (d, tid));
                return d;
            }
            return query_tree(spatial, p, maxDist, out d, out tid);
        }

        double query_tree(DMeshAABBTree3 spatial, Vector3d p, double maxDist, out double d, out int tid)
        {
            double distSqr;
            tid = spatial.FindNearestTriangle(p, out distSqr, maxDist);
            d = distance(tid, distSqr);
            return d;
        }


        internal struct Corners
        {
            public Vector3d P0, P1, P2;
            public double D0, D1, D2;
            public int N0, N1, N2;
        }

        // upper bound of the distance over a convex polygon (a piece of the triangle), using only the
        // candidate triangles: the best single candidate, or a split by a plane between two candidates
        double polygon_bound(List<Vector3d> poly, List<int> cand, int depth, ref Corners corners, double threshold)
        {
            double best = double.MaxValue;
            foreach (int tid in cand)
                best = Math.Min(best, max_distance(poly, tid, ref corners));
            if (cand.Count < 2 || depth >= 2 || best <= threshold)
                return best;
            for (int i = 0; i < cand.Count; ++i)
                for (int j = i + 1; j < cand.Count; ++j) {
                    Vector3d origin, normal;
                    if (separating_plane(cand[i], cand[j], out origin, out normal) == false)
                        continue;
                    List<Vector3d> pi, pj;
                    clip(poly, origin, normal, out pi, out pj);
                    List<int> ci = new List<int>(), cj = new List<int>();
                    foreach (int c in cand)
                        ((c == cand[i] || (c != cand[j] && normal.Dot(Target.GetTriCentroid(c) - origin) >= 0)) ? ci : cj).Add(c);
                    double bi = (pi.Count >= 3) ? polygon_bound(pi, ci, depth + 1, ref corners, threshold) : 0;
                    if (bi >= best) continue;
                    double bj = (pj.Count >= 3) ? polygon_bound(pj, cj, depth + 1, ref corners, threshold) : 0;
                    best = Math.Min(best, Math.Max(bi, bj));
                }
            return best;
        }

        // max over the polygon corners of the distance to triangle tid (known corner distances are reused)
        double max_distance(List<Vector3d> poly, int tid, ref Corners k)
        {
            double m = 0;
            foreach (Vector3d p in poly) {
                double d;
                if (p == k.P0 && k.N0 == tid) d = k.D0;
                else if (p == k.P1 && k.N1 == tid) d = k.D1;
                else if (p == k.P2 && k.N2 == tid) d = k.D2;
                else d = PointDistance ? point_distance(tid, p) : Math.Sqrt(MeshQueries.TriDistanceSqr(Target, tid, p));
                m = Math.Max(m, d);
            }
            return m;
        }

        // the distance from p to its closest point on triangle tid, |p - c|: never below the distance to the triangle by more than the
        // rounding of c (about 2^-52 of the triangle's coordinates, more for slivers), where the square root of the quadratic form cancels to about
        // 2^-26 E for points near the triangle (#873)
        double point_distance(int tid, Vector3d p)
        {
            Index3i tv = Target.GetTriangle(tid);
            Triangle3d tri = new Triangle3d(Target.GetVertex(tv.a), Target.GetVertex(tv.b), Target.GetVertex(tv.c));
            Vector3d closest, bary;
            DistPoint3Triangle3.DistanceSqr(ref p, ref tri, out closest, out bary);
            return p.Distance(closest);
        }

        // plane between target triangles ti and tj, normal towards ti. Adjacent: the plane through the shared
        // edge that bisects the angle between them (points on ti's side are nearer to ti); otherwise the
        // bisector of their centroids. Any plane gives a valid bound, this one gives a tight one.
        bool separating_plane(int ti, int tj, out Vector3d origin, out Vector3d normal)
        {
            Index3i a = Target.GetTriangle(ti), b = Target.GetTriangle(tj);
            int s0 = -1, s1 = -1, oi = -1, oj = -1;
            for (int k = 0; k < 3; ++k) {
                if (a[k] == b.a || a[k] == b.b || a[k] == b.c) { if (s0 < 0) s0 = a[k]; else s1 = a[k]; } else oi = a[k];
                if (b[k] != a.a && b[k] != a.b && b[k] != a.c) oj = b[k];
            }
            if (s1 >= 0 && oi >= 0 && oj >= 0) {
                Vector3d e0 = Target.GetVertex(s0), e = (Target.GetVertex(s1) - e0).Normalized;
                Vector3d wi = Target.GetVertex(oi) - e0, wj = Target.GetVertex(oj) - e0;
                wi = (wi - wi.Dot(e) * e).Normalized; wj = (wj - wj.Dot(e) * e).Normalized;
                normal = wi - wj;
                origin = e0;
                if (normal.Length > 1e-6) {
                    normal.Normalize();
                    return true;
                }
            }
            Vector3d ci = Target.GetTriCentroid(ti), cj = Target.GetTriCentroid(tj);
            normal = ci - cj;
            origin = 0.5 * (ci + cj);
            if (normal.Length < 1e-12)
                return false;
            normal.Normalize();
            return true;
        }

        // split a convex polygon by the plane: positive side and negative side (with the cut points)
        static void clip(List<Vector3d> poly, Vector3d origin, Vector3d normal, out List<Vector3d> pos, out List<Vector3d> neg)
        {
            pos = new List<Vector3d>(); neg = new List<Vector3d>();
            int n = poly.Count;
            for (int k = 0; k < n; ++k) {
                Vector3d a = poly[k], b = poly[(k + 1) % n];
                double da = normal.Dot(a - origin), db = normal.Dot(b - origin);
                if (da >= 0) pos.Add(a);
                if (da <= 0) neg.Add(a);
                if ((da > 0 && db < 0) || (da < 0 && db > 0)) {
                    Vector3d x = a + (da / (da - db)) * (b - a);
                    pos.Add(x); neg.Add(x);
                }
            }
        }

        // largest distance from a point of the triangle to its nearest corner: the circumradius for an
        // acute triangle, otherwise half the longest edge
        internal static double covering_radius(double a, double b, double c)
        {
            double l = Math.Max(a, Math.Max(b, c));
            double a2 = a * a, b2 = b * b, c2 = c * c, l2 = l * l;
            bool acute = (a2 + b2 + c2 - l2) > l2;
            if (acute) {
                double s = 0.5 * (a + b + c);
                double area2 = s * (s - a) * (s - b) * (s - c);
                if (area2 > 0) {
                    double R = a * b * c / (4 * Math.Sqrt(area2));
                    return Math.Max(R, 0.5 * l);
                }
            }
            return 0.5 * l;
        }
    }


    /// <summary> binary max-heap of (key, item); ties pop in a fixed order, so the use is deterministic </summary>
    internal class DeviationMaxHeap<T>
    {
        List<double> keys = new List<double>();
        List<T> items = new List<T>();
        public int Count { get { return keys.Count; } }
        public double TopKey { get { return keys[0]; } }

        public void Push(double key, T item)
        {
            keys.Add(key); items.Add(item);
            int i = keys.Count - 1;
            while (i > 0) {
                int p = (i - 1) / 2;
                if (keys[p] >= keys[i]) break;
                swap(i, p); i = p;
            }
        }

        public T Pop()
        {
            T top = items[0];
            int last = keys.Count - 1;
            swap(0, last);
            keys.RemoveAt(last); items.RemoveAt(last);
            int i = 0, n = keys.Count;
            while (true) {
                int l = 2 * i + 1, r = l + 1, m = i;
                if (l < n && keys[l] > keys[m]) m = l;
                if (r < n && keys[r] > keys[m]) m = r;
                if (m == i) break;
                swap(i, m); i = m;
            }
            return top;
        }

        void swap(int i, int j)
        {
            double k = keys[i]; keys[i] = keys[j]; keys[j] = k;
            T t = items[i]; items[i] = items[j]; items[j] = t;
        }
    }
}
