using System;
using System.Collections.Generic;
using g3;

namespace gs
{
    /// <summary>
    /// The per-part guard of <see cref="MeshRobustRepair"/> (#1882): the solidify grid and the wrap's alpha are sized from the box of all triangles,
    /// so where the parts of the input lie far apart a cell can be as large as a small part, which the stage then replaces by a blob (more volume
    /// than the part) or a speck (less), both within about a cell of the part, which no other check sees (the lost-part check only asks whether the
    /// result reaches the part). Here the result is compared with the parts of the stage's input:
    /// - the parts: the input split into separable parts as in MeshRobustRepairLostParts (components whose boxes, padded by 1e-3 of their own
    ///   diagonals, meet), for 2 parts or more and at most MaxComponents components;
    /// - a part is judged when its diagonal spans fewer than MinPartCells cells (where the deviation of about a cell is not small against it) and
    ///   it has at least MinTriangles triangles;
    /// - the result's vertices are assigned to the part of their nearest input triangle if it lies within PartReachCells cells (an AABB tree of the
    ///   input; the geometry, not the parts' boxes, so a part beside the box corner of another is not taken for it);
    /// - the result is too coarse if one of its components has vertices assigned to two parts of which one is judged (two parts merged), or if
    ///   the volume of the components assigned to a judged part (each to the part most of its assigned vertices belong to) differs from the part's
    ///   own by more than VolumeBound of it plus its Spread. An open part's volume (closed by the cones to its box centre) moves with that point by
    ///   |A| |dp| / 3, A the vector area of its surface (that of its openings): Spread = |A| D / 3, D its diagonal, a deliberately conservative
    ///   bound (the apex is the box centre, so |A| D / 6 would be tight for an apex anywhere in the box). The tolerance is widened by it (a sphere
    ///   without one triangle: about 1 %; a hemisphere bowl: more than its volume, so its solidified half ball is kept). D is the diagonal of the
    ///   axis-aligned box, which changes under a rotation by up to sqrt(3), so a decision near the bound can depend on the frame (as the ratio 13 of
    ///   WrapTooCoarse). A part without positive volume (an open sheet, or a closed part that is inside out) is never judged by its volume, only by
    ///   the merge rule;
    /// - a judged part that no component is assigned to is left to the final lost-part check.
    /// No parallel loop; the arithmetic is sums and products of coordinates and the nearest-triangle query, exact under a scaling by 2^k (no
    /// underflow), so the decision is the same for a 2^k scaled input. Cost: one AABB tree of the input and one nearest-triangle query per vertex of
    /// the result, only when a part is judged.
    /// </summary>
    internal static class MeshRobustRepairSolidifyGuard
    {
        /// <summary> a part whose diagonal spans fewer cells than this is judged (at the default SolidifyResolution of 128, a part below 1/8 of the scene) </summary>
        internal const double MinPartCells = 16;
        /// <summary> the largest relative difference of a judged part's volume in the result from its own (a sphere at 4 cells across its diagonal: 8 %) </summary>
        internal const double VolumeBound = 0.25;
        /// <summary> a vertex of the result belongs to the part of its nearest input triangle if it is within this many cells of it (the stage moves the surface by about a cell) </summary>
        internal const double PartReachCells = 2;
        internal const int MinTriangles = MeshRobustRepairLostParts.MinTriangles;
        /// <summary> above this many components (a soup, not a scene of parts) the guard does not judge; MeshRobustRepairLostParts.MaxComponents </summary>
        internal const int MaxComponents = MeshRobustRepairLostParts.MaxComponents;

        internal sealed class Part
        {
            public AxisAlignedBox3d Box;
            public double Diagonal, Volume;
            /// <summary> how far the cone closure of an open part's openings can move its volume (|A| D / 3; 0 for a closed part) </summary>
            public double Spread;
            public int Triangles;
        }

        internal sealed class Input
        {
            public DMesh3 Mesh;
            public List<Part> Parts;
            /// <summary> per triangle id of Mesh its part </summary>
            public int[] PartOfTriangle;
            DMeshAABBTree3 tree;
            public DMeshAABBTree3 Tree { get { if (tree == null) tree = new DMeshAABBTree3(Mesh, true); return tree; } }
        }

        /// <summary> the separable parts of the input; null for fewer than two parts, and with skipped "too many components" above MaxComponents </summary>
        internal static Input Parts(DMesh3 input, out string skipped)
        {
            skipped = "one part";
            if (input.TriangleCount == 0)
                return null;
            int[] componentOf;
            List<AxisAlignedBox3d> boxes = MeshRepairMetrics.ComponentBoxes(input, out componentOf);
            int n = boxes.Count;
            if (n > MaxComponents)
                skipped = "too many components";
            if (n < 2 || n > MaxComponents)
                return null;
            int[] partOfComponent = group(boxes, MeshRobustRepairLostParts.BoxPadding, out int count);
            if (count < 2)
                return null;
            skipped = "";
            var parts = new List<Part>(count);
            for (int p = 0; p < count; ++p)
                parts.Add(new Part() { Box = AxisAlignedBox3d.Empty });
            for (int c = 0; c < n; ++c)
                parts[partOfComponent[c]].Box.Contain(boxes[c]);
            foreach (Part part in parts)
                part.Diagonal = MeshRobustRepairLostParts.diagonal(part.Box);
            // the signed volume of each part about its box centre, and the vector area of its surface (zero for a closed one)
            var area = new Vector3d[count];
            var partOfTriangle = new int[input.MaxTriangleID];
            foreach (int t in input.TriangleIndices()) {
                Index3i tv = input.GetTriangle(t);
                int p = partOfComponent[componentOf[tv.a]];
                partOfTriangle[t] = p;
                Part part = parts[p];
                part.Triangles++;
                Vector3d o = part.Box.Center, a = input.GetVertex(tv.a) - o, b = input.GetVertex(tv.b) - o, c = input.GetVertex(tv.c) - o;
                part.Volume += a.Dot(b.Cross(c));
                area[p] += (b - a).Cross(c - a);
            }
            for (int p = 0; p < count; ++p) {
                Part part = parts[p];
                part.Volume /= 6;
                part.Spread = 0.5 * area[p].Length * part.Diagonal / 3;
            }
            return new Input() { Mesh = input, Parts = parts, PartOfTriangle = partOfTriangle };
        }

        /// <summary>
        /// true if the stage's result, made with the given cell size (the coarse cell of the solidify, or alpha), does not keep a part of the input
        /// that the cell does not resolve (see the class comment); false if no part is judged
        /// </summary>
        internal static bool TooCoarse(Input input, DMesh3 result, double cellSize)
        {
            if (input == null || result == null || result.TriangleCount == 0 || !(cellSize > 0) || double.IsInfinity(cellSize))
                return false;
            List<Part> parts = input.Parts;
            var judged = new bool[parts.Count];
            bool any = false;
            for (int p = 0; p < parts.Count; ++p) {
                Part part = parts[p];
                judged[p] = part.Triangles >= MinTriangles && part.Diagonal > 0 && part.Diagonal < MinPartCells * cellSize;
                any |= judged[p];
            }
            if (any == false)
                return false;
            double reach = PartReachCells * cellSize;
            double prune = reach * reach >= 1e-300 && reach < double.PositiveInfinity ? reach : double.MaxValue;
            // per component of the result: how many of its vertices belong to each part (by the nearest input triangle within reach)
            int[] componentOf;
            int nc = MeshRepairMetrics.ComponentBoxes(result, out componentOf).Count;
            var counts = new Dictionary<int, int>[nc];
            DMeshAABBTree3 tree = input.Tree;
            foreach (int v in result.VertexIndices()) {
                if (result.GetVtxEdgeCount(v) == 0)
                    continue;
                double dsq;
                // (pruned at reach where its square is a normal number; below about 1e-154 it would underflow to 0: not pruned)
                int t = tree.FindNearestTriangle(result.GetVertex(v), out dsq, prune);
                // (the distance itself, not its square against reach^2: for a part far below the largest that square underflows)
                if (t == DMesh3.InvalidID || !(Math.Sqrt(dsq) <= reach))
                    continue;
                int c = componentOf[v], p = input.PartOfTriangle[t];
                if (counts[c] == null) counts[c] = new Dictionary<int, int>();
                counts[c].TryGetValue(p, out int k);
                counts[c][p] = k + 1;
            }
            var owner = new int[nc];
            for (int c = 0; c < nc; ++c) {
                owner[c] = -1;
                if (counts[c] == null)
                    continue;
                bool meetsJudged = false;
                int best = -1, bestCount = 0;
                foreach (var kv in counts[c]) {
                    meetsJudged |= judged[kv.Key];
                    if (kv.Value > bestCount || (kv.Value == bestCount && kv.Key < best)) { best = kv.Key; bestCount = kv.Value; }
                }
                // real surface near two parts, one of them not resolved: merged
                if (counts[c].Count > 1 && meetsJudged)
                    return true;
                owner[c] = best;
            }
            var volume = new double[parts.Count];
            var reached = new bool[parts.Count];
            foreach (int t in result.TriangleIndices()) {
                Index3i tv = result.GetTriangle(t);
                int p = owner[componentOf[tv.a]];
                if (p < 0 || judged[p] == false)
                    continue;
                reached[p] = true;
                Vector3d o = parts[p].Box.Center, a = result.GetVertex(tv.a) - o, b = result.GetVertex(tv.b) - o, c = result.GetVertex(tv.c) - o;
                volume[p] += a.Dot(b.Cross(c));
            }
            for (int p = 0; p < parts.Count; ++p) {
                if (judged[p] == false || reached[p] == false || !(parts[p].Volume > 0))
                    continue;       // (a part the result does not reach: the final lost-part check; a part without volume, eg a flat sheet: the merge only)
                double v = volume[p] / 6, own = parts[p].Volume;
                // written as !(within), so that a NaN counts as too coarse
                if (!(Math.Abs(v - own) <= VolumeBound * own + parts[p].Spread))
                    return true;
            }
            return false;
        }

        // the components grouped into parts: union-find over the components whose boxes, padded by a fraction of their own diagonals, meet (the
        // grouping of MeshRobustRepairLostParts); the parts numbered in the order of their first component
        internal static int[] group(List<AxisAlignedBox3d> boxes, double padding, out int count)
        {
            int n = boxes.Count;
            var padded = new AxisAlignedBox3d[n];
            for (int i = 0; i < n; ++i) {
                double d = padding * MeshRobustRepairLostParts.diagonal(boxes[i]);
                padded[i] = new AxisAlignedBox3d(boxes[i].Min - new Vector3d(d, d, d), boxes[i].Max + new Vector3d(d, d, d));
            }
            var parent = new int[n];
            for (int i = 0; i < n; ++i) parent[i] = i;
            Func<int, int> find = (i) => { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; };
            var order = new int[n];
            for (int i = 0; i < n; ++i) order[i] = i;
            Array.Sort(order, (a, b) => { int c = padded[a].Min.x.CompareTo(padded[b].Min.x); return c != 0 ? c : a.CompareTo(b); });
            for (int ii = 0; ii < n; ++ii) {
                int i = order[ii];
                for (int jj = ii + 1; jj < n && padded[order[jj]].Min.x <= padded[i].Max.x; ++jj) {
                    int j = order[jj];
                    if (meets(padded[i], padded[j])) {
                        int a = find(i), b = find(j);
                        if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
                    }
                }
            }
            var partOf = new int[n];
            var index = new Dictionary<int, int>();
            for (int i = 0; i < n; ++i) {
                int r = find(i), p;
                if (index.TryGetValue(r, out p) == false)
                    index[r] = p = index.Count;
                partOf[i] = p;
            }
            count = index.Count;
            return partOf;
        }

        static bool meets(AxisAlignedBox3d a, AxisAlignedBox3d b)
        {
            return a.Max.x >= b.Min.x && b.Max.x >= a.Min.x && a.Max.y >= b.Min.y && b.Max.y >= a.Min.y && a.Max.z >= b.Min.z && b.Max.z >= a.Min.z;
        }
    }
}
