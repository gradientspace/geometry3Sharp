// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using g3;

namespace gs
{
    /// <summary>
    /// Sizing fields for Remesher.TargetEdgeLengthF.
    /// </summary>
    public static class RemeshSizing
    {
        /// <summary>
        /// Target edge length from the local wall thickness of input (MeshWallThickness, InscribedSphere: the diameter
        /// of the largest ball inside the solid at the point): fraction (finite, &gt; 0, else ArgumentOutOfRangeException)
        /// times the thickness, but at least minEdgeLength
        /// (default: 1e-3 of the bounding box diagonal, so a sliver of zero thickness does not refine without bound).
        /// The thickness of a vertex of input is the smallest of its triangles' (a rim between two walls gets the
        /// thinner one), and the field at a point is interpolated over the input triangle nearest to it, from its
        /// vertices: continuous, so a point on an edge or vertex of input gets the same value whichever of its
        /// triangles is the nearest. Vertices without any thickness (NaN: open parts, degenerate triangles) are left
        /// out of the interpolation; NaN if none has one, which Remesher reads as the global target. Remesher caps the
        /// field by its global lengths and splits an edge above 1.33 times the target, so with fraction 1 the edges near
        /// walls thinner than the global target end at about the wall thickness (0.66..1.33 times it; the walls are not
        /// folded through each other), and elsewhere as before. Thread-safe (read-only queries). Input is
        /// copied (the remesher may change the mesh it got). Relative values only: scale invariant. Null if the
        /// thickness cannot be computed (empty mesh).
        /// </summary>
        public static Func<Vector3d, double> FromWallThickness(DMesh3 input, double fraction = 1.0, double minEdgeLength = -1)
        {
            if (!(fraction > 0) || double.IsInfinity(fraction))
                throw new ArgumentOutOfRangeException(nameof(fraction), "must be finite and > 0");
            DMesh3 copy = new DMesh3(input);
            var wt = new MeshWallThickness(copy) { Method = MeshWallThickness.Methods.InscribedSphere, ComputeVertices = false };
            if (wt.Compute() == false)
                return null;
            double[] tt = wt.TriangleThickness;
            double[] vt = new double[copy.MaxVertexID];
            for (int v = 0; v < vt.Length; ++v)
                vt[v] = double.NaN;
            foreach (int tid in copy.TriangleIndices()) {
                double t = tt[tid];
                if (!(t > 0) || double.IsInfinity(t))
                    continue;
                Index3i tv = copy.GetTriangle(tid);
                for (int k = 0; k < 3; ++k)
                    if (!(vt[tv[k]] <= t)) vt[tv[k]] = t;
            }
            if (minEdgeLength < 0)
                minEdgeLength = 1e-3 * copy.CachedBounds.DiagonalLength;
            var tree = new DMeshAABBTree3(copy, true);
            return interpolated(copy, tree, vt, fraction, minEdgeLength);
        }

        // the field over copy's vertex values vt (NaN: none): interpolated over the triangle nearest to p from its vertices,
        // times fraction, at least minEdgeLength; NaN if no vertex of that triangle has a value
        static Func<Vector3d, double> interpolated(DMesh3 copy, DMeshAABBTree3 tree, double[] vt, double fraction, double minEdgeLength)
        {
            return (p) => {
                int tid = tree.FindNearestTriangle(p);
                if (tid == DMesh3.InvalidID)
                    return double.NaN;
                Index3i tv = copy.GetTriangle(tid);
                var d = new DistPoint3Triangle3(p, new Triangle3d(copy.GetVertex(tv.a), copy.GetVertex(tv.b), copy.GetVertex(tv.c))).Compute();
                double sum = 0, wsum = 0;
                for (int k = 0; k < 3; ++k) {
                    double t = vt[tv[k]], w = d.TriangleBaryCoords[k];
                    if (double.IsNaN(t) || !(w > 0))
                        continue;
                    sum += w * t; wsum += w;
                }
                if (!(wsum > 0)) {
                    // the nearest point is on a corner or edge whose vertices have no value: the smallest of the others
                    double m = double.NaN;
                    for (int k = 0; k < 3; ++k)
                        if (double.IsNaN(vt[tv[k]]) == false && !(m <= vt[tv[k]])) m = vt[tv[k]];
                    if (double.IsNaN(m))
                        return double.NaN;
                    return Math.Max(fraction * m, minEdgeLength);
                }
                return Math.Max(fraction * sum / wsum, minEdgeLength);
            };
        }

        /// <summary>
        /// Target edge length from the curvature of input, after Dunyach, Vanderhaeghe, Barthe and Botsch, "Adaptive Remeshing for
        /// Real-Time Mesh Deformation" (Eurographics 2013, short papers): L = sqrt(6 maxDeviation / k - 3 maxDeviation^2), with k the
        /// largest absolute principal curvature (MeshPrincipalCurvature, Rusinkiewicz 2004). An equilateral triangle of edge L on a
        /// sphere of radius 1 / k is then at most maxDeviation from it (the sagitta of its circumcircle); k is the largest curvature,
        /// so the bound holds in the worst direction. maxDeviation: finite, &gt; 0, else ArgumentOutOfRangeException. It is the
        /// formula's target, not a bound on the result: the remesher splits only above 4/3 of the target and the curvature of a
        /// faceted input is an estimate, so the measured Hausdorff distance of a remesh is about 1.6 to 3 times maxDeviation on
        /// smooth inputs and up to about 5 times on coarse ones (docs/design/REMESH_SIZING.md); check it with RemeshCertificate.
        ///   - Creases (a dihedral angle above 30 degrees) and boundaries split the input into smooth patches; the curvature is
        ///     computed on each patch on its own, so a crease does not count as curvature (it would refine every feature line to
        ///     minEdgeLength) and a vertex on a crease gets the smallest length of its patches (a cylinder's rim: its side).
        ///   - A flat patch (k = 0) gives no length; neither does a vertex whose curvature radius is at most maxDeviation (any
        ///     triangle on it is then within maxDeviation; the smallest length is sqrt(3) maxDeviation, at radius maxDeviation),
        ///     a vertex with a coordinate that is not finite (it is left out), nor one triangle alone between creases. A triangle
        ///     of zero area has no normal and counts as bounded by creases. These vertices get the graded length below, or none
        ///     (NaN: the global target) if no vertex of their connected part has one.
        ///   - The vertex lengths are graded (gradient limiting, Persson 2006: L(v) at most L(u) + 0.3 |uv| along the edges),
        ///     at least minEdgeLength (negative: the default, 1e-3 of the diagonal of the finite vertices' bounding box; NaN or infinite:
        ///     ArgumentOutOfRangeException), and interpolated over the input triangle
        ///     nearest to a point as in FromWallThickness: continuous.
        /// Remesher caps the field by its global lengths, so the global target is the longest edge; edges get shorter where the
        /// surface curves. A surface of the same largest curvature everywhere (sphere, cylinder, torus) gets one length: no
        /// gain over a uniform target. Thread-safe (read-only queries); input is copied. Relative values only: scale invariant (2^k
        /// scales give the scaled values bit for bit). Null if input is empty.
        /// </summary>
        public static Func<Vector3d, double> FromCurvature(DMesh3 input, double maxDeviation, double minEdgeLength = -1)
        {
            return FromCurvature(input, maxDeviation, minEdgeLength, DefaultGradation, DefaultCreaseAngleDegrees, DefaultSmoothingRounds);
        }

        internal const double DefaultGradation = 0.3, DefaultCreaseAngleDegrees = 30;
        internal const int DefaultSmoothingRounds = 1;

        internal static Func<Vector3d, double> FromCurvature(DMesh3 input, double maxDeviation, double minEdgeLength,
            double gradation, double creaseAngleDegrees, int smoothingRounds)
        {
            if (input == null)
                throw new ArgumentNullException(nameof(input));
            if (!(maxDeviation > 0) || double.IsInfinity(maxDeviation))
                throw new ArgumentOutOfRangeException(nameof(maxDeviation), "must be finite and > 0");
            if (double.IsNaN(minEdgeLength) || double.IsInfinity(minEdgeLength))
                throw new ArgumentOutOfRangeException(nameof(minEdgeLength), "must be finite (negative: the default)");
            DMesh3 copy = new DMesh3(input);
            if (copy.TriangleCount == 0)
                return null;
            if (minEdgeLength < 0)
                minEdgeLength = 1e-3 * finite_bounds(copy).DiagonalLength;
            double[] vt = CurvatureLengths(copy, maxDeviation, minEdgeLength, gradation, creaseAngleDegrees, smoothingRounds);
            var tree = new DMeshAABBTree3(copy, true);
            return interpolated(copy, tree, vt, 1.0, minEdgeLength);
        }

        // the bounds of the vertices with finite coordinates (one infinite vertex would make the default floor infinite)
        static AxisAlignedBox3d finite_bounds(DMesh3 m)
        {
            var box = AxisAlignedBox3d.Empty;
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                if (MathUtil.IsFinite(p.x) && MathUtil.IsFinite(p.y) && MathUtil.IsFinite(p.z))
                    box.Contain(p);
            }
            return box;
        }

        /// <summary> the work of one CurvatureLengths call (tests: the cost does not grow with patches times vertices) </summary>
        internal sealed class CurvatureStats
        {
            /// <summary> MeshPrincipalCurvature runs, and entries of the vertex map reset between patches (counted in the reset loop, one per entry written); one instance per call (the counts add up, PatchVertices is set) </summary>
            public int CurvatureRuns, Patches;
            public long MapResets, PatchVertices;
        }

        /// <summary> the graded vertex lengths of FromCurvature, per vertex id (NaN: none) </summary>
        internal static double[] CurvatureLengths(DMesh3 m, double maxDeviation, double minEdgeLength,
            double gradation, double creaseAngleDegrees, int smoothingRounds, CurvatureStats stats = null)
        {
            double eps = maxDeviation;
            double cosCrease = Math.Cos(creaseAngleDegrees * Math.PI / 180);
            bool[] finite = new bool[m.MaxVertexID];
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                finite[v] = MathUtil.IsFinite(p.x) && MathUtil.IsFinite(p.y) && MathUtil.IsFinite(p.z);
            }
            // the triangles' normals, not normalized (relative tests only: no absolute epsilon, so any 2^k scale reads the same)
            var nrm = new Vector3d[m.MaxTriangleID];
            foreach (int t in m.TriangleIndices()) {
                Index3i tv = m.GetTriangle(t);
                Vector3d a = m.GetVertex(tv.a);
                nrm[t] = (m.GetVertex(tv.b) - a).Cross(m.GetVertex(tv.c) - a);
            }
            // a crease: a boundary, a dihedral above the angle, or a triangle without a normal (zero area, not finite)
            bool crease(int eid)
            {
                if (m.IsBoundaryEdge(eid))
                    return true;
                Index2i et = m.GetEdgeT(eid);
                Vector3d na = nrm[et.a], nb = nrm[et.b];
                double la = na.Length, lb = nb.Length;
                if (!(la > 0) || !(lb > 0) || double.IsInfinity(la) || double.IsInfinity(lb))
                    return true;
                return !((na / la).Dot(nb / lb) >= cosCrease);
            }
            // the smooth patches: triangles joined across edges that are no crease (in id order, breadth first)
            int[] patchOf = new int[m.MaxTriangleID];
            for (int i = 0; i < patchOf.Length; ++i) patchOf[i] = -1;
            var patches = new List<int[]>();
            var queue = new Queue<int>();
            foreach (int t0 in m.TriangleIndices()) {
                if (patchOf[t0] >= 0)
                    continue;
                var patch = new List<int>();
                patchOf[t0] = patches.Count;
                queue.Enqueue(t0);
                while (queue.Count > 0) {
                    int t = queue.Dequeue();
                    patch.Add(t);
                    Index3i te = m.GetTriEdges(t);
                    for (int k = 0; k < 3; ++k) {
                        if (crease(te[k]))
                            continue;
                        Index2i et = m.GetEdgeT(te[k]);
                        int o = (et.a == t) ? et.b : et.a;
                        if (o >= 0 && patchOf[o] < 0) {
                            patchOf[o] = patches.Count;
                            queue.Enqueue(o);
                        }
                    }
                }
                patches.Add(patch.ToArray());
            }
            double[] L = new double[m.MaxVertexID];
            for (int i = 0; i < L.Length; ++i) L[i] = double.NaN;
            // every patch as its own component of one mesh (its vertices copied, so the curvature of a vertex is its patch's;
            // one MeshPrincipalCurvature run for all, a vertex map reset through each patch's own vertices: the cost is the
            // mesh's size, not patches times vertices nor the largest patch's size)
            int[] map = new int[m.MaxVertexID];
            for (int i = 0; i < map.Length; ++i) map[i] = -1;
            var touched = new List<int>();
            var exploded = new DMesh3();
            var back = new List<int>();         // exploded vertex -> vertex of m
            foreach (int[] patch in patches) {
                if (patch.Length < 2)
                    continue;       // (one triangle: its vertex normals are its normal, k = 0)
                long resets = 0;
                foreach (int v in touched) { map[v] = -1; resets++; }       // (counted per entry written: the work, not the list's size)
                if (stats != null) { stats.MapResets += resets; stats.Patches++; }
                touched.Clear();
                foreach (int t in patch) {
                    Index3i tv = m.GetTriangle(t);
                    for (int k = 0; k < 3; ++k)
                        if (map[tv[k]] < 0) {
                            map[tv[k]] = exploded.AppendVertex(m.GetVertex(tv[k]));
                            back.Add(tv[k]);
                            touched.Add(tv[k]);
                        }
                    exploded.AppendTriangle(map[tv.a], map[tv.b], map[tv.c]);
                }
            }
            if (stats != null) stats.PatchVertices = exploded.VertexCount;
            if (exploded.TriangleCount > 0) {
                var pc = MeshPrincipalCurvature.Compute(exploded, smoothingRounds);
                if (stats != null) stats.CurvatureRuns++;
                foreach (int sv in exploded.VertexIndices()) {
                    int v = back[sv];
                    if (pc.Valid[sv] == false || finite[v] == false)
                        continue;
                    double k = Math.Max(Math.Abs(pc.K1[sv]), Math.Abs(pc.K2[sv]));
                    // (a curvature radius 1 / k at most eps: any triangle on it is within eps)
                    if (!(k * eps < 1) || !(k > 0) || double.IsInfinity(k))
                        continue;
                    double q = 6 * eps / k - 3 * eps * eps;
                    if (!(q > 0) || double.IsInfinity(q))
                        continue;
                    double l = Math.Max(Math.Sqrt(q), minEdgeLength);
                    if (!(L[v] <= l)) L[v] = l;
                }
            }
            // gradient limiting along the edges (Dijkstra from every vertex with a length; ties by vertex id). Vertices that
            // are not finite take part in nothing (their candidates would be NaN)
            var heap = new SortedSet<(double, int)>();
            foreach (int v in m.VertexIndices())
                if (!double.IsNaN(L[v])) heap.Add((L[v], v));
            while (heap.Count > 0) {
                var (l, v) = heap.Min;
                heap.Remove(heap.Min);
                Vector3d pv = m.GetVertex(v);
                foreach (int u in m.VtxVerticesItr(v)) {
                    if (finite[u] == false)
                        continue;
                    double cand = l + gradation * pv.Distance(m.GetVertex(u));
                    if (!(cand < double.PositiveInfinity) || L[u] <= cand)
                        continue;
                    if (!double.IsNaN(L[u])) heap.Remove((L[u], u));
                    L[u] = cand;
                    heap.Add((cand, u));
                }
            }
            return L;
        }
    }
}