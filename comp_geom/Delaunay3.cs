// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace g3
{
    /// <summary>
    /// Incremental 3D Delaunay triangulation of points inside a box (Bowyer-Watson insertion with exact
    /// predicates, ExactPredicates.Orient3d / InSphere). The eight box corners are vertices 0 to 7 and the box is
    /// the convex hull, so there are no infinite cells: a facet on the box has neighbour -1. Points are inserted
    /// strictly inside the box.
    ///
    /// Cells are positively oriented (Orient3d(v0, v1, v2, v3) > 0). Facet i of a cell is the one opposite its
    /// vertex i; FacetVertices(c, i) lists it oriented outwards (counter-clockwise seen from outside the cell).
    /// Cell ids are reused after cells are removed; CellStamp(c) changes whenever id c gets a new cell.
    ///
    /// With cospherical points (eg the box corners) the triangulation is one of the Delaunay triangulations.
    /// The conflict region of a new point is grown, where needed, until it is star-shaped from the point, so
    /// every cell has positive volume (exactly) and the adjacency stays valid also for degenerate input.
    ///
    /// RefinementSupport (off by default) adds what Delaunay refinement needs (docs/design/TET_MESHING.md section 14.6 step 1):
    /// an int label per cell (new cells take the label of the cavity cell whose facet they are built on), one incident cell
    /// per vertex (IncidentCells, IsEdge, IsFacet), and an undo record of the last successful insertion (UndoLastInsert).
    ///
    /// SymbolicPerturbation (internal, off by default; docs/design/BISECTOR_PREDICATES.md section 3) breaks the ties of
    /// cospherical points by infinitesimal weights in vertex-id order (ExactBisectorSoS.InSphere): the triangulation is then
    /// the regular triangulation of the weighted vertices, the one Delaunay triangulation that the perturbed bisector
    /// predicates of the restricted Voronoi diagram see. The ids are the insertion indices, so for given ids the result does not
    /// depend on the insertion history; another insertion order gives other ids and so possibly another tie-break.
    ///
    /// Sources (docs/SOURCES.md): A. Bowyer 1981, D. F. Watson 1981 (insertion by cavities); O. Devillers,
    /// S. Pion, M. Teillaud, "Walking in a triangulation", 2002 (point location by a stochastic walk).
    /// </summary>
    public class Delaunay3
    {
        /// <summary> outward oriented vertex indices (into the cell) of facet i, which is opposite vertex i </summary>
        public static readonly int[,] FacetIndices = { { 1, 2, 3 }, { 0, 3, 2 }, { 0, 1, 3 }, { 0, 2, 1 } };

        public enum InsertResult
        {
            Inserted = 0,
            /// <summary> the point is not strictly inside the box </summary>
            Outside = 1,
            /// <summary> the point coincides with a vertex or is closer than the requested separation </summary>
            TooClose = 2,
            /// <summary> no valid cavity (the point would remove a vertex); the triangulation is unchanged </summary>
            Failed = 3
        }

        public readonly AxisAlignedBox3d Box;
        readonly List<Vector3d> vertices = new List<Vector3d>();

        int[] cv = new int[0];       // 4 vertices per cell
        int[] cn = new int[0];       // 4 neighbours per cell (-1 = on the box)
        int[] stamp = new int[0];
        bool[] alive = new bool[0];
        int[] mark = new int[0];
        int markValue = 0;
        int maxCell = 0, cellCount = 0;
        readonly Stack<int> freeCells = new Stack<int>();
        int lastCell = 0;
        uint rng = 2463534242;

        // SymbolicPerturbation: the in-sphere tests break ties by vertex ids
        bool perturbed;

        // RefinementSupport: per-cell labels, a live incident cell per vertex, the undo record of the last insertion
        bool support;
        int[] label = new int[0];
        int[] vcell = new int[0];
        bool undoValid;
        int undoVertex, undoMaxCell, undoLastCell;
        uint undoRng, insertRng;
        readonly List<int> undoCavity = new List<int>();       // the cavity's cells keep their data while dead (new cells get other ids)
        readonly List<int> undoNewCells = new List<int>();
        readonly List<int> undoFreePopped = new List<int>();   // per new cell: 1 if its id came from the free list

        /// <summary> cells visited by the last point location (for diagnostics) </summary>
        public int LastWalkSteps;
        internal int LastCavitySize;
        internal int LastBoundarySize;
        internal int LastStarGrows;
        internal int LastInSphereCalls;
        internal bool LastLocateFallback;
        internal uint RngState { get { return rng; } set { rng = value; } }

        public Delaunay3(AxisAlignedBox3d box)
        {
            if (!(box.Max.x > box.Min.x && box.Max.y > box.Min.y && box.Max.z > box.Min.z))
                throw new ArgumentException("Delaunay3: box must have positive extent");
            Box = box;
            for (int i = 0; i < 8; ++i)
                vertices.Add(new Vector3d((i & 1) != 0 ? box.Max.x : box.Min.x, (i & 2) != 0 ? box.Max.y : box.Min.y,
                    (i & 4) != 0 ? box.Max.z : box.Min.z));
            // six tetrahedra around the diagonal 0-7
            int[][] tets = { new[] { 0, 1, 3, 7 }, new[] { 0, 3, 2, 7 }, new[] { 0, 2, 6, 7 },
                             new[] { 0, 6, 4, 7 }, new[] { 0, 4, 5, 7 }, new[] { 0, 5, 1, 7 } };
            var faces = new Dictionary<(int, int, int), (int, int)>();
            foreach (int[] t in tets) {
                if (ExactPredicates.Orient3d(vertices[t[0]], vertices[t[1]], vertices[t[2]], vertices[t[3]]) < 0) {
                    int tmp = t[0]; t[0] = t[1]; t[1] = tmp;
                }
                int c = new_cell(t[0], t[1], t[2], t[3]);
                for (int i = 0; i < 4; ++i) {
                    var key = sorted_key(t[FacetIndices[i, 0]], t[FacetIndices[i, 1]], t[FacetIndices[i, 2]]);
                    if (faces.TryGetValue(key, out var other)) {
                        cn[4 * c + i] = other.Item1;
                        cn[4 * other.Item1 + other.Item2] = c;
                        faces.Remove(key);
                    } else
                        faces[key] = (c, i);
                }
            }
        }

        Delaunay3(Delaunay3 other)
        {
            Box = other.Box;
            vertices.AddRange(other.vertices);
            cv = (int[])other.cv.Clone(); cn = (int[])other.cn.Clone(); stamp = (int[])other.stamp.Clone();
            alive = (bool[])other.alive.Clone(); mark = new int[other.mark.Length];
            maxCell = other.maxCell; cellCount = other.cellCount; lastCell = other.lastCell; rng = other.rng;
            foreach (int c in other.freeCells.ToArray().Reverse()) freeCells.Push(c);
            support = other.support;
            perturbed = other.perturbed;
            label = (int[])other.label.Clone(); vcell = (int[])other.vcell.Clone();
        }

        /// <summary>
        /// an independent copy (cells, ids, neighbours, stamps, the free ids and the walk's random state, so the same
        /// insertions give the same result on both; RefinementSupport and the labels too, but not the undo record)
        /// </summary>
        public Delaunay3 Clone() { return new Delaunay3(this); }

        static (int, int, int) sorted_key(int a, int b, int c)
        {
            if (a > b) { int t = a; a = b; b = t; }
            if (b > c) { int t = b; b = c; c = t; }
            if (a > b) { int t = a; a = b; b = t; }
            return (a, b, c);
        }

        public int VertexCount { get { return vertices.Count; } }
        public Vector3d GetVertex(int v) { return vertices[v]; }
        /// <summary> number of live cells </summary>
        public int CellCount { get { return cellCount; } }
        /// <summary> cell ids are in [0, MaxCellID) </summary>
        public int MaxCellID { get { return maxCell; } }
        public bool IsCell(int c) { return c >= 0 && c < maxCell && alive[c]; }
        public int CellStamp(int c) { return stamp[c]; }
        public int CellVertex(int c, int i) { return cv[4 * c + i]; }
        public Index4i GetCell(int c) { return new Index4i(cv[4 * c], cv[4 * c + 1], cv[4 * c + 2], cv[4 * c + 3]); }
        /// <summary> cell across facet i (opposite vertex i), -1 on the box </summary>
        public int Neighbour(int c, int i) { return cn[4 * c + i]; }
        /// <summary> index of the facet of c shared with cell n, -1 if none </summary>
        public int FacetTo(int c, int n)
        {
            for (int i = 0; i < 4; ++i)
                if (cn[4 * c + i] == n) return i;
            return -1;
        }
        /// <summary> index of vertex v in cell c, -1 if not a vertex of c </summary>
        public int VertexIndexIn(int c, int v)
        {
            for (int i = 0; i < 4; ++i)
                if (cv[4 * c + i] == v) return i;
            return -1;
        }
        /// <summary> facet i of c, oriented outwards </summary>
        public Index3i FacetVertices(int c, int i)
        {
            return new Index3i(cv[4 * c + FacetIndices[i, 0]], cv[4 * c + FacetIndices[i, 1]], cv[4 * c + FacetIndices[i, 2]]);
        }
        public IEnumerable<int> CellIndices()
        {
            for (int c = 0; c < maxCell; ++c)
                if (alive[c]) yield return c;
        }

        const double MinNormal = 2.2250738585072014e-308; // 2^-1022
        // The plain formulas run while the largest component of every edge lies in [FastScaleMin, FastScaleMax] (2^-200 .. 2^200).
        // Overflow is excluded: the largest term of Circumcenter, |u|^2 (v x w), is at most about 18 * 2^800 < 2^805. Underflow is NOT
        // excluded: the bound is on the largest component of each edge, not on single components or on the value after cancellation, and
        // Circumcenter has no column guard. A tetrahedron with a tiny coordinate column, eg a = 0, b = (t, 0, 1), c = (0, t, 0.5),
        // d = (-t, -t, 0.25) with t = 2^-540, takes this path at every power-of-two scale and gives Inf / NaN for some of them (as on
        // upstream and in the rescaled path, which also normalizes per edge only). CellVolume has a column guard (loCol).
        const double FastScaleMin = 6.223015277861142e-61; // 2^-200
        const double FastScaleMax = 1.6069380442589903e60; // 2^200

        static int Pow2Exp(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int biased = (int)((bits >> 52) & 0x7FFL);
            if (biased != 0)
                return biased - 1023;
            long sbits = BitConverter.DoubleToInt64Bits(v * 18014398509481984.0); // 2^54
            return (int)((sbits >> 52) & 0x7FFL) - 1023 - 54;
        }

        static Vector3d ScaleVec(Vector3d v, int n)
        {
            return new Vector3d(ExactPoint3.ScaleB(v.x, n), ExactPoint3.ScaleB(v.y, n), ExactPoint3.ScaleB(v.z, n));
        }

        static Vector3d SafeDiff(Vector3d p, Vector3d q, out int pre)
        {
            Vector3d d = p - q;
            if (d.IsFinite) { pre = 0; return d; }
            pre = 1;
            return 0.5 * p - 0.5 * q;
        }

        static double SafeDistance(Vector3d a, Vector3d b)
        {
            if (!a.IsFinite || !b.IsFinite) return double.NaN;
            Vector3d d = SafeDiff(a, b, out int pre);
            double m = d.MaxAbs;
            if (m == 0) return 0;
            int e = Pow2Exp(m);
            Vector3d ds = ScaleVec(d, -e);
            return ExactPoint3.ScaleB(Math.Sqrt(ds.LengthSquared), e + pre);
        }

        internal static bool WithinSeparation(Vector3d a, Vector3d b, double minSeparation)
        {
            if (double.IsNaN(minSeparation) || minSeparation < 0)
                return false;
            if (minSeparation == 0)
                return a == b;
            double minSqr = minSeparation * minSeparation;
            double d2 = a.DistanceSquared(b);
            if (minSqr >= 4 * MinNormal && !double.IsInfinity(minSqr)
                && d2 >= 4 * MinNormal && !double.IsInfinity(d2))
                return d2 <= minSqr;
            return SafeDistance(a, b) <= minSeparation;
        }

        public double CellVolume(int c)
        {
            return CellVolume(vertices[cv[4 * c]], vertices[cv[4 * c + 1]], vertices[cv[4 * c + 2]], vertices[cv[4 * c + 3]]);
        }

        static int ColResidualExp(double ux, int eu, double vx, int ev, double wx, int ew, out bool any)
        {
            int ec = int.MinValue;
            any = false;
            if (ux != 0) { ec = Math.Max(ec, Pow2Exp(Math.Abs(ux)) - eu); any = true; }
            if (vx != 0) { ec = Math.Max(ec, Pow2Exp(Math.Abs(vx)) - ev); any = true; }
            if (wx != 0) { ec = Math.Max(ec, Pow2Exp(Math.Abs(wx)) - ew); any = true; }
            return ec;
        }

        internal static double CellVolume(Vector3d a, Vector3d b, Vector3d d, Vector3d e)
        {
            Vector3d u = b - a, v = d - a, w = e - a;
            if (u.IsFinite && v.IsFinite && w.IsFinite) {
                double mu = u.MaxAbs, mv = v.MaxAbs, mw = w.MaxAbs;
                double hi = Math.Max(mu, Math.Max(mv, mw));
                double lo = Math.Min(mu, Math.Min(mv, mw));
                double mx = Math.Max(Math.Abs(u.x), Math.Max(Math.Abs(v.x), Math.Abs(w.x)));
                double my = Math.Max(Math.Abs(u.y), Math.Max(Math.Abs(v.y), Math.Abs(w.y)));
                double mz = Math.Max(Math.Abs(u.z), Math.Max(Math.Abs(v.z), Math.Abs(w.z)));
                double loCol = Math.Min(mx, Math.Min(my, mz));
                if (hi <= FastScaleMax && (hi == 0 || (lo >= FastScaleMin && loCol >= FastScaleMin)))
                    return u.Cross(v).Dot(w) / 6.0;
            }
            if (!a.IsFinite || !b.IsFinite || !d.IsFinite || !e.IsFinite)
                return double.NaN;
            // Anchor at a vertex of the shortest edge (via an even permutation so the signed volume is unchanged),
            // preventing catastrophic cancellation when two vertices are much closer to each other than to a.
            u = SafeDiff(b, a, out int pu);
            v = SafeDiff(d, a, out int pv);
            w = SafeDiff(e, a, out int pw);
            int bestP = pu; double bestM = u.MaxAbs; int anchor = 0;
            if (pv < bestP || (pv == bestP && v.MaxAbs < bestM)) { bestP = pv; bestM = v.MaxAbs; }
            if (pw < bestP || (pw == bestP && w.MaxAbs < bestM)) { bestP = pw; bestM = w.MaxAbs; }
            Vector3d bd = SafeDiff(d, b, out int pbd);
            if (pbd < bestP || (pbd == bestP && bd.MaxAbs < bestM)) { bestP = pbd; bestM = bd.MaxAbs; anchor = 1; }
            Vector3d be = SafeDiff(e, b, out int pbe);
            if (pbe < bestP || (pbe == bestP && be.MaxAbs < bestM)) { bestP = pbe; bestM = be.MaxAbs; anchor = 1; }
            Vector3d de = SafeDiff(e, d, out int pde);
            if (pde < bestP || (pde == bestP && de.MaxAbs < bestM)) { anchor = 2; }
            if (anchor == 1) {
                u = SafeDiff(a, b, out pu); v = be; pv = pbe; w = bd; pw = pbd;
            } else if (anchor == 2) {
                u = de; pu = pde; v = SafeDiff(a, d, out pv); w = SafeDiff(b, d, out pw);
            }
            double um = u.MaxAbs, vm = v.MaxAbs, wm = w.MaxAbs;
            if (um == 0 || vm == 0 || wm == 0) return 0;
            // det(R * M * C) = det(R) * det(M) * det(C): row exponents (eu, ev, ew) plus residual column exponents
            // (ecx, ecy, ecz <= 0) keep every nonzero entry in (-2, 2) without losing either thin rows or thin columns.
            int eu = Pow2Exp(um), ev = Pow2Exp(vm), ew = Pow2Exp(wm);
            int ecx = ColResidualExp(u.x, eu, v.x, ev, w.x, ew, out bool anyX);
            int ecy = ColResidualExp(u.y, eu, v.y, ev, w.y, ew, out bool anyY);
            int ecz = ColResidualExp(u.z, eu, v.z, ev, w.z, ew, out bool anyZ);
            if (!anyX || !anyY || !anyZ) return 0;
            Vector3d us = new Vector3d(ExactPoint3.ScaleB(u.x, -(eu + ecx)), ExactPoint3.ScaleB(u.y, -(eu + ecy)), ExactPoint3.ScaleB(u.z, -(eu + ecz)));
            Vector3d vs = new Vector3d(ExactPoint3.ScaleB(v.x, -(ev + ecx)), ExactPoint3.ScaleB(v.y, -(ev + ecy)), ExactPoint3.ScaleB(v.z, -(ev + ecz)));
            Vector3d ws = new Vector3d(ExactPoint3.ScaleB(w.x, -(ew + ecx)), ExactPoint3.ScaleB(w.y, -(ew + ecy)), ExactPoint3.ScaleB(w.z, -(ew + ecz)));
            return ExactPoint3.ScaleB(us.Cross(vs).Dot(ws) / 6.0, eu + ev + ew + ecx + ecy + ecz + pu + pv + pw);
        }

        /// <summary> circumcenter of cell c (floating point) </summary>
        public Vector3d Circumcenter(int c)
        {
            return Circumcenter(vertices[cv[4 * c]], vertices[cv[4 * c + 1]], vertices[cv[4 * c + 2]], vertices[cv[4 * c + 3]]);
        }

        public static Vector3d Circumcenter(Vector3d a, Vector3d b, Vector3d c, Vector3d d)
        {
            Vector3d u = b - a, v = c - a, w = d - a;
            if (u.IsFinite && v.IsFinite && w.IsFinite) {
                double mu = u.MaxAbs, mv = v.MaxAbs, mw = w.MaxAbs;
                double hi = Math.Max(mu, Math.Max(mv, mw));
                double lo = Math.Min(mu, Math.Min(mv, mw));
                if (hi <= FastScaleMax && lo >= FastScaleMin) {
                    Vector3d vw = v.Cross(w), wu = w.Cross(u), uv = u.Cross(v);
                    double den = 2 * u.Dot(vw);
                    return a + (u.LengthSquared * vw + v.LengthSquared * wu + w.LengthSquared * uv) / den;
                }
            }
            if (!a.IsFinite || !b.IsFinite || !c.IsFinite || !d.IsFinite)
                return new Vector3d(double.NaN, double.NaN, double.NaN);
            u = SafeDiff(b, a, out int pu);
            v = SafeDiff(c, a, out int pv);
            w = SafeDiff(d, a, out int pw);
            double um = u.MaxAbs, vm = v.MaxAbs, wm = w.MaxAbs;
            if (um == 0 || vm == 0 || wm == 0)
                return new Vector3d(double.NaN, double.NaN, double.NaN);
            int eu = Pow2Exp(um), ev = Pow2Exp(vm), ew = Pow2Exp(wm);
            Vector3d us = ScaleVec(u, -eu), vs = ScaleVec(v, -ev), ws = ScaleVec(w, -ew);
            Vector3d vws = vs.Cross(ws), wus = ws.Cross(us), uvs = us.Cross(vs);
            double dens = 2 * us.Dot(vws);
            // Per-edge scaling cancels 2^(su+sv+sw) in dens, leaving 2^su, 2^sv, 2^sw on the three terms
            Vector3d raw1 = (us.LengthSquared * vws) / dens;
            Vector3d raw2 = (vs.LengthSquared * wus) / dens;
            Vector3d raw3 = (ws.LengthSquared * uvs) / dens;
            if (!raw1.IsFinite || !raw2.IsFinite || !raw3.IsFinite)
                return a + (raw1 + raw2 + raw3);
            int su = eu + pu, sv = ev + pv, sw = ew + pw;
            Vector3d t1 = ScaleVec(raw1, su), t2 = ScaleVec(raw2, sv), t3 = ScaleVec(raw3, sw);
            Vector3d res = a + (t1 + t2 + t3);
            if (res.IsFinite)
                return res;
            // Avoid intermediate overflow when |cc - a| > double.MaxValue (or cancelling large terms) while |cc| <= double.MaxValue
            int maxE = a.MaxAbs > 0 ? Pow2Exp(a.MaxAbs) : -1074;
            if (raw1.MaxAbs > 0) maxE = Math.Max(maxE, su + Pow2Exp(raw1.MaxAbs));
            if (raw2.MaxAbs > 0) maxE = Math.Max(maxE, sv + Pow2Exp(raw2.MaxAbs));
            if (raw3.MaxAbs > 0) maxE = Math.Max(maxE, sw + Pow2Exp(raw3.MaxAbs));
            int shift = maxE - 1000;
            if (shift <= 0)
                return res;
            Vector3d sum = ScaleVec(a, -shift) + (ScaleVec(raw1, su - shift) + ScaleVec(raw2, sv - shift) + ScaleVec(raw3, sw - shift));
            return ScaleVec(sum, shift);
        }


        int new_cell(int a, int b, int c, int d)
        {
            int id;
            bool fromFree = freeCells.Count > 0;
            if (fromFree) {
                id = freeCells.Pop();
            } else {
                id = maxCell++;
                if (id >= alive.Length) {
                    int n = Math.Max(64, 2 * alive.Length);
                    Array.Resize(ref cv, 4 * n); Array.Resize(ref cn, 4 * n);
                    Array.Resize(ref stamp, n); Array.Resize(ref alive, n); Array.Resize(ref mark, n);
                    if (support) Array.Resize(ref label, n);
                }
            }
            cv[4 * id] = a; cv[4 * id + 1] = b; cv[4 * id + 2] = c; cv[4 * id + 3] = d;
            cn[4 * id] = cn[4 * id + 1] = cn[4 * id + 2] = cn[4 * id + 3] = -1;
            alive[id] = true;
            stamp[id]++;
            mark[id] = 0;
            cellCount++;
            lastCell = id;
            if (support) {
                label[id] = 0;
                set_vcells(id);
                undoFreePopped.Add(fromFree ? 1 : 0);
            }
            return id;
        }

        void set_vcells(int c)
        {
            for (int i = 0; i < 4; ++i) {
                int v = cv[4 * c + i];
                if (v >= vcell.Length) Array.Resize(ref vcell, Math.Max(v + 1, 2 * vcell.Length));
                vcell[v] = c;
            }
        }

        /// <summary>
        /// Turns on the bookkeeping for refinement (see the class comment): labels (all 0 when turned on), an incident cell per
        /// vertex, the undo record. Off by default; turning it on scans the cells once, turning it off drops the bookkeeping.
        /// </summary>
        public bool RefinementSupport
        {
            get { return support; }
            set {
                if (value == support) return;
                support = value;
                undoValid = false;
                if (!support) { label = new int[0]; vcell = new int[0]; return; }
                label = new int[alive.Length];
                vcell = new int[Math.Max(1, vertices.Count)];
                for (int v = 0; v < vcell.Length; ++v) vcell[v] = -1;
                for (int c = 0; c < maxCell; ++c)
                    if (alive[c]) set_vcells(c);
            }
        }

        /// <summary> label of cell c (RefinementSupport); new cells take the label of the cavity cell they replace </summary>
        public int CellLabel(int c) { return label[c]; }
        public void SetCellLabel(int c, int value) { label[c] = value; }

        /// <summary> the cells incident to vertex v, into cells (cleared first; RefinementSupport) </summary>
        public void IncidentCells(int v, List<int> cells)
        {
            cells.Clear();
            int c0 = v < vcell.Length ? vcell[v] : -1;
            if (c0 < 0 || !IsCell(c0)) return;
            if (++markValue == int.MaxValue) { Array.Clear(mark, 0, mark.Length); markValue = 1; }
            cells.Add(c0); mark[c0] = markValue;
            for (int k = 0; k < cells.Count; ++k) {
                int c = cells[k];
                for (int i = 0; i < 4; ++i) {
                    if (cv[4 * c + i] == v) continue;             // the facet opposite v does not contain v
                    int n = cn[4 * c + i];
                    if (n >= 0 && mark[n] != markValue) { mark[n] = markValue; cells.Add(n); }
                }
            }
        }

        bool mark_is_cavity(int c) { return mark[c] == markValue; }

        readonly List<int> starCells = new List<int>();

        /// <summary> true if (a, b) is an edge of the triangulation; cell then contains both (RefinementSupport) </summary>
        public bool IsEdge(int a, int b, out int cell)
        {
            cell = -1;
            IncidentCells(a, starCells);
            foreach (int c in starCells)
                if (VertexIndexIn(c, b) >= 0) { cell = c; return true; }
            return false;
        }

        /// <summary>
        /// true if (a, b, c) is a facet of the triangulation (any orientation); cell and facet then name it in one of its two
        /// cells (RefinementSupport)
        /// </summary>
        public bool IsFacet(int a, int b, int c, out int cell, out int facet)
        {
            cell = facet = -1;
            IncidentCells(a, starCells);
            foreach (int t in starCells) {
                int ib = VertexIndexIn(t, b), ic = VertexIndexIn(t, c);
                if (ib < 0 || ic < 0) continue;
                cell = t; facet = 6 - VertexIndexIn(t, a) - ib - ic;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Undoes the last successful Insert (RefinementSupport; only directly after it, at most once): the cavity's cells come
        /// back with their ids, vertices, neighbours, stamps and labels, the new vertex and cells are removed, and the cell id
        /// allocation and the point location's random state are as before the insertion (so the same insertion again gives the
        /// same cells and ids). Not restored: the stamps of the ids the undone insertion took from the free list stay incremented
        /// (stamps only mark staleness, so a cell id reused later just has a higher stamp). Lists passed to Insert as removed /
        /// added are not changed. False if there is nothing to undo.
        /// </summary>
        public bool UndoLastInsert()
        {
            if (!support || !undoValid) return false;
            undoValid = false;
            // the cavity ids were pushed onto the free list last, in cavity order
            for (int k = undoCavity.Count - 1; k >= 0; --k) freeCells.Pop();
            for (int k = undoNewCells.Count - 1; k >= 0; --k) {
                int nc = undoNewCells[k];
                alive[nc] = false;
                cellCount--;
                if (undoFreePopped[k] != 0) freeCells.Push(nc);
            }
            if (++markValue == int.MaxValue) { Array.Clear(mark, 0, mark.Length); markValue = 1; }
            foreach (int c in undoCavity) mark[c] = markValue;
            // the cavity's cells were only marked dead: their vertices, neighbours, stamps and labels are unchanged (the new
            // cells took ids from before the cavity was freed)
            foreach (int c in undoCavity) { alive[c] = true; cellCount++; }
            // outside neighbours pointed at the new cells: back to the cavity cells. The slot of n is the one opposite n's
            // vertex that is not on the shared facet (n can border several cavity cells)
            for (int k = 0; k < undoCavity.Count; ++k) {
                int c = undoCavity[k];
                for (int i = 0; i < 4; ++i) {
                    int n = cn[4 * c + i];
                    if (n < 0 || mark_is_cavity(n)) continue;
                    int f0 = cv[4 * c + FacetIndices[i, 0]], f1 = cv[4 * c + FacetIndices[i, 1]], f2 = cv[4 * c + FacetIndices[i, 2]];
                    for (int j = 0; j < 4; ++j) {
                        int w = cv[4 * n + j];
                        if (w != f0 && w != f1 && w != f2) { cn[4 * n + j] = c; break; }
                    }
                }
            }
            for (int k = 0; k < undoCavity.Count; ++k) set_vcells(undoCavity[k]);
            maxCell = undoMaxCell; lastCell = undoLastCell; rng = undoRng;
            vertices.RemoveAt(undoVertex);
            if (undoVertex < vcell.Length) vcell[undoVertex] = -1;
            return true;
        }

        void free_cell(int c)
        {
            alive[c] = false;
            cellCount--;
            freeCells.Push(c);
        }

        uint next_random()
        {
            rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
            return rng;
        }

        /// <summary>
        /// cell containing p (closed: p may be on its boundary), walking from cell hint; -1 if p is not inside the box
        /// </summary>
        public int Locate(Vector3d p, int hint = -1)
        {
            LastLocateFallback = false;
            int c = IsCell(hint) ? hint : lastCell;
            if (!IsCell(c)) {
                for (c = 0; c < maxCell && !alive[c]; ++c) { }
            }
            int prev = -1;
            int maxSteps = 64 + 4 * cellCount;
            for (int step = 0; step < maxSteps; ++step) {
                LastWalkSteps = step + 1;
                int start = (int)(next_random() & 3);
                int next = -2;
                for (int k = 0; k < 4; ++k) {
                    int i = (start + k) & 3;
                    int n = cn[4 * c + i];
                    if (n == prev && n >= 0)
                        continue;
                    Vector3d a = vertices[cv[4 * c + FacetIndices[i, 0]]], b = vertices[cv[4 * c + FacetIndices[i, 1]]],
                        d = vertices[cv[4 * c + FacetIndices[i, 2]]];
                    if (ExactPredicates.Orient3d(a, b, d, p) > 0) {
                        next = n;
                        break;
                    }
                }
                if (next == -2)
                    return c;
                if (next == -1)
                    return -1;
                prev = c;
                c = next;
            }
            // (the walk does not cycle on Delaunay triangulations; this is a safety net)
            LastLocateFallback = true;
            for (c = 0; c < maxCell; ++c) {
                if (alive[c] && contains(c, p))
                    return c;
            }
            return -1;
        }

        bool contains(int c, Vector3d p)
        {
            for (int i = 0; i < 4; ++i) {
                Vector3d a = vertices[cv[4 * c + FacetIndices[i, 0]]], b = vertices[cv[4 * c + FacetIndices[i, 1]]],
                    d = vertices[cv[4 * c + FacetIndices[i, 2]]];
                if (ExactPredicates.Orient3d(a, b, d, p) > 0)
                    return false;
            }
            return true;
        }

        /// <summary> InSphere of p and the circumsphere of cell c: +1 inside, 0 on, -1 outside (exact) </summary>
        public int InCircumsphere(int c, Vector3d p)
        {
            return ExactPredicates.InSphere(vertices[cv[4 * c]], vertices[cv[4 * c + 1]], vertices[cv[4 * c + 2]], vertices[cv[4 * c + 3]], p);
        }

        /// <summary>
        /// (internal) break the ties of the in-sphere tests by infinitesimal vertex weights in id order (ExactBisectorSoS);
        /// off by default. Set it before the first insertion (the box's initial tetrahedra, the six around the diagonal
        /// 0-7, are the regular triangulation of the weighted corners). Round insertion (PlanInsert) does not support it.
        /// </summary>
        internal bool SymbolicPerturbation
        {
            get { return perturbed; }
            set {
                if (vertices.Count != 8)
                    throw new InvalidOperationException("Delaunay3.SymbolicPerturbation: set it before the first insertion");
                perturbed = value;
            }
        }

        /// <summary> the in-sphere test of the point p with vertex id pid (the id it has or will get) against cell c:
        /// InCircumsphere, or with SymbolicPerturbation the weighted test (never 0) </summary>
        internal int InCircumsphere(int c, Vector3d p, int pid)
        {
            if (!perturbed)
                return InCircumsphere(c, p);
            int a = cv[4 * c], b = cv[4 * c + 1], d = cv[4 * c + 2], e = cv[4 * c + 3];
            return ExactBisectorSoS.InSphere(vertices[a], a, vertices[b], b, vertices[d], d, vertices[e], e, p, pid);
        }


        readonly List<int> cavity = new List<int>();
        readonly List<(int cell, int facet)> boundary = new List<(int, int)>();
        readonly Dictionary<long, int> edgeLinks = new Dictionary<long, int>();
        readonly List<int> boundaryVerts = new List<int>();
        readonly List<int> newCells = new List<int>();
        int[] vmark = new int[0];
        int vmarkValue = 0;

        /// <summary>
        /// Inserts p (located from cell hint). Fails, leaving the triangulation unchanged, if p is not strictly
        /// inside the box, or closer than minSeparation to an existing vertex (or equal to one). On success
        /// vertex is the new vertex id; removed / added (if not null) receive the ids of the removed and new
        /// cells (ids can be in both).
        /// </summary>
        public InsertResult Insert(Vector3d p, int hint, double minSeparation, out int vertex, List<int> removed = null, List<int> added = null)
        {
            vertex = -1;
            undoValid = false;
            insertRng = rng;
            LastWalkSteps = 0; LastCavitySize = 0; LastBoundarySize = 0; LastStarGrows = 0; LastInSphereCalls = 0; LastLocateFallback = false;
            if (!(p.x > Box.Min.x && p.x < Box.Max.x && p.y > Box.Min.y && p.y < Box.Max.y && p.z > Box.Min.z && p.z < Box.Max.z))
                return InsertResult.Outside;
            int c0 = Locate(p, hint);
            if (c0 < 0)
                return InsertResult.Outside;
            for (int i = 0; i < 4; ++i)
                if (vertices[cv[4 * c0 + i]] == p) return InsertResult.TooClose;
            // p in the closed cell and not a vertex: strictly inside its circumsphere
            LastInSphereCalls = 1;
            if (InCircumsphere(c0, p, vertices.Count) <= 0)
                return InsertResult.TooClose;

            if (++markValue == int.MaxValue) {
                Array.Clear(mark, 0, mark.Length);
                markValue = 1;
            }
            cavity.Clear();
            cavity.Add(c0);
            mark[c0] = markValue;
            for (int k = 0; k < cavity.Count; ++k) {
                int c = cavity[k];
                for (int i = 0; i < 4; ++i) {
                    int n = cn[4 * c + i];
                    if (n >= 0 && mark[n] != markValue && InCircumsphere(n, p, vertices.Count) > 0) {
                        mark[n] = markValue;
                        cavity.Add(n);
                    }
                }
            }
            // grow the cavity until p sees every boundary facet strictly from inside (star-shaped); only needed
            // for cospherical configurations, where the strict conflict region can have facets coplanar with p
            while (true) {
                boundary.Clear();
                bool grown = false;
                for (int k = 0; k < cavity.Count; ++k) {
                    int c = cavity[k];
                    for (int i = 0; i < 4; ++i) {
                        int n = cn[4 * c + i];
                        if (n >= 0 && mark[n] == markValue)
                            continue;
                        Vector3d a = vertices[cv[4 * c + FacetIndices[i, 0]]], b = vertices[cv[4 * c + FacetIndices[i, 1]]],
                            d = vertices[cv[4 * c + FacetIndices[i, 2]]];
                        if (ExactPredicates.Orient3d(a, b, d, p) >= 0) {
                            if (n < 0)
                                return InsertResult.Outside;
                            mark[n] = markValue;
                            cavity.Add(n);
                            grown = true;
                        } else
                            boundary.Add((c, i));
                    }
                }
                if (!grown)
                    break;
            }
            // every vertex of the cavity must stay (on its boundary)
            LastCavitySize = cavity.Count;
            LastBoundarySize = boundary.Count;
            int inSph = cavity.Count;
            for (int k = 0; k < boundary.Count; ++k) {
                var bf = boundary[k];
                if (cn[4 * bf.cell + bf.facet] >= 0) inSph++;
            }
            LastInSphereCalls = inSph;
            if (vmark.Length < vertices.Count + 1)
                Array.Resize(ref vmark, Math.Max(vertices.Count + 1, 2 * vmark.Length));
            if (++vmarkValue == int.MaxValue) {
                Array.Clear(vmark, 0, vmark.Length);
                vmarkValue = 1;
            }
            boundaryVerts.Clear();
            foreach (var bf in boundary)
                for (int j = 0; j < 3; ++j) {
                    int v = cv[4 * bf.cell + FacetIndices[bf.facet, j]];
                    if (vmark[v] != vmarkValue) { vmark[v] = vmarkValue; boundaryVerts.Add(v); }
                }
            foreach (int c in cavity)
                for (int i = 0; i < 4; ++i)
                    if (vmark[cv[4 * c + i]] != vmarkValue) return InsertResult.Failed;
            // the nearest vertex of p is a vertex of its conflict region
            foreach (int v in boundaryVerts)
                if (WithinSeparation(vertices[v], p, minSeparation)) return InsertResult.TooClose;

            if (support) {
                undoVertex = vertices.Count; undoMaxCell = maxCell; undoLastCell = lastCell; undoRng = insertRng;
                undoCavity.Clear(); undoNewCells.Clear(); undoFreePopped.Clear();
                undoCavity.AddRange(cavity);
            }
            vertex = vertices.Count;
            vertices.Add(p);
            int nb = boundary.Count;
            newCells.Clear();
            // new cells before freeing the cavity (their ids must not be reused while it is read)
            for (int k = 0; k < nb; ++k) {
                var (c, i) = boundary[k];
                int a = cv[4 * c + FacetIndices[i, 0]], b = cv[4 * c + FacetIndices[i, 1]], d = cv[4 * c + FacetIndices[i, 2]];
                // the facet is outward for the cavity, so (a, d, b) faces p
                int nc = new_cell(a, d, b, vertex);
                newCells.Add(nc);
                if (support) { label[nc] = label[c]; undoNewCells.Add(nc); }
                int n = cn[4 * c + i];
                cn[4 * nc + 3] = n;
                if (n >= 0)
                    cn[4 * n + FacetTo(n, c)] = nc;
            }
            // facets of the new cells through p: opposite vertex j (0..2) is the edge of the other two
            edgeLinks.Clear();
            foreach (int nc in newCells) {
                for (int j = 0; j < 3; ++j) {
                    int u = cv[4 * nc + (j + 1) % 3], w = cv[4 * nc + (j + 2) % 3];
                    long key = u < w ? ((long)u << 32) | (uint)w : ((long)w << 32) | (uint)u;
                    if (edgeLinks.TryGetValue(key, out int other)) {
                        int oc = other >> 2, oj = other & 3;
                        cn[4 * nc + j] = oc;
                        cn[4 * oc + oj] = nc;
                        edgeLinks.Remove(key);
                    } else
                        edgeLinks[key] = (nc << 2) | j;
                }
            }
            foreach (int c in cavity) {
                free_cell(c);
                removed?.Add(c);
            }
            if (added != null)
                added.AddRange(newCells);
            lastCell = newCells[0];
            if (support) undoValid = true;
            return InsertResult.Inserted;
        }

        internal enum PreviewStatus
        {
            Outside,
            TooClose,
            Failed,
            SurfaceEncroached,
            DihedralBelowAbort,
            Ready,
            Aborted
        }

        /// <summary> per-worker reusable scratch for TryPreviewRefinementInsertReadOnly </summary>
        internal sealed class PreviewScratch
        {
            internal int[] Mark = new int[0];
            internal int MarkValue;
            internal int[] VMark = new int[0];
            internal int VMarkValue;
            internal readonly List<(int cell, int nextI)> DfsStack = new List<(int, int)>(128);
            internal readonly List<int> Cavity = new List<int>(128);
            internal readonly List<(int cell, int facet)> Boundary = new List<(int, int)>(128);
            internal readonly List<int> BoundaryVerts = new List<int>(128);
            internal PreviewStatus Status;
            internal double MinDihedral;
            internal int C0;
            internal uint RngAfter;
            internal int WalkSteps, CavitySize, BoundarySize, StarGrows, InSphereCalls;
            internal bool LocateFallback;
        }

        // Read-only Locate matching Locate(p, hint) step for step (same starting cell and walk RNG sequence).
        int locate_preview(Vector3d p, int hint, ref uint walk, out int walkSteps, out bool fallback)
        {
            walkSteps = 0;
            fallback = false;
            int c = IsCell(hint) ? hint : lastCell;
            if (!IsCell(c)) {
                for (c = 0; c < maxCell && !alive[c]; ++c) { }
            }
            int prev = -1;
            int maxSteps = 64 + 4 * cellCount;
            for (int step = 0; step < maxSteps; ++step) {
                walkSteps = step + 1;
                walk ^= walk << 13; walk ^= walk >> 17; walk ^= walk << 5;
                int start = (int)(walk & 3);
                int next = -2;
                for (int k = 0; k < 4; ++k) {
                    int i = (start + k) & 3;
                    int n = cn[4 * c + i];
                    if (n == prev && n >= 0)
                        continue;
                    Vector3d a = vertices[cv[4 * c + FacetIndices[i, 0]]], b = vertices[cv[4 * c + FacetIndices[i, 1]]],
                        d = vertices[cv[4 * c + FacetIndices[i, 2]]];
                    if (ExactPredicates.Orient3d(a, b, d, p) > 0) {
                        next = n;
                        break;
                    }
                }
                if (next == -2)
                    return c;
                if (next == -1)
                    return -1;
                prev = c;
                c = next;
            }
            fallback = true;
            for (c = 0; c < maxCell; ++c) {
                if (alive[c] && contains(c, p))
                    return c;
            }
            return -1;
        }

        internal int LocatePreview(Vector3d p, int hint, uint walkSeed, out uint rngAfter, out int walkSteps, out bool fallback)
        {
            uint walk = walkSeed;
            int c0 = locate_preview(p, hint, ref walk, out walkSteps, out fallback);
            rngAfter = walk;
            return c0;
        }

        /// <summary>
        /// Thread-safe read-only cavity evaluation for Stage-1 Delaunay refinement (MeshTetrahedralization.Refiner): computes
        /// the Bowyer-Watson cavity and boundary of p without mutating any field of Delaunay3, using true 1-neighbor-at-a-time
        /// DFS (reaching boundary facets in O(cavity^(1/3)) InSphere calls), checking cell labels and minimum dihedral angles
        /// inline, and (when allowEarlyAbort is true, i.e. the caller has proven no vertex lies within minSeparation of p)
        /// aborting immediately upon touching an outside cell or a permanent boundary facet violating abortDihedral.
        /// Stops early with PreviewStatus.Aborted if another worker lowers stopAt below myIdx.
        /// On PreviewStatus.Ready, CommitPreviewFromCavity reconstructs the exact BFS cavity/boundary order with zero
        /// predicate calls so the committed state matches Insert bit for bit.
        /// </summary>
        internal PreviewStatus TryPreviewRefinementInsertReadOnly(
            Vector3d p, int hint, double minSeparation, int requiredLabel,
            bool allowEarlyAbort, double sliverTarget, double abortDihedral, bool abortStrictLess,
            uint walkSeed, PreviewScratch scratch, ref int stopAt, int myIdx, ref long sharedMinDihBits)
        {
            if (perturbed)
                throw new InvalidOperationException("Delaunay3.TryPreviewRefinementInsertReadOnly: does not support SymbolicPerturbation");
            scratch.MinDihedral = 180.0;
            scratch.C0 = -1;
            scratch.RngAfter = walkSeed;
            scratch.WalkSteps = 0;
            scratch.CavitySize = 0;
            scratch.BoundarySize = 0;
            scratch.StarGrows = 0;
            scratch.InSphereCalls = 0;
            scratch.LocateFallback = false;
            if (myIdx > Volatile.Read(ref stopAt))
                return scratch.Status = PreviewStatus.Aborted;
            if (!(p.x > Box.Min.x && p.x < Box.Max.x && p.y > Box.Min.y && p.y < Box.Max.y && p.z > Box.Min.z && p.z < Box.Max.z))
                return scratch.Status = PreviewStatus.Outside;
            uint walk = walkSeed;
            int c0 = locate_preview(p, hint, ref walk, out int walkSteps, out bool locateFallback);
            scratch.WalkSteps = walkSteps;
            scratch.LocateFallback = locateFallback;
            scratch.RngAfter = walk;
            scratch.C0 = c0;
            if (c0 < 0)
                return scratch.Status = PreviewStatus.Outside;
            for (int i = 0; i < 4; ++i)
                if (vertices[cv[4 * c0 + i]] == p) return scratch.Status = PreviewStatus.TooClose;
            int vertCount = vertices.Count;
            scratch.InSphereCalls = 1;
            if (InCircumsphere(c0, p, vertCount) <= 0)
                return scratch.Status = PreviewStatus.TooClose;
            bool hasOutsideLabel = label[c0] != requiredLabel;
            if (hasOutsideLabel && allowEarlyAbort) {
                scratch.RngAfter = walkSeed;
                scratch.CavitySize = 1;
                return scratch.Status = PreviewStatus.SurfaceEncroached;
            }

            if (scratch.Mark.Length < maxCell)
                Array.Resize(ref scratch.Mark, Math.Max(maxCell, Math.Max(64, 2 * scratch.Mark.Length)));
            if (scratch.MarkValue >= int.MaxValue - 3) {
                Array.Clear(scratch.Mark, 0, scratch.Mark.Length);
                scratch.MarkValue = 0;
            }
            int[] smark = scratch.Mark;
            int markOut = ++scratch.MarkValue;
            int markIn = ++scratch.MarkValue;

            var cav = scratch.Cavity;
            var bnd = scratch.Boundary;
            var stack = scratch.DfsStack;
            cav.Clear();
            bnd.Clear();
            stack.Clear();
            cav.Add(c0);
            stack.Add((c0, 0));
            smark[c0] = markIn;

            bool checkDih = sliverTarget > 0;
            double dihCap = checkDih ? Math.Min(sliverTarget, 180.0) : 180.0;
            double bestMinDih = dihCap;
            double tanCapSq = checkDih ? gs.TetMeshQuality.TanCapSq(bestMinDih) : double.PositiveInfinity;
            bool needStarRepair = false;
            int iter = 0;

            while (stack.Count > 0) {
                if ((++iter & 15) == 0) {
                    if (myIdx > Volatile.Read(ref stopAt))
                        return scratch.Status = PreviewStatus.Aborted;
                    if (checkDih && allowEarlyAbort && abortStrictLess) {
                        double sb = BitConverter.Int64BitsToDouble(Volatile.Read(ref sharedMinDihBits));
                        if (sb > abortDihedral) {
                            abortDihedral = sb;
                            if (bestMinDih < abortDihedral) {
                                scratch.RngAfter = walkSeed;
                                scratch.MinDihedral = bestMinDih;
                                scratch.CavitySize = cav.Count;
                                scratch.BoundarySize = bnd.Count;
                                return scratch.Status = PreviewStatus.DihedralBelowAbort;
                            }
                        }
                    }
                }
                int topIdx = stack.Count - 1;
                var (c, i) = stack[topIdx];
                if (i == 4) { stack.RemoveAt(topIdx); continue; }
                stack[topIdx] = (c, i + 1);
                int c4 = 4 * c;
                int n = cn[c4 + i];
                if (n >= 0) {
                    int mn = smark[n];
                    if (mn == markIn) continue;
                    if (mn != markOut) {
                        scratch.InSphereCalls++;
                        if (InCircumsphere(n, p, vertCount) > 0) {
                            if (label[n] != requiredLabel) {
                                if (allowEarlyAbort) {
                                    scratch.RngAfter = walkSeed;
                                    scratch.CavitySize = cav.Count + 1;
                                    scratch.BoundarySize = bnd.Count;
                                    return scratch.Status = PreviewStatus.SurfaceEncroached;
                                }
                                hasOutsideLabel = true;
                            }
                            smark[n] = markIn;
                            cav.Add(n);
                            stack.Add((n, 0));
                            continue;
                        }
                        smark[n] = markOut;
                    }
                }
                // (c, i) has n < 0 or smark[n] == markOut: in an unperturbed exact Delaunay triangulation,
                // Orient3d(fa, fb, fd, p) < 0 holds automatically (lemma_exact_delaunay_cavity_always_star_shaped in
                // tools/Z3Pilot/delaunay3_cospherical.py), so ExactPredicates.Orient3d is only checked defensively
                // when floating-point volume <= 0.
                Vector3d fa = vertices[cv[c4 + FacetIndices[i, 0]]], fb = vertices[cv[c4 + FacetIndices[i, 1]]],
                    fd = vertices[cv[c4 + FacetIndices[i, 2]]];
                if (checkDih && !needStarRepair) {
                    double dih = gs.TetMeshQuality.MinDihedralPositive(fa, fd, fb, p, bestMinDih, tanCapSq, out bool fpPos);
                    if (!fpPos && ExactPredicates.Orient3d(fa, fb, fd, p) >= 0) {
                        if (n < 0) {
                            scratch.CavitySize = cav.Count;
                            return scratch.Status = PreviewStatus.Outside;
                        }
                        needStarRepair = true;
                        continue;
                    }
                    bnd.Add((c, i));
                    if (dih < bestMinDih) {
                        bestMinDih = dih;
                        if (allowEarlyAbort && (abortStrictLess ? bestMinDih < abortDihedral : bestMinDih <= abortDihedral)) {
                            scratch.RngAfter = walkSeed;
                            scratch.MinDihedral = bestMinDih;
                            scratch.CavitySize = cav.Count;
                            scratch.BoundarySize = bnd.Count;
                            return scratch.Status = PreviewStatus.DihedralBelowAbort;
                        }
                        tanCapSq = gs.TetMeshQuality.TanCapSq(bestMinDih);
                    }
                } else {
                    if (!(((fd - fa).Cross(fb - fa)).Dot(p - fa) > 0) && ExactPredicates.Orient3d(fa, fb, fd, p) >= 0) {
                        if (n < 0) {
                            scratch.CavitySize = cav.Count;
                            return scratch.Status = PreviewStatus.Outside;
                        }
                        needStarRepair = true;
                        continue;
                    }
                    bnd.Add((c, i));
                }
            }

            if (needStarRepair) {
                while (true) {
                    scratch.StarGrows++;
                    bnd.Clear();
                    bool grown = false;
                    for (int k = 0; k < cav.Count; ++k) {
                        int c = cav[k];
                        for (int i = 0; i < 4; ++i) {
                            int n = cn[4 * c + i];
                            if (n >= 0 && smark[n] == markIn)
                                continue;
                            Vector3d fa = vertices[cv[4 * c + FacetIndices[i, 0]]], fb = vertices[cv[4 * c + FacetIndices[i, 1]]],
                                fd = vertices[cv[4 * c + FacetIndices[i, 2]]];
                            if (ExactPredicates.Orient3d(fa, fb, fd, p) >= 0) {
                                if (n < 0) {
                                    scratch.CavitySize = cav.Count;
                                    return scratch.Status = PreviewStatus.Outside;
                                }
                                if (label[n] != requiredLabel) hasOutsideLabel = true;
                                smark[n] = markIn;
                                cav.Add(n);
                                grown = true;
                            } else
                                bnd.Add((c, i));
                        }
                    }
                    if (!grown) break;
                }
                if (checkDih && !hasOutsideLabel) {
                    bestMinDih = dihCap;
                    tanCapSq = gs.TetMeshQuality.TanCapSq(bestMinDih);
                    for (int k = 0; k < bnd.Count; ++k) {
                        var (bc, bi) = bnd[k];
                        int b4 = 4 * bc;
                        Vector3d fa = vertices[cv[b4 + FacetIndices[bi, 0]]], fb = vertices[cv[b4 + FacetIndices[bi, 1]]],
                            fd = vertices[cv[b4 + FacetIndices[bi, 2]]];
                        double dih = gs.TetMeshQuality.MinDihedralPositive(fa, fd, fb, p, bestMinDih, tanCapSq, out _);
                        if (dih < bestMinDih) {
                            bestMinDih = dih;
                            tanCapSq = gs.TetMeshQuality.TanCapSq(bestMinDih);
                        }
                    }
                }
            }

            scratch.CavitySize = cav.Count;
            scratch.BoundarySize = bnd.Count;
            if (scratch.VMark.Length < vertCount + 1)
                Array.Resize(ref scratch.VMark, Math.Max(vertCount + 1, Math.Max(64, 2 * scratch.VMark.Length)));
            if (++scratch.VMarkValue == int.MaxValue) {
                Array.Clear(scratch.VMark, 0, scratch.VMark.Length);
                scratch.VMarkValue = 1;
            }
            int[] svmark = scratch.VMark;
            int svmv = scratch.VMarkValue;
            var bverts = scratch.BoundaryVerts;
            bverts.Clear();
            for (int k = 0; k < bnd.Count; ++k) {
                var (bc, bf) = bnd[k];
                int b4 = 4 * bc;
                for (int j = 0; j < 3; ++j) {
                    int v = cv[b4 + FacetIndices[bf, j]];
                    if (svmark[v] != svmv) { svmark[v] = svmv; bverts.Add(v); }
                }
            }
            for (int k = 0; k < cav.Count; ++k) {
                int c4 = 4 * cav[k];
                for (int i = 0; i < 4; ++i)
                    if (svmark[cv[c4 + i]] != svmv)
                        return scratch.Status = PreviewStatus.Failed;
            }
            if (!allowEarlyAbort) {
                for (int k = 0; k < bverts.Count; ++k)
                    if (WithinSeparation(vertices[bverts[k]], p, minSeparation))
                        return scratch.Status = PreviewStatus.TooClose;
            }
            if (hasOutsideLabel) {
                scratch.RngAfter = walkSeed;
                return scratch.Status = PreviewStatus.SurfaceEncroached;
            }
            if (checkDih && (abortStrictLess ? bestMinDih < abortDihedral : bestMinDih <= abortDihedral)) {
                scratch.RngAfter = walkSeed;
                scratch.MinDihedral = bestMinDih;
                return scratch.Status = PreviewStatus.DihedralBelowAbort;
            }
            scratch.MinDihedral = bestMinDih;
            return scratch.Status = PreviewStatus.Ready;
        }

        internal void CommitPreviewFromCavity(
            Vector3d p, int c0, List<int> cavityCells, uint rngAfter,
            out int vertex, List<int> removed = null, List<int> added = null)
        {
            undoValid = false;
            if (support) undoFreePopped.Clear();
            rng = rngAfter;

            // Mark the cavity cells and reconstruct exact BFS cavity and boundary order with zero predicate calls
            // so new cell ids, freeCells and neighbour links match Insert bit for bit.
            if (markValue >= int.MaxValue - 3) {
                Array.Clear(mark, 0, mark.Length);
                markValue = 0;
            }
            int markIn = ++markValue;
            int markBfs = ++markValue;
            for (int k = 0; k < cavityCells.Count; ++k)
                mark[cavityCells[k]] = markIn;
            Debug.Assert(mark[c0] == markIn, "c0 must be in cavityCells");

            cavity.Clear();
            boundary.Clear();
            cavity.Add(c0);
            mark[c0] = markBfs;
            for (int k = 0; k < cavity.Count; ++k) {
                int c = cavity[k];
                int c4 = 4 * c;
                for (int i = 0; i < 4; ++i) {
                    int n = cn[c4 + i];
                    if (n >= 0 && (mark[n] == markIn || mark[n] == markBfs)) {
                        if (mark[n] == markIn) {
                            mark[n] = markBfs;
                            cavity.Add(n);
                        }
                    } else {
                        boundary.Add((c, i));
                    }
                }
            }

            vertex = vertices.Count;
            vertices.Add(p);
            int nb = boundary.Count;
            newCells.Clear();
            for (int k = 0; k < nb; ++k) {
                var (c, i) = boundary[k];
                int a = cv[4 * c + FacetIndices[i, 0]], b = cv[4 * c + FacetIndices[i, 1]], d = cv[4 * c + FacetIndices[i, 2]];
                int nc = new_cell(a, d, b, vertex);
                newCells.Add(nc);
                if (support) label[nc] = label[c];
                int n = cn[4 * c + i];
                cn[4 * nc + 3] = n;
                if (n >= 0)
                    cn[4 * n + FacetTo(n, c)] = nc;
            }
            edgeLinks.Clear();
            foreach (int nc in newCells) {
                for (int j = 0; j < 3; ++j) {
                    int u = cv[4 * nc + (j + 1) % 3], w = cv[4 * nc + (j + 2) % 3];
                    long key = u < w ? ((long)u << 32) | (uint)w : ((long)w << 32) | (uint)u;
                    if (edgeLinks.TryGetValue(key, out int other)) {
                        int oc = other >> 2, oj = other & 3;
                        cn[4 * nc + j] = oc;
                        cn[4 * oc + oj] = nc;
                        edgeLinks.Remove(key);
                    } else
                        edgeLinks[key] = (nc << 2) | j;
                }
            }
            foreach (int c in cavity) {
                free_cell(c);
                removed?.Add(c);
            }
            if (added != null)
                added.AddRange(newCells);
            lastCell = newCells[0];
        }


        // ---- round insertion (Alpha Wrap 3.0 lever (B), docs/design/ALPHA_WRAP_ROUNDS.md) ----
        //
        // Insert split in three steps so that several points with pairwise disjoint cavities can be inserted in parallel
        // with the same result for every thread count: PlanInsert (read only: the cavity, its boundary and the checks of
        // Insert, against the current triangulation; any thread), AssignInsertIds (serial, in a fixed order: the vertex
        // id and the cell ids), ApplyInsert (writes only the plan's cells and the cavity's outer neighbours; plans whose
        // Reads are pairwise disjoint can be applied in parallel). For one plan, the three steps give the cells of Insert
        // (as a set of tetrahedra with their adjacency); the cell ids can differ.

        /// <summary> (round insertion) a boundary facet of a cavity: the new cell (A, B, C, new vertex) and its outer neighbour </summary>
        internal struct PlannedCell
        {
            public int A, B, C;
            /// <summary> the cell across the facet (-1 on the box) and the index of the facet in it </summary>
            public int Outer, OuterFacet;
        }

        /// <summary> (round insertion) the plan of one insertion; reusable, with its own scratch (one plan per task) </summary>
        internal sealed class InsertPlan
        {
            public Vector3d P;
            public InsertResult Result;
            /// <summary> the cavity (removed cells), in search order </summary>
            public readonly List<int> Cavity = new List<int>();
            /// <summary> every cell the plan read: the located cell, the cavity and the cells adjacent to it </summary>
            public readonly List<int> Reads = new List<int>();
            /// <summary> per boundary facet, from the triangulation the plan was made in </summary>
            public readonly List<PlannedCell> Cells = new List<PlannedCell>();
            /// <summary> set by AssignInsertIds: the new vertex and the ids of the new cells (in the order of Cells) </summary>
            public int Vertex = -1;
            public readonly List<int> NewIds = new List<int>();
            // scratch
            internal readonly CellSet InCavity = new CellSet(), Seen = new CellSet();
            internal readonly List<(int cell, int facet)> Boundary = new List<(int, int)>();
            internal readonly List<int> BoundaryVerts = new List<int>();
            internal readonly CellSet VertSet = new CellSet();
            internal readonly Dictionary<long, int> EdgeLinks = new Dictionary<long, int>();
        }

        /// <summary> small open-addressed set of non-negative ints with O(count) clear </summary>
        internal sealed class CellSet
        {
            int[] slots = new int[64];
            readonly List<int> used = new List<int>();
            public CellSet() { for (int k = 0; k < slots.Length; ++k) slots[k] = -1; }
            public void Clear()
            {
                foreach (int k in used) slots[k] = -1;
                used.Clear();
            }
            /// <summary> true if x was added (not in the set before) </summary>
            public bool Add(int x)
            {
                if (2 * (used.Count + 1) > slots.Length) grow();
                int mask = slots.Length - 1;
                int k = (int)(((uint)x * 2654435761u) >> 7) & mask;
                while (slots[k] >= 0) {
                    if (slots[k] == x) return false;
                    k = (k + 1) & mask;
                }
                slots[k] = x;
                used.Add(k);
                return true;
            }
            public bool Contains(int x)
            {
                int mask = slots.Length - 1;
                int k = (int)(((uint)x * 2654435761u) >> 7) & mask;
                while (slots[k] >= 0) {
                    if (slots[k] == x) return true;
                    k = (k + 1) & mask;
                }
                return false;
            }
            void grow()
            {
                var items = new List<int>(used.Count);
                foreach (int k in used) items.Add(slots[k]);
                slots = new int[2 * slots.Length];
                for (int k = 0; k < slots.Length; ++k) slots[k] = -1;
                used.Clear();
                foreach (int x in items) Add(x);
            }
        }

        // Locate without writing any field: its own walk state, no LastWalkSteps / lastCell
        int locate_readonly(Vector3d p, int hint, ref uint walk)
        {
            int c = hint;
            if (!IsCell(c)) {
                for (c = 0; c < maxCell && !alive[c]; ++c) { }
            }
            int prev = -1;
            int maxSteps = 64 + 4 * cellCount;
            for (int step = 0; step < maxSteps; ++step) {
                walk ^= walk << 13; walk ^= walk >> 17; walk ^= walk << 5;
                int start = (int)(walk & 3);
                int next = -2;
                for (int k = 0; k < 4; ++k) {
                    int i = (start + k) & 3;
                    int n = cn[4 * c + i];
                    if (n == prev && n >= 0)
                        continue;
                    Vector3d a = vertices[cv[4 * c + FacetIndices[i, 0]]], b = vertices[cv[4 * c + FacetIndices[i, 1]]],
                        d = vertices[cv[4 * c + FacetIndices[i, 2]]];
                    if (ExactPredicates.Orient3d(a, b, d, p) > 0) {
                        next = n;
                        break;
                    }
                }
                if (next == -2)
                    return c;
                if (next == -1)
                    return -1;
                prev = c;
                c = next;
            }
            for (c = 0; c < maxCell; ++c) {
                if (alive[c] && contains(c, p))
                    return c;
            }
            return -1;
        }

        /// <summary>
        /// (round insertion) the plan of Insert(p, hint, minSeparation) without changing the triangulation or any field of
        /// it (safe to call from several threads while nothing writes): plan.Result is what Insert would return, and for
        /// Inserted plan.Cavity / plan.Cells describe the change. The walk that locates p uses walkSeed (nonzero) instead of
        /// the shared random state; the cavity as a set does not depend on it.
        /// </summary>
        internal void PlanInsert(Vector3d p, int hint, double minSeparation, InsertPlan plan, uint walkSeed)
        {
            if (perturbed)
                throw new InvalidOperationException("Delaunay3.PlanInsert: round insertion does not support SymbolicPerturbation");
            plan.P = p;
            plan.Cavity.Clear(); plan.Reads.Clear(); plan.Cells.Clear(); plan.NewIds.Clear(); plan.Vertex = -1;
            plan.Result = plan_insert(p, hint, minSeparation, plan, walkSeed == 0 ? 1u : walkSeed);
            if (plan.Result != InsertResult.Inserted)
                plan.Cells.Clear();
        }

        InsertResult plan_insert(Vector3d p, int hint, double minSeparation, InsertPlan plan, uint walk)
        {
            if (!(p.x > Box.Min.x && p.x < Box.Max.x && p.y > Box.Min.y && p.y < Box.Max.y && p.z > Box.Min.z && p.z < Box.Max.z))
                return InsertResult.Outside;
            int c0 = locate_readonly(p, hint, ref walk);
            if (c0 < 0)
                return InsertResult.Outside;
            plan.Reads.Add(c0);
            for (int i = 0; i < 4; ++i)
                if (vertices[cv[4 * c0 + i]] == p) return InsertResult.TooClose;
            if (InCircumsphere(c0, p) <= 0)
                return InsertResult.TooClose;

            var cavity = plan.Cavity;
            var inCavity = plan.InCavity;
            inCavity.Clear();
            cavity.Add(c0);
            inCavity.Add(c0);
            InsertResult result = InsertResult.Inserted;
            for (int k = 0; k < cavity.Count; ++k) {
                int c = cavity[k];
                for (int i = 0; i < 4; ++i) {
                    int n = cn[4 * c + i];
                    if (n >= 0 && !inCavity.Contains(n) && InCircumsphere(n, p) > 0) {
                        inCavity.Add(n);
                        cavity.Add(n);
                    }
                }
            }
            var boundary = plan.Boundary;
            // (the star-shape growth of Insert, kept for parity with it: in an exact Delaunay triangulation it never adds a
            // cell, as a point in the plane of a boundary facet lies inside both circumspheres of the facet's cells or inside
            // neither, both meeting that plane in the facet's circumcircle; docs/design/ALPHA_WRAP_ROUNDS.md section 6)
            while (true) {
                boundary.Clear();
                bool grown = false, outside = false;
                for (int k = 0; k < cavity.Count && !outside; ++k) {
                    int c = cavity[k];
                    for (int i = 0; i < 4; ++i) {
                        int n = cn[4 * c + i];
                        if (n >= 0 && inCavity.Contains(n))
                            continue;
                        Vector3d a = vertices[cv[4 * c + FacetIndices[i, 0]]], b = vertices[cv[4 * c + FacetIndices[i, 1]]],
                            d = vertices[cv[4 * c + FacetIndices[i, 2]]];
                        if (ExactPredicates.Orient3d(a, b, d, p) >= 0) {
                            if (n < 0) { outside = true; break; }
                            inCavity.Add(n);
                            cavity.Add(n);
                            grown = true;
                        } else
                            boundary.Add((c, i));
                    }
                }
                if (outside) { result = InsertResult.Outside; break; }
                if (!grown)
                    break;
            }
            // the read set: the cavity and every cell adjacent to it (all cells the search tested are among them)
            var seen = plan.Seen;
            seen.Clear();
            seen.Add(c0);
            foreach (int c in cavity) {
                if (seen.Add(c)) plan.Reads.Add(c);
                for (int i = 0; i < 4; ++i) {
                    int n = cn[4 * c + i];
                    if (n >= 0 && seen.Add(n)) plan.Reads.Add(n);
                }
            }
            if (result != InsertResult.Inserted)
                return result;
            var vset = plan.VertSet;
            vset.Clear();
            var boundaryVerts = plan.BoundaryVerts;
            boundaryVerts.Clear();
            foreach (var bf in boundary)
                for (int j = 0; j < 3; ++j) {
                    int v = cv[4 * bf.cell + FacetIndices[bf.facet, j]];
                    if (vset.Add(v)) boundaryVerts.Add(v);
                }
            foreach (int c in cavity)
                for (int i = 0; i < 4; ++i)
                    if (!vset.Contains(cv[4 * c + i])) return InsertResult.Failed;
            foreach (int v in boundaryVerts)
                if (WithinSeparation(vertices[v], p, minSeparation)) return InsertResult.TooClose;
            foreach (var (c, i) in boundary) {
                int n = cn[4 * c + i];
                plan.Cells.Add(new PlannedCell() {
                    A = cv[4 * c + FacetIndices[i, 0]], B = cv[4 * c + FacetIndices[i, 2]], C = cv[4 * c + FacetIndices[i, 1]],
                    Outer = n, OuterFacet = n >= 0 ? FacetTo(n, c) : -1
                });
            }
            return InsertResult.Inserted;
        }

        /// <summary>
        /// (round insertion, serial, in the commit order) assigns the vertex id and the new cell ids of an Inserted plan:
        /// first the cavity's own ids (in cavity order), then ids from the free stack, then fresh ids; cavity ids left over
        /// (fewer new cells than removed ones) are freed here. Grows the cell arrays; ApplyInsert writes the cells.
        /// </summary>
        internal void AssignInsertIds(InsertPlan plan)
        {
            if (plan.Result != InsertResult.Inserted)
                throw new InvalidOperationException("Delaunay3: plan is not an insertion");
            // (the round insertion keeps no labels, incident cells or undo record: RefinementSupport is for a serial refiner,
            // eg MeshTetrahedralization on a Clone of the wrap's triangulation)
            if (support)
                throw new InvalidOperationException("Delaunay3: round insertion with RefinementSupport on");
            undoValid = false;
            plan.Vertex = vertices.Count;
            vertices.Add(plan.P);
            int nb = plan.Cells.Count, nt = plan.Cavity.Count;
            plan.NewIds.Clear();
            for (int k = 0; k < nb; ++k) {
                int id;
                if (k < nt) {
                    id = plan.Cavity[k];
                } else if (freeCells.Count > 0) {
                    id = freeCells.Pop();
                    cellCount++;
                } else {
                    id = maxCell++;
                    if (id >= alive.Length) {
                        int n = Math.Max(64, 2 * alive.Length);
                        Array.Resize(ref cv, 4 * n); Array.Resize(ref cn, 4 * n);
                        Array.Resize(ref stamp, n); Array.Resize(ref alive, n); Array.Resize(ref mark, n);
                    }
                    cellCount++;
                }
                plan.NewIds.Add(id);
            }
            for (int k = nb; k < nt; ++k)
                free_cell(plan.Cavity[k]);
            lastCell = plan.NewIds[0];
        }

        /// <summary>
        /// (round insertion) writes the new cells of a plan whose ids are assigned: only its new cell ids and the facet
        /// entries of the cavity's outer neighbours, from the plan alone (never from the cavity cells, whose ids are
        /// reused). Plans with pairwise disjoint Reads can be applied in parallel, in any order.
        /// </summary>
        internal void ApplyInsert(InsertPlan plan)
        {
            int nb = plan.Cells.Count, vertex = plan.Vertex;
            for (int k = 0; k < nb; ++k) {
                PlannedCell pc = plan.Cells[k];
                int id = plan.NewIds[k];
                cv[4 * id] = pc.A; cv[4 * id + 1] = pc.B; cv[4 * id + 2] = pc.C; cv[4 * id + 3] = vertex;
                cn[4 * id] = cn[4 * id + 1] = cn[4 * id + 2] = -1;
                cn[4 * id + 3] = pc.Outer;
                if (pc.Outer >= 0)
                    cn[4 * pc.Outer + pc.OuterFacet] = id;
                alive[id] = true;
                stamp[id]++;
                mark[id] = 0;
            }
            var edgeLinks = plan.EdgeLinks;
            edgeLinks.Clear();
            foreach (int nc in plan.NewIds) {
                for (int j = 0; j < 3; ++j) {
                    int u = cv[4 * nc + (j + 1) % 3], w = cv[4 * nc + (j + 2) % 3];
                    long key = u < w ? ((long)u << 32) | (uint)w : ((long)w << 32) | (uint)u;
                    if (edgeLinks.TryGetValue(key, out int other)) {
                        int oc = other >> 2, oj = other & 3;
                        cn[4 * nc + j] = oc;
                        cn[4 * oc + oj] = nc;
                        edgeLinks.Remove(key);
                    } else
                        edgeLinks[key] = (nc << 2) | j;
                }
            }
        }

        /// <summary>
        /// Checks orientation, adjacency (symmetric, matching facets) and, if checkDelaunay, the empty sphere
        /// property against all vertices (quadratic, for tests). Returns null if valid, otherwise the problem.
        /// </summary>
        public string Validate(bool checkDelaunay)
        {
            int count = 0;
            for (int c = 0; c < maxCell; ++c) {
                if (!alive[c]) continue;
                count++;
                Index4i t = GetCell(c);
                if (ExactPredicates.Orient3d(vertices[t.a], vertices[t.b], vertices[t.c], vertices[t.d]) <= 0)
                    return "cell " + c + " not positively oriented";
                for (int i = 0; i < 4; ++i) {
                    int n = cn[4 * c + i];
                    Index3i f = FacetVertices(c, i);
                    if (n < 0) {
                        // on the box: the facet lies in a box face
                        Vector3d a = vertices[f.a], b = vertices[f.b], d = vertices[f.c];
                        bool onFace = (a.x == b.x && b.x == d.x && (a.x == Box.Min.x || a.x == Box.Max.x))
                            || (a.y == b.y && b.y == d.y && (a.y == Box.Min.y || a.y == Box.Max.y))
                            || (a.z == b.z && b.z == d.z && (a.z == Box.Min.z || a.z == Box.Max.z));
                        if (!onFace) return "cell " + c + " has an open facet inside the box";
                        continue;
                    }
                    if (!alive[n]) return "cell " + c + " has a removed neighbour";
                    int j = FacetTo(n, c);
                    if (j < 0) return "adjacency of " + c + " and " + n + " not symmetric";
                    if (sorted_key(f.a, f.b, f.c) != sorted_key(FacetVertices(n, j).a, FacetVertices(n, j).b, FacetVertices(n, j).c))
                        return "cells " + c + " and " + n + " do not share their facet";
                }
                if (checkDelaunay) {
                    for (int v = 0; v < vertices.Count; ++v)
                        if (v != t.a && v != t.b && v != t.c && v != t.d && InCircumsphere(c, vertices[v], v) > 0)
                            return "vertex " + v + " inside the circumsphere of cell " + c;
                }
            }
            if (count != cellCount) return "cell count mismatch";
            return null;
        }
    }
}
