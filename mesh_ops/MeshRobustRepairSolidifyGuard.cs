using System;
using System.Collections.Generic;
using g3;

namespace gs
{
    /// <summary>
    /// The solidify guard of <see cref="MeshRobustRepair"/> (#1882): the solidify grid is sized from the box of all triangles, so where the parts of
    /// the input lie far apart a cell can be as large as a small part, which the solidify then replaces by a blob (more volume than the part) or a
    /// speck (less), both within about a cell of the part, which no other check sees (the lost-part check only asks whether the result reaches the
    /// part). Here the solidify result is compared with the parts of its input: the input is split into separable parts as in
    /// MeshRobustRepairLostParts (components whose boxes, padded by 1e-3 of their own diagonals, meet); a part is judged when its diagonal spans fewer
    /// than MinPartCells cells (where the deviation of about a cell is not small against the part); the components of the result are assigned to the
    /// parts whose boxes, padded by PartPaddingCells cells, they meet. The result is too coarse if a component meets two parts of which one is judged
    /// (two parts merged), or if the volume of a judged part's components differs from the part's own by more than VolumeBound of it. Parts of less
    /// than MinTriangles triangles, without extent or without positive volume (an open sheet) are not judged; a part the result does not reach is
    /// left to the final lost-part check. Only for inputs of 2 to MeshRobustRepairLostParts.MaxComponents components. No parallel loop; the
    /// arithmetic is sums and products of coordinates, exact under a scaling by 2^k (no underflow), so the decision is the same for a 2^k scaled input.
    /// </summary>
    internal static class MeshRobustRepairSolidifyGuard
    {
        /// <summary> a part whose diagonal spans fewer cells than this is judged (at the default SolidifyResolution of 128, a part below 1/8 of the scene) </summary>
        internal const double MinPartCells = 16;
        /// <summary> the largest relative difference of a judged part's volume in the result from its own (a sphere at 4 cells across its diagonal: 8 %) </summary>
        internal const double VolumeBound = 0.25;
        /// <summary> the padding of a part's box, in cells, within which a component of the result belongs to it (the solidify moves the surface by about a cell) </summary>
        internal const double PartPaddingCells = 2;
        internal const int MinTriangles = MeshRobustRepairLostParts.MinTriangles;

        internal sealed class Part
        {
            public AxisAlignedBox3d Box;
            public double Diagonal, Volume;
            public int Triangles;
        }

        /// <summary> the separable parts of the input (null for fewer than two parts or more than MeshRobustRepairLostParts.MaxComponents components) </summary>
        internal static List<Part> Parts(DMesh3 input)
        {
            if (input.TriangleCount == 0)
                return null;
            int[] componentOf;
            List<AxisAlignedBox3d> boxes = MeshRepairMetrics.ComponentBoxes(input, out componentOf);
            int n = boxes.Count;
            if (n < 2 || n > MeshRobustRepairLostParts.MaxComponents)
                return null;
            int[] partOfComponent = group(boxes, MeshRobustRepairLostParts.BoxPadding, out int count);
            if (count < 2)
                return null;
            var parts = new List<Part>(count);
            for (int p = 0; p < count; ++p)
                parts.Add(new Part() { Box = AxisAlignedBox3d.Empty });
            for (int c = 0; c < n; ++c) {
                Part part = parts[partOfComponent[c]];
                part.Box.Contain(boxes[c]);
            }
            foreach (Part part in parts)
                part.Diagonal = MeshRobustRepairLostParts.diagonal(part.Box);
            // the signed volume of each part about its box centre (an open part: the volume of its surface closed by the cones to the centre)
            foreach (int t in input.TriangleIndices()) {
                Index3i tv = input.GetTriangle(t);
                Part part = parts[partOfComponent[componentOf[tv.a]]];
                part.Triangles++;
                part.Volume += six_volume(input.GetVertex(tv.a), input.GetVertex(tv.b), input.GetVertex(tv.c), part.Box.Center);
            }
            foreach (Part part in parts)
                part.Volume /= 6;
            return parts;
        }

        /// <summary>
        /// true if the solidify result, made with the given finest cell size, does not keep a part of parts that its grid does not resolve (see the
        /// class comment); false if no part is judged
        /// </summary>
        internal static bool TooCoarse(List<Part> parts, DMesh3 result, double cellSize)
        {
            if (parts == null || result == null || result.TriangleCount == 0 || !(cellSize > 0) || double.IsInfinity(cellSize))
                return false;
            var judged = new bool[parts.Count];
            bool any = false;
            for (int p = 0; p < parts.Count; ++p) {
                Part part = parts[p];
                judged[p] = part.Triangles >= MinTriangles && part.Diagonal > 0 && part.Volume > 0 && part.Diagonal < MinPartCells * cellSize;
                any |= judged[p];
            }
            if (any == false)
                return false;
            double pad = PartPaddingCells * cellSize;
            var padded = new AxisAlignedBox3d[parts.Count];
            for (int p = 0; p < parts.Count; ++p)
                padded[p] = new AxisAlignedBox3d(parts[p].Box.Min - new Vector3d(pad, pad, pad), parts[p].Box.Max + new Vector3d(pad, pad, pad));
            // the result's components: their boxes and signed volumes (about the box centre of the part they are assigned to)
            int[] componentOf;
            List<AxisAlignedBox3d> boxes = MeshRepairMetrics.ComponentBoxes(result, out componentOf);
            var owner = new int[boxes.Count];
            for (int c = 0; c < boxes.Count; ++c) {
                owner[c] = -1;
                int met = 0;
                bool meetsJudged = false;
                for (int p = 0; p < parts.Count; ++p) {
                    if (meets(boxes[c], padded[p])) {
                        if (met == 0) owner[c] = p;
                        met++;
                        meetsJudged |= judged[p];
                    }
                }
                // two parts in one component, one of them not resolved by the grid: merged
                if (met > 1 && meetsJudged)
                    return true;
                if (met > 1)
                    owner[c] = -1;
            }
            var volume = new double[parts.Count];
            var reached = new bool[parts.Count];
            foreach (int t in result.TriangleIndices()) {
                Index3i tv = result.GetTriangle(t);
                int p = owner[componentOf[tv.a]];
                if (p < 0 || judged[p] == false)
                    continue;
                reached[p] = true;
                volume[p] += six_volume(result.GetVertex(tv.a), result.GetVertex(tv.b), result.GetVertex(tv.c), parts[p].Box.Center);
            }
            for (int p = 0; p < parts.Count; ++p) {
                if (judged[p] == false || reached[p] == false)
                    continue;       // (a part the result does not reach: the final lost-part check)
                double v = volume[p] / 6, own = parts[p].Volume;
                // written as !(within), so that a NaN counts as too coarse
                if (!(Math.Abs(v - own) <= VolumeBound * own))
                    return true;
            }
            return false;
        }

        // the components grouped into parts: union-find over the components whose boxes, padded by a fraction of their own diagonals, meet (the
        // grouping of MeshRobustRepairLostParts); the parts numbered in the order of their first component
        static int[] group(List<AxisAlignedBox3d> boxes, double padding, out int count)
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

        static double six_volume(Vector3d a, Vector3d b, Vector3d c, Vector3d o)
        {
            a -= o; b -= o; c -= o;
            return a.Dot(b.Cross(c));
        }

        static bool meets(AxisAlignedBox3d a, AxisAlignedBox3d b)
        {
            return a.Max.x >= b.Min.x && b.Max.x >= a.Min.x && a.Max.y >= b.Min.y && b.Max.y >= a.Min.y && a.Max.z >= b.Min.z && b.Max.z >= a.Min.z;
        }
    }
}
