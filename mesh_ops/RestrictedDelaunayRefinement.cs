// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using gs;

namespace g3
{
    /// <summary>
    /// Certified restricted Delaunay refinement of a clean closed mesh S, stage 1b (docs/design/CERTIFIED_REMESHING.md sections 4,
    /// 14 and 14.9). Internal; the public API comes later. Delaunay3 with SymbolicPerturbation; the restricted Voronoi diagram
    /// by exact clipping (ExactRestrictedVoronoi); the rules, worst first by a floating-point key:
    ///   R0 a box corner's cell meets S; R1 the topological ball property: (E') a Voronoi edge meets S more than once, (F') a
    ///   Voronoi facet meets S in something other than one arc, (C') a cell meets S in something other than one disk;
    ///   R2 a surface Delaunay ball or a restricted cell with a point farther than r_max (DistanceAbove1-3); R3 a restricted
    ///   facet with circumradius / shortest edge above rho (RadiusEdgeAbove).
    /// An insertion closer than h_min to a sample is refused and the element is not retried until it changes. The output D is
    /// the set of restricted facets; Certified means (TBP), R0 and R2 hold at the end: D is then homeomorphic to S (Theorem A)
    /// and within r_max of it both ways (Theorem D). The facets that R3 could not fix are counted as exempt (Theorem E).
    ///
    /// Sources: J.-D. Boissonnat, S. Oudot, "Provably good sampling and meshing of surfaces", Graphical Models 67, 2005;
    /// S.-W. Cheng, T. K. Dey, E. A. Ramos, T. Ray, "Sampling and meshing a surface with guaranteed topology and geometry",
    /// SoCG 2004; T. K. Dey, J. A. Levine, "Delaunay meshing of piecewise smooth complexes without expensive predicates",
    /// Algorithms 2(4), 2009; H. Edelsbrunner, N. Shah, "Triangulating topological spaces", IJCGA 7, 1997 (papers only).
    /// </summary>
    internal sealed class RestrictedDelaunayRefinement
    {
        internal enum ResultStatus { NotComputed, Certified, Uncertified, InvalidInput, LimitReached }

        /// <summary> the largest surface Delaunay ball radius and band width (required, &gt; 0) </summary>
        internal double RMax;
        /// <summary> the radius-edge bound (default 1: angles of at least 30 degrees) </summary>
        internal double Rho = 1;
        /// <summary> the separation floor (0: r_max / 16) </summary>
        internal double HMin;
        /// <summary> the largest number of samples, box corners included (the result is LimitReached beyond; at most 2^21, the
        /// range of the site triple keys; more than 8) </summary>
        internal int MaxSamples = 1 << 20;
        /// <summary> the limit in force: MaxSamples, at most 2^21 </summary>
        internal int SampleLimit => MaxSamples < 1 << 21 ? MaxSamples : 1 << 21;
        /// <summary> tests: after every accepted insertion, compare the updated cells with a full exact recompute (slow) </summary>
        internal bool CheckEachInsertion;
        /// <summary> tests: only the facet rules (R0, (E'), R2 of the balls, R3), no rounds of the cell rules </summary>
        internal bool FacetRulesOnly;

        internal ResultStatus Status;
        internal DMesh3 Output;
        internal ExactRestrictedVoronoi Diagram;
        internal int Inserted, Refused, CheckedInsertions, CheckMismatches;
        /// <summary> the violations left at the end </summary>
        internal int BadEdges, BadArcs, BadCells, CornerCells, FarBalls, FarCells, ExemptFacets, RestrictedFacets;
        /// <summary> restricted facets the output mesh refused (non-manifold or duplicate: 0 unless the code is wrong), and
        /// output vertices that are not exactly the certified sites scaled back (a coordinate in the subnormal range, or an
        /// overflow) or that have a nonzero coordinate below 2^-970; the status is then Uncertified </summary>
        internal int OutputErrors;
        /// <summary> the power of two the input was scaled by (S = input * 2^-ScaleExponent, exactly): every computation runs on
        /// S, the output is scaled back; Diagram is in the frame of S </summary>
        internal int ScaleExponent;

        Delaunay3 dt;
        ExactRestrictedVoronoi rvd;
        double hmin, rmax;
        int limitCount;
        readonly List<int> removed = new List<int>(), added = new List<int>();
        readonly Heap facetQueue = new Heap();
        Dictionary<long, int> facetVersion = new Dictionary<long, int>(EdgeKeyComparer.Instance);
        Dictionary<long, int> refusedFacet = new Dictionary<long, int>(EdgeKeyComparer.Instance);
        int[] siteVersion = new int[0], refusedSite = new int[0];
        int hint = -1;

        /// <summary>
        /// refines the mesh. InvalidInput unless the parameters are finite (RMax &gt; 0, Rho &gt; 0 with rho^2 finite and
        /// normal, HMin &gt;= 0, 8 &lt; MaxSamples), the coordinates finite and the mesh clean (MeshRobustRepair.NotCleanReason empty, self-intersections
        /// included: closed, no bowties, consistently oriented, not inside out, no triangle whose area is below 1e-12 of the
        /// squared diagonal, so none is exactly degenerate: the planes of Lemma Z exist), and unless the exact scaling by a power
        /// of two (largest coordinate in [1, 2)) keeps every coordinate, RMax and HMin (no subnormal loss; 16 r_max^2 and
        /// 8 h_min finite, h_min at least 2^-100 of it; the largest coordinate below 2^1020). Vertices without triangles are not
        /// on S and are ignored.
        /// </summary>
        internal void Compute(DMesh3 input)
        {
            Status = ResultStatus.NotComputed; Output = null; Diagram = null;
            Inserted = Refused = CheckedInsertions = CheckMismatches = OutputErrors = ScaleExponent = 0;
            BadEdges = BadArcs = BadCells = CornerCells = FarBalls = FarCells = ExemptFacets = RestrictedFacets = 0;
            facetQueue.Clear(); facetVersion = new Dictionary<long, int>(EdgeKeyComparer.Instance); refusedFacet = new Dictionary<long, int>(EdgeKeyComparer.Instance);
            siteVersion = new int[0]; refusedSite = new int[0]; hint = -1;
            DMesh3 S = scaled_input(input);
            if (S == null) { Status = ResultStatus.InvalidInput; return; }
            limitCount = SampleLimit;

            AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
            foreach (int v in S.VertexIndices()) box.Contain(S.GetVertex(v));
            double margin = box.Diagonal.Length;   // at most 4 sqrt(3): the coordinates of S are below 2 in magnitude
            if (!(margin >= 8 * hmin)) margin = 8 * hmin;
            box = new AxisAlignedBox3d(box.Min - new Vector3d(margin, margin, margin), box.Max + new Vector3d(margin, margin, margin));
            dt = new Delaunay3(box);
            dt.SymbolicPerturbation = true;
            dt.RefinementSupport = true;
            // the initial sample: input vertices in id order, each one not within 4 r_max of an earlier choice along the mesh
            // (a breadth-first search over the edges, through vertices within that distance), then Insert's separation
            // (4 r_max) for the choices that are close across the surface
            var marked = new bool[S.MaxVertexID];
            var bfs = new List<int>();
            var verts = new List<int>();
            foreach (int v in S.VertexIndices()) verts.Add(v);
            // the vertex neighbours from the triangles (each edge twice: harmless)
            var nbrs = new List<int>[S.MaxVertexID];
            foreach (int t in S.TriangleIndices()) {
                Index3i tv = S.GetTriangle(t);
                for (int k = 0; k < 3; ++k) {
                    int a = tv[k], b = tv[(k + 1) % 3];
                    (nbrs[a] ?? (nbrs[a] = new List<int>())).Add(b);
                    (nbrs[b] ?? (nbrs[b] = new List<int>())).Add(a);
                }
            }
            double sep2 = 16 * rmax * rmax;
            bool limit = false;
            for (int x = 0; x < verts.Count; ++x) {
                int v = verts[x];
                if (marked[v] || nbrs[v] == null) continue;   // (a vertex without triangles is not on S)
                Vector3d pv = S.GetVertex(v);
                bfs.Clear(); bfs.Add(v); marked[v] = true;
                for (int k = 0; k < bfs.Count; ++k) {
                    List<int> nb = nbrs[bfs[k]];
                    for (int m = 0; m < nb.Count; ++m) {
                        int u = nb[m];
                        if (!marked[u] && ExactRestrictedVoronoi.D2(S.GetVertex(u), pv) < sep2) { marked[u] = true; bfs.Add(u); }
                    }
                }
                if (dt.Insert(pv, hint, 4 * rmax, out int nv) == Delaunay3.InsertResult.Inserted) Inserted++;
                if (dt.VertexCount >= limitCount) { limit = true; break; }
            }
            rvd = new ExactRestrictedVoronoi(S, dt, rmax);
            Diagram = rvd;
            rvd.ComputeAll();
            var sites = new List<int>();
            var fixes = new Heap();
            var fixPoint = new Vector3d[0];
            while (!limit) {
                if (!drain_facets()) { limit = true; break; }
                if (FacetRulesOnly) break;
                sites.Clear();
                rvd.TakeDirtySites(sites);
                sites.Sort();
                fixes.Clear();
                if (fixPoint.Length < dt.VertexCount) fixPoint = new Vector3d[2 * dt.VertexCount];
                for (int k = 0; k < sites.Count; ++k) {
                    int i = sites[k];
                    grow(i);
                    if (refusedSite[i] == siteVersion[i] + 1) continue;
                    if (site_violation(i, out Vector3d x, out double key)) { fixes.Push(key, i, siteVersion[i]); fixPoint[i] = x; }
                }
                if (fixes.Count == 0) break;
                int accepted = 0;
                while (fixes.Count > 0) {
                    fixes.Pop(out long id, out int ver);
                    int i = (int)id;
                    if (siteVersion[i] != ver) continue;          // changed by an earlier fix: re-evaluated next round
                    if (insert(fixPoint[i])) accepted++;
                    else refusedSite[i] = siteVersion[i] + 1;
                    if (dt.VertexCount >= limitCount) { limit = true; break; }
                }
                if (limit) break;
                if (accepted == 0) break;
            }
            final_check();
            Output = build_output();
            bool clean = BadEdges == 0 && BadArcs == 0 && BadCells == 0 && CornerCells == 0 && FarBalls == 0 && FarCells == 0 && OutputErrors == 0;
            Status = limit ? ResultStatus.LimitReached : clean ? ResultStatus.Certified : ResultStatus.Uncertified;
        }

        // the input scaled exactly by 2^-e (its largest coordinate in [1, 2)), with rmax and hmin; null if invalid (see Compute)
        DMesh3 scaled_input(DMesh3 input)
        {
            // (an infinite RMax, Rho or HMin fails the checks of 16 r_max^2, rho^2 and 8 h_min below)
            if (!(RMax > 0) || !(Rho > 0) || !(HMin >= 0) || MaxSamples <= 8 || input.TriangleCount == 0) return null;
            // e from the vertices on S (with triangles) only; every coordinate must be finite
            int nv = input.MaxVertexID, nt = input.MaxTriangleID;
            var onS = new bool[nv];
            for (int t = 0; t < nt; ++t) {
                if (!input.IsTriangle(t)) continue;
                Index3i tv = input.GetTriangle(t);
                onS[tv.a] = onS[tv.b] = onS[tv.c] = true;
            }
            double big = 0;
            for (int v = 0; v < nv; ++v) {
                if (!input.IsVertex(v)) continue;
                Vector3d p = input.GetVertex(v);
                for (int k = 0; k < 3; ++k) { double a = Math.Abs(p[k]); if (!(a <= double.MaxValue)) return null; if (onS[v] && a > big) big = a; }
            }
            if (!(big > 0)) return null;
            if (MeshRobustRepair.FindDefects(input, true) != MeshRobustRepair.Defects.None) return null;
            int e = MathUtil.FloorLog2(big);
            // the sites lie on S (coordinates below 2) apart from heuristic points of btpi, which Delaunay3 refuses outside the
            // box: scaled back by 2^e &lt;= 2^1019 the sites of S stay finite; a non-finite output coordinate is an OutputError
            if (e > 1019) return null;
            var S = new DMesh3(input, false, MeshComponents.None);
            for (int v = 0; v < nv; ++v) {
                if (!S.IsVertex(v)) continue;
                if (!onS[v]) { S.SetVertex(v, Vector3d.Zero); continue; }   // (not on S: ignored, see Compute)
                Vector3d p = S.GetVertex(v), q = new Vector3d(ExactPoint3.ScaleB(p.x, -e), ExactPoint3.ScaleB(p.y, -e), ExactPoint3.ScaleB(p.z, -e));
                if (ExactPoint3.ScaleB(q.x, e) != p.x || ExactPoint3.ScaleB(q.y, e) != p.y || ExactPoint3.ScaleB(q.z, e) != p.z) return null;
                S.SetVertex(v, q);
            }
            rmax = ExactPoint3.ScaleB(RMax, -e);
            double h = HMin > 0 ? HMin : RMax / 16;
            hmin = ExactPoint3.ScaleB(h, -e);
            // h_min >= 2^-100 (of the largest coordinate's power of two): with the triangle areas of the clean gate no length
            // that the float construction of the kind-3 points (btpi, of degree 5) sees underflows
            if (ExactPoint3.ScaleB(rmax, e) != RMax || ExactPoint3.ScaleB(hmin, e) != h || !(hmin >= 7.8886090522101181e-31)) return null;   // 2^-100
            if (!(16 * rmax * rmax <= double.MaxValue) || !(8 * hmin <= double.MaxValue)) return null;
            // rho^2 (the R3 test reads it) finite and normal
            if (!(Rho * Rho <= double.MaxValue) || !(Rho * Rho >= 2.2250738585072014e-308)) return null;
            ScaleExponent = e;
            return S;
        }

        void grow(int i)
        {
            if (i < siteVersion.Length) return;
            int n = Math.Max(2 * siteVersion.Length, i + 16);
            Array.Resize(ref siteVersion, n); Array.Resize(ref refusedSite, n);
        }

        bool insert(Vector3d x)
        {
            removed.Clear(); added.Clear();
            var res = dt.Insert(x, hint, hmin, out int nv, removed, added);
            if (res != Delaunay3.InsertResult.Inserted) { Refused++; return false; }
            Inserted++;
            hint = -1;
            rvd.Update(nv, added);
            if (CheckEachInsertion) {
                var full = new ExactRestrictedVoronoi(rvd.Surface, dt, rmax);
                full.ComputeAll();
                CheckedInsertions++;
                CheckMismatches += ExactRestrictedVoronoi.Differences(rvd, full);
            }
            queue_changed_facets();
            // the sites whose cells changed get a new version (a refused fix is retried only after a change)
            List<int> ch = rvd.LastChanged;
            for (int k = 0; k < ch.Count; ++k) { grow(ch[k]); siteVersion[ch[k]]++; }
            return true;
        }

        readonly List<long> changed = new List<long>();
        readonly List<ExactRestrictedVoronoi.Point> pts = new List<ExactRestrictedVoronoi.Point>();
        readonly List<int> ptTris = new List<int>();

        void queue_changed_facets()
        {
            changed.Clear();
            rvd.TakeChangedFacets(changed);
            for (int k = 0; k < changed.Count; ++k) {
                long key = changed[k];
                facetVersion.TryGetValue(key, out int ver);
                facetVersion[key] = ++ver;
                if (!facet_points(key)) continue;
                ExactRestrictedVoronoi.TripleOf(key, out int a, out _, out _);
                facetQueue.Push(farthest(a, out _), key, ver);
            }
        }

        // the kind-3 points of the triple, from the cell of its smallest site; false if none
        bool facet_points(long key)
        {
            ExactRestrictedVoronoi.TripleOf(key, out int a, out int b, out int c);
            pts.Clear(); ptTris.Clear();
            List<ExactRestrictedVoronoi.Piece> cell = rvd.Cell(a);
            for (int k = 0; k < cell.Count; ++k)
                foreach (var q in cell[k].V)
                    if (q.Kind == 3 && q.A == b && q.B == c) { pts.Add(q); ptTris.Add(cell[k].T); }
            return pts.Count > 0;
        }

        double farthest(int a, out int which)
        {
            Vector3d pa = dt.GetVertex(a);
            double best = -1; which = 0;
            for (int k = 0; k < pts.Count; ++k) { double d = ExactRestrictedVoronoi.D2(pts[k].P, pa); if (d > best) { best = d; which = k; } }
            return best;
        }

        // the facet rules R0, (E'), R2, R3 in queue order; false if the sample limit was reached
        bool drain_facets()
        {
            queue_changed_facets();
            while (facetQueue.Count > 0) {
                facetQueue.Pop(out long key, out int ver);
                if (facetVersion[key] != ver) continue;
                if (refusedFacet.TryGetValue(key, out int rv) && rv == ver) continue;
                if (!facet_points(key)) continue;
                if (facet_violation(key) == 0) continue;
                ExactRestrictedVoronoi.TripleOf(key, out int a, out _, out _);
                farthest(a, out int w);
                if (!insert(pts[w].P)) refusedFacet[key] = ver;
                if (dt.VertexCount >= limitCount) return false;
            }
            return true;
        }

        // 0 none, 1 a corner (R0), 2 (E'), 3 a ball above r_max (R2), 4 radius-edge above rho (R3); on the points in pts
        int facet_violation(long key)
        {
            ExactRestrictedVoronoi.TripleOf(key, out int a, out int b, out int c);
            if (a < 8) return 1;
            if (pts.Count > 1) return 2;
            if (pts[0].Far) return 3;
            return radius_edge_above(a, b, c) ? 4 : 0;
        }

        bool radius_edge_above(int a, int b, int c)
        {
            Vector3d pa = dt.GetVertex(a), pb = dt.GetVertex(b), pc = dt.GetVertex(c);
            var k = new Vector3d(Rho * Rho, 1, 0);
            return BisectorPredicates.RadiusEdgeAbove(pa, pb, pc, pa, pb, k) > 0 || BisectorPredicates.RadiusEdgeAbove(pa, pb, pc, pb, pc, k) > 0
                || BisectorPredicates.RadiusEdgeAbove(pa, pb, pc, pc, pa, k) > 0;
        }

        // the cell rules R0, (C'), (F'), R2 of site i: the point to insert is the cell's polygon vertex farthest from i (for
        // R2 the farthest of the points beyond r_max)
        bool site_violation(int i, out Vector3d x, out double key)
        {
            x = Vector3d.Zero; key = 0;
            List<ExactRestrictedVoronoi.Piece> cell = rvd.Cell(i);
            if (cell.Count == 0) return false;
            var s = rvd.Summary(i);
            bool farOnly = i >= 8 && s.Disk && s.BadArcs == 0;
            if (farOnly && !s.AnyFar) return false;
            Vector3d pi = dt.GetVertex(i);
            double best = -1;
            for (int k = 0; k < cell.Count; ++k)
                foreach (var q in cell[k].V) {
                    if (farOnly && !q.Far) continue;
                    double d = ExactRestrictedVoronoi.D2(q.P, pi);
                    if (d > best) { best = d; x = q.P; }
                }
            key = best;
            return true;
        }

        void final_check()
        {
            int n = dt.VertexCount;
            var seen = new Dictionary<long, bool>(EdgeKeyComparer.Instance);
            for (int i = 0; i < n; ++i) {
                List<ExactRestrictedVoronoi.Piece> cell = rvd.Cell(i);
                if (cell.Count == 0) continue;
                if (i < 8) { CornerCells++; continue; }
                var s = rvd.Summary(i);
                if (!s.Disk) BadCells++;
                BadArcs += rvd.BadArcsOnce(i);   // each pair once: from its smaller site, or from i if the other one is a corner
                if (s.AnyFar) FarCells++;
                for (int k = 0; k < cell.Count; ++k)
                    foreach (var q in cell[k].V) {
                        if (q.Kind != 3 || q.A < i) continue;
                        long key = ExactRestrictedVoronoi.TripleKey(i, q.A, q.B);
                        if (seen.ContainsKey(key)) continue;
                        seen[key] = true;
                        int cnt = rvd.FacetPointCount(i, q.A, q.B);
                        RestrictedFacets++;
                        if (cnt > 1) BadEdges++;
                        if (q.Far) FarBalls++;
                        if (radius_edge_above(i, q.A, q.B)) ExemptFacets++;
                    }
            }
        }

        // the restricted facets, oriented like the triangle of S whose clipping made their point (DetSitesNormal, never 0 there)
        DMesh3 build_output()
        {
            var m = new DMesh3();
            var map = new Dictionary<int, int>();
            int n = dt.VertexCount;
            var tris = new List<long>();
            var triOf = new Dictionary<long, int>(EdgeKeyComparer.Instance);
            for (int i = 8; i < n; ++i) {
                List<ExactRestrictedVoronoi.Piece> cell = rvd.Cell(i);
                for (int k = 0; k < cell.Count; ++k)
                    foreach (var q in cell[k].V) {
                        if (q.Kind != 3 || q.A < i) continue;
                        long key = ExactRestrictedVoronoi.TripleKey(i, q.A, q.B);
                        if (triOf.ContainsKey(key)) continue;
                        triOf[key] = cell[k].T;
                        tris.Add(key);
                    }
            }
            tris.Sort();
            var used = new List<int>();
            foreach (long key in tris) {
                ExactRestrictedVoronoi.TripleOf(key, out int a, out int b, out int c);
                if (!map.ContainsKey(a)) { map[a] = -1; used.Add(a); }
                if (!map.ContainsKey(b)) { map[b] = -1; used.Add(b); }
                if (!map.ContainsKey(c)) { map[c] = -1; used.Add(c); }
            }
            used.Sort();
            int e = ScaleExponent;
            foreach (int v in used) {
                Vector3d p = dt.GetVertex(v);
                var q = new Vector3d(ExactPoint3.ScaleB(p.x, e), ExactPoint3.ScaleB(p.y, e), ExactPoint3.ScaleB(p.z, e));
                // exact unless it overflows or (e &lt; 0) rounds in the subnormal range: then the output is not the certified
                // sites, and the status is Uncertified
                if (ExactPoint3.ScaleB(q.x, -e) != p.x || ExactPoint3.ScaleB(q.y, -e) != p.y || ExactPoint3.ScaleB(q.z, -e) != p.z) OutputErrors++;
                // and (the rule of the guide) no nonzero coordinate below 2^-970: such a result is too close to the subnormal
                // range to be claimed, even where its scale-back is exact
                else if (tiny(q.x) || tiny(q.y) || tiny(q.z)) OutputErrors++;
                map[v] = m.AppendVertex(q);
            }
            DMesh3 S = rvd.Surface;
            foreach (long key in tris) {
                ExactRestrictedVoronoi.TripleOf(key, out int a, out int b, out int c);
                Index3i tv = S.GetTriangle(triOf[key]);
                int sgn = BisectorPredicates.DetSitesNormal(dt.GetVertex(a), dt.GetVertex(b), dt.GetVertex(c), S.GetVertex(tv.a), S.GetVertex(tv.b), S.GetVertex(tv.c));
                int tid = sgn > 0 ? m.AppendTriangle(map[a], map[b], map[c]) : m.AppendTriangle(map[a], map[c], map[b]);
                if (tid < 0) OutputErrors++;
            }
            return m;
        }

        static bool tiny(double x) { return x != 0 && Math.Abs(x) < 1.0020841800044864e-292; }   // 2^-970

        /// <summary> a binary max-heap of (key, id, version): the largest key first, ties by the smaller id </summary>
        sealed class Heap
        {
            struct E { public double Key; public long Id; public int Ver; }
            readonly List<E> h = new List<E>();
            public int Count => h.Count;
            public void Clear() { h.Clear(); }
            static bool before(in E x, in E y) { return x.Key != y.Key ? x.Key > y.Key : x.Id < y.Id; }
            public void Push(double key, long id, int ver)
            {
                h.Add(new E { Key = key, Id = id, Ver = ver });
                int k = h.Count - 1;
                while (k > 0) {
                    int p = (k - 1) / 2;
                    if (!before(h[k], h[p])) break;
                    E t = h[k]; h[k] = h[p]; h[p] = t; k = p;
                }
            }
            public void Pop(out long id, out int ver)
            {
                id = h[0].Id; ver = h[0].Ver;
                E last = h[h.Count - 1];
                h.RemoveAt(h.Count - 1);
                if (h.Count == 0) return;
                h[0] = last;
                int k = 0;
                while (true) {
                    int l = 2 * k + 1, r = l + 1, best = k;
                    if (l < h.Count && before(h[l], h[best])) best = l;
                    if (r < h.Count && before(h[r], h[best])) best = r;
                    if (best == k) break;
                    E t = h[k]; h[k] = h[best]; h[best] = t; k = best;
                }
            }
        }
    }
}
