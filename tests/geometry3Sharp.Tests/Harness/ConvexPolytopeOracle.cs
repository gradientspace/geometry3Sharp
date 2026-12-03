using System;
using System.Collections.Generic;
using System.Linq;
using g3;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Test oracle: a bounded convex polytope given as an intersection of half-spaces n . x &lt;= b, built by clipping a box
    /// face by face (Sutherland-Hodgman per face, plus the cap polygon of each cut). Independent of the library's offset and
    /// boolean code; double precision. Exactly repeated planes are dropped, and a vertex within OnPlane of a cutting plane
    /// counts as on it (kept, and a corner of the cap), so planes through vertices (touching bevels, symmetric boxes) are
    /// handled; a cut that leaves nothing strictly inside gives the empty polytope, and one that leaves points inside but no
    /// consistent cap (fewer than three distinct points on the cutting plane) throws.
    /// Unit scale only: the tolerances (1e-12 to 1e-9) are absolute, for coordinates of order 1.
    /// </summary>
    public static class ConvexPolytopeOracle
    {
        /// <summary> the distance within which a vertex counts as on a cutting plane </summary>
        public const double OnPlane = 1e-12;

        /// <summary> the faces (outward counter-clockwise loops) of the intersection of the half-spaces with the box [-r, r]^3 </summary>
        public static List<List<Vector3d>> Faces(IEnumerable<(Vector3d n, double b)> halfSpaces, double r = 100)
        {
            var faces = new List<List<Vector3d>>();
            Vector3d[] c = {
                new Vector3d(-r, -r, -r), new Vector3d(r, -r, -r), new Vector3d(r, r, -r), new Vector3d(-r, r, -r),
                new Vector3d(-r, -r, r), new Vector3d(r, -r, r), new Vector3d(r, r, r), new Vector3d(-r, r, r) };
            int[][] quads = { new[] { 0, 3, 2, 1 }, new[] { 4, 5, 6, 7 }, new[] { 0, 1, 5, 4 }, new[] { 2, 3, 7, 6 }, new[] { 1, 2, 6, 5 }, new[] { 0, 4, 7, 3 } };
            foreach (var q in quads)
                faces.Add(q.Select(i => c[i]).ToList());
            var seen = new List<(Vector3d n, double b)>();
            foreach (var (n, b) in halfSpaces) {
                if (seen.Any(h => (h.n - n).Length <= 1e-12 && Math.Abs(h.b - b) <= 1e-12))
                    continue;                                   // (the same half-space again)
                seen.Add((n, b));
                double side(Vector3d x) { double s = n.Dot(x) - b; return Math.Abs(s) <= OnPlane ? 0 : s; }
                bool cuts = faces.Any(f => f.Any(x => side(x) > 0));
                var next = new List<List<Vector3d>>();
                var cut = new List<Vector3d>();
                foreach (var f in faces) {
                    var g = new List<Vector3d>();
                    for (int i = 0; i < f.Count; ++i) {
                        Vector3d p = f[i], q = f[(i + 1) % f.Count];
                        double sp = side(p), sq = side(q);
                        if (sp <= 0) g.Add(p);
                        if (sp == 0) cut.Add(p);
                        if ((sp < 0 && sq > 0) || (sp > 0 && sq < 0)) {
                            Vector3d x = p + (sp / (sp - sq)) * (q - p);
                            g.Add(x);
                            cut.Add(x);
                        }
                    }
                    // (a face that only touches the plane keeps its points; drop repeats of the same point)
                    var gd = new List<Vector3d>();
                    foreach (var x in g)
                        if (gd.Count == 0 || (x - gd[gd.Count - 1]).Length > 1e-12) gd.Add(x);
                    if (gd.Count > 1 && (gd[0] - gd[gd.Count - 1]).Length <= 1e-12) gd.RemoveAt(gd.Count - 1);
                    if (gd.Count >= 3) next.Add(gd);
                }
                cut = cut.Aggregate(new List<Vector3d>(), (acc, x) => { if (!acc.Any(y => (y - x).Length <= 1e-12)) acc.Add(x); return acc; });
                if (cuts && cut.Count < 3) {
                    // nothing strictly inside the half-space: the polytope is cut to nothing (or to a touching face, edge or
                    // point of zero volume); otherwise the cut is inconsistent
                    if (!faces.Any(f => f.Any(x => side(x) < 0)) || Math.Abs(Volume(faces)) <= 1e-15)
                        return new List<List<Vector3d>>();     // (or already flat: zero volume before this cut)
                    throw new ArgumentException($"plane {n} . x <= {b} cuts, but leaves no cap: not a consistent convex cut");
                }
                if (cuts && cut.Count >= 3) {
                    // the cap: the cut points ordered counter-clockwise around n (outward)
                    Vector3d ctr = Vector3d.Zero;
                    foreach (var x in cut) ctr += x;
                    ctr /= cut.Count;
                    Vector3d u = (cut[0] - ctr).Normalized, w = n.Normalized.Cross(u);
                    var cap = cut.OrderBy(x => Math.Atan2((x - ctr).Dot(w), (x - ctr).Dot(u))).ToList();
                    var dedup = new List<Vector3d>();
                    foreach (var x in cap)
                        if (dedup.Count == 0 || (x - dedup[dedup.Count - 1]).Length > 1e-12) dedup.Add(x);
                    if (dedup.Count > 1 && (dedup[0] - dedup[dedup.Count - 1]).Length <= 1e-12) dedup.RemoveAt(dedup.Count - 1);
                    if (dedup.Count >= 3) next.Add(dedup);
                }
                faces = next;
            }
            return faces;
        }

        public static double Volume(List<List<Vector3d>> faces)
        {
            double v = 0;
            foreach (var f in faces)
                for (int i = 1; i + 1 < f.Count; ++i)
                    v += f[0].Dot(f[i].Cross(f[i + 1]));
            return v / 6;
        }

        public static List<Vector3d> Vertices(List<List<Vector3d>> faces, double weld = 1e-9)
        {
            var vs = new List<Vector3d>();
            foreach (var f in faces)
                foreach (var p in f)
                    if (!vs.Any(q => (q - p).Length <= weld)) vs.Add(p);
            return vs;
        }

        /// <summary> a closed welded triangle mesh of the faces (fan triangulation; vertices welded within weld) </summary>
        public static DMesh3 Mesh(List<List<Vector3d>> faces, double weld = 1e-9)
        {
            var m = new DMesh3();
            var ids = new List<(Vector3d p, int id)>();
            int id_of(Vector3d p)
            {
                foreach (var (q, id) in ids)
                    if ((q - p).Length <= weld) return id;
                int nid = m.AppendVertex(p);
                ids.Add((p, nid));
                return nid;
            }
            foreach (var f in faces) {
                var fi = f.Select(id_of).ToList();
                for (int i = 1; i + 1 < fi.Count; ++i)
                    m.AppendTriangle(fi[0], fi[i], fi[i + 1]);
            }
            return m;
        }

        /// <summary>
        /// k half-spaces tangent to spheres of radius in [0.8, 1.2] around the origin: the six axis directions, randomly tilted,
        /// and k - 6 random directions; bounded by the axis-like ones
        /// </summary>
        public static List<(Vector3d n, double b)> Random(Random rnd, int k)
        {
            var hs = new List<(Vector3d n, double b)>();
            Vector3d rdir() => new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1);
            foreach (var a in new[] { Vector3d.AxisX, -Vector3d.AxisX, Vector3d.AxisY, -Vector3d.AxisY, Vector3d.AxisZ, -Vector3d.AxisZ })
                hs.Add(((a + 0.35 * rdir()).Normalized, 0.8 + 0.4 * rnd.NextDouble()));
            while (hs.Count < k) {
                Vector3d n = rdir();
                if (n.Length < 0.2) continue;
                hs.Add((n.Normalized, 0.8 + 0.4 * rnd.NextDouble()));
            }
            return hs;
        }

        /// <summary> the half-spaces whose plane holds a face of the polytope (at least three of its vertices) </summary>
        public static List<(Vector3d n, double b)> Active(List<(Vector3d n, double b)> hs, List<List<Vector3d>> faces)
        {
            var vs = Vertices(faces);
            return hs.Where(h => vs.Count(v => Math.Abs(h.n.Dot(v) - h.b) <= 1e-9) >= 3).ToList();
        }

        public static List<(Vector3d n, double b)> Shifted(List<(Vector3d n, double b)> hs, double d) => hs.Select(h => (h.n, h.b + d)).ToList();
    }
}
