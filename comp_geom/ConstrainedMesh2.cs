// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.ObjectModel;

namespace g3
{
    /// <summary>
    /// An owned, read-only constrained triangulation of a domain. Vertex ids below <see cref="InputCount"/> are input indices
    /// (an exact duplicate keeps its slot, is mapped to the first index with its coordinates and is in no triangle); vertices
    /// the mesher made (crossings of constraints, refinement) have ids from <see cref="InputCount"/> on (spec Q8).
    /// </summary>
    public sealed class ConstrainedMesh2
    {
        readonly Vector2d[] vertices;
        readonly Index3i[] triangles, neighbours;
        // the full triangulation of the hull behind the mesh, for point location: slots, twins, slot -> triangle id
        readonly int[] fullV, fullH, slotId, leaving;
        readonly Vector2d[] fullP;
        readonly int infinite;

        public IReadOnlyList<Vector2d> Vertices { get; }
        /// <summary> Number of input points; ids at or above it are vertices made by the mesher. </summary>
        public int InputCount { get; }
        /// <summary> Maps every input index to the vertex it became: itself, or the first input index with its coordinates. </summary>
        public IReadOnlyList<int> InputToVertex { get; }
        /// <summary> Counter-clockwise triangles, each rotated to start at its smallest id; deterministic order. </summary>
        public IReadOnlyList<Index3i> Triangles { get; }
        /// <summary> Neighbours[t][k] is across the edge opposite Triangles[t][k]; -1 on the boundary of the domain. </summary>
        public IReadOnlyList<Index3i> Neighbours { get; }
        /// <summary> The region label of each triangle (0 outside all regions). </summary>
        public IReadOnlyList<int> TriangleLabels { get; }
        /// <summary> The pieces of input constraints that are edges of the mesh, each once. </summary>
        public IReadOnlyList<Mesh2Subsegment> Subsegments { get; }
        /// <summary> Triangles below the minimum angle of a quality mesh (spec Q11); empty without one. When <see cref="QualityMesh2.MaxAngle"/> is set this is the union with the triangles above the maximum angle. </summary>
        public IReadOnlyList<int> BadTriangles { get; internal set; } = new int[0];
        /// <summary>
        /// The subset of <see cref="BadTriangles"/> below the minimum angle that is allowed by an input constraint: either the
        /// smallest angle is between two constrained edges, or its short edge spans a small input-angle pair. These triangles are
        /// valid residuals of the input geometry, not evidence that refinement stopped or failed.
        /// </summary>
        public IReadOnlyList<int> InputAngleExemptedTriangles { get; internal set; } = new int[0];
        /// <summary> Refinement stopped at the Steiner limit: the mesh is valid, its quality is not guaranteed (spec O7, Q11). </summary>
        public bool SteinerLimitReached { get; internal set; }
        /// <summary> input points and segments (indices) that quality refinement left in no triangle: parts of the domain narrower than the
        /// automatic tolerance; reported in the diagnostics too (internal: the tests read them) </summary>
        internal int[] DroppedInputPoints = new int[0], DroppedInputSegments = new int[0];
        /// <summary> per subsegment (same order as <see cref="Subsegments"/>): the input constraints the mesher holds the piece for, in its
        /// order (the first is the one quality refinement computes split points on); an input constraint's id is its index in the
        /// input's Segments, then the edges of its Rings (edge i of a ring from vertex i to i + 1), then those of the Regions' rings, each
        /// in input order; -1 for a hull edge that refinement constrained. Null when not known (snap rounding, whose mesh is of the
        /// snapped input) and for an empty result. Internal: the acceptance oracle reads it (#870) </summary>
        internal int[][] SubsegmentSources;
        /// <summary> per vertex: it existed before quality refinement (an input point, a wedge-collapse foot, or a crossing of constraints),
        /// which is where refinement puts concentric shells; true for every vertex without refinement. Null for an empty result. Internal:
        /// the acceptance oracle reads it (#870) </summary>
        internal bool[] ExistedBeforeRefinement;
        /// <summary> Active input constraint sources (with Ring = -1; VA/VB in this mesh's vertex ids or -1) and per-subsegment indices into
        /// them, so <see cref="QualityMesh2.Refine(ConstrainedMesh2, IReadOnlyList{double?}, System.Threading.CancellationToken)"/> keeps original
        /// segment endpoints without drift across chained refinements (spec O12, O17). Null on snap-rounded or empty meshes. </summary>
        internal ConstrainedDelaunayMesh2.Source[] SavedSources;
        internal int[][] SubsegmentSourceIds;
        /// <summary> Heights per vertex if the input had heights, otherwise null. </summary>
        public IReadOnlyList<double> Heights { get; }

        internal ConstrainedMesh2(Vector2d[] vertices, int inputCount, int[] inputToVertex, Index3i[] triangles, Index3i[] neighbours,
            int[] labels, Mesh2Subsegment[] subsegments, double[] heights, int[] fullV, int[] fullH, int[] slotId, Vector2d[] fullP, int infinite)
        {
            this.vertices = vertices; this.triangles = triangles; this.neighbours = neighbours;
            this.fullV = fullV; this.fullH = fullH; this.slotId = slotId; this.fullP = fullP; this.infinite = infinite;
            leaving = new int[fullP.Length];
            for (int i = 0; i < leaving.Length; ++i) leaving[i] = -1;
            for (int e = 0; e < fullV.Length; ++e) if (fullV[e] != infinite) leaving[fullV[e]] = e;
            InputCount = inputCount;
            Vertices = new ReadOnlyCollection<Vector2d>(vertices);
            InputToVertex = new ReadOnlyCollection<int>(inputToVertex);
            Triangles = new ReadOnlyCollection<Index3i>(triangles);
            Neighbours = new ReadOnlyCollection<Index3i>(neighbours);
            TriangleLabels = new ReadOnlyCollection<int>(labels);
            Subsegments = new ReadOnlyCollection<Mesh2Subsegment>(subsegments);
            Heights = heights == null ? null : new ReadOnlyCollection<double>(heights);
        }

        public int TriangleCount => triangles.Length;

        /// <summary>
        /// The mesh as a 2.5D <see cref="DMesh3"/>: vertex i is (x, y, z) with z = <see cref="Heights"/>[i], or z = 0 when the input had
        /// no heights (a flat mesh in the plane z = 0, so a mesh without heights needs no special case). Vertex and triangle ids are the
        /// same as here: vertex i of the result is <see cref="Vertices"/>[i] and triangle t is <see cref="Triangles"/>[t], so
        /// <see cref="InputToVertex"/>, <see cref="BadTriangles"/> and the subsegments keep their meaning. A vertex no triangle uses (an
        /// exact duplicate of an input point, an input point outside the domain) stays an isolated vertex of the result; the triangles
        /// keep their counter-clockwise orientation (normals towards +z). When <paramref name="labelsAsGroups"/> is set, triangle groups are
        /// enabled and the group of each triangle is its region label (<see cref="TriangleLabels"/>, 0 outside all regions). No per-vertex
        /// normals, colours or UVs are allocated. Coordinates are copied as they are; nothing is rounded or moved.
        /// </summary>
        /// <exception cref="InvalidOperationException">A triangle could not be added to the <see cref="DMesh3"/> (a non-manifold edge
        /// or a repeated vertex). Not reachable for a mesh this class returns, whose triangles form a valid triangulation; the check
        /// guards the id correspondence.</exception>
        public DMesh3 ToDMesh3(bool labelsAsGroups = true)
        {
            var mesh = new DMesh3(false, false, false, labelsAsGroups);
            var labels = TriangleLabels;
            for (int i = 0; i < vertices.Length; ++i)
                mesh.AppendVertex(new Vector3d(vertices[i].x, vertices[i].y, Heights == null ? 0 : Heights[i]));
            for (int t = 0; t < triangles.Length; ++t) {
                int id = mesh.AppendTriangle(triangles[t], labelsAsGroups ? labels[t] : -1);
                if (id != t) throw new InvalidOperationException("triangle " + t + " could not be added to the DMesh3 (" + id + ")");
            }
            return mesh;
        }

        /// <summary>
        /// The same mesh with fewer input points: the points appended by snap rounding (crossing and restore pixels, SnapRounding2)
        /// or wedge collapse (foot vertices, WedgeCollapse2) become vertices made by the mesher, so ids at or above
        /// <paramref name="inputCount"/> are no input points
        /// </summary>
        internal ConstrainedMesh2 WithInputCount(int inputCount)
        {
            var map = new int[inputCount];
            for (int i = 0; i < inputCount; ++i) map[i] = InputToVertex[i];
            return WithInputMapping(inputCount, map, keepMetadata: false);
        }

        /// <summary>
        /// The same mesh with a given input count and mapping (used by snap rounding and <see cref="QualityMesh2.Refine(ConstrainedMesh2, IReadOnlyList{double?}, System.Threading.CancellationToken)"/>):
        /// vertices at or above <paramref name="inputCount"/> that are in no triangle and no input mapping entry are dropped and higher ids compact down (spec Q8).
        /// </summary>
        internal ConstrainedMesh2 WithInputMapping(int inputCount, int[] inputToVertex, bool keepMetadata)
        {
            var map = (int[])inputToVertex.Clone();
            // the mesh of the snapped input took the vertices snap rounding made (crossings) as its input points, and keeps every input
            // point; a made vertex in no triangle and no input point's vertex (a crossing inside a hole) is dropped, as the mesher drops
            // its own unused vertices (spec Q8: made vertices are in triangles), and the ids above it move down
            var keep = new bool[vertices.Length];
            for (int v = 0; v < Math.Min(inputCount, vertices.Length); ++v) keep[v] = true;
            foreach (var t in triangles) { keep[t.a] = true; keep[t.b] = true; keep[t.c] = true; }
            foreach (int v in map) if (v >= 0) keep[v] = true;
            var newId = new int[vertices.Length];
            int count = 0;
            for (int v = 0; v < vertices.Length; ++v) newId[v] = keep[v] ? count++ : -1;
            if (count == vertices.Length) {
                var same = new ConstrainedMesh2(vertices, inputCount, map, triangles, neighbours, TriangleLabels.ToArray(), Subsegments.ToArray(),
                    Heights?.ToArray(), fullV, fullH, slotId, fullP, infinite) {
                    BadTriangles = BadTriangles, InputAngleExemptedTriangles = InputAngleExemptedTriangles, SteinerLimitReached = SteinerLimitReached,
                    DroppedInputPoints = DroppedInputPoints, DroppedInputSegments = DroppedInputSegments
                };
                // (which vertices existed before refinement is kept also when the sources are not: the wedge collapse (O13) and its oracle need it on snap-rounded meshes)
                same.ExistedBeforeRefinement = ExistedBeforeRefinement;
                if (keepMetadata) {
                    same.SubsegmentSources = SubsegmentSources;
                    same.SavedSources = SavedSources;
                    same.SubsegmentSourceIds = SubsegmentSourceIds;
                }
                return same;
            }
            var kept = new Vector2d[count];
            double[] keptHeights = Heights == null ? null : new double[count];
            for (int v = 0; v < vertices.Length; ++v) if (keep[v]) { kept[newId[v]] = vertices[v]; if (keptHeights != null) keptHeights[newId[v]] = Heights[v]; }
            for (int i = 0; i < inputCount; ++i) if (map[i] >= 0) map[i] = newId[map[i]];
            var tris = new Index3i[triangles.Length];
            for (int i = 0; i < tris.Length; ++i) tris[i] = new Index3i(newId[triangles[i].a], newId[triangles[i].b], newId[triangles[i].c]);
            var subs = Subsegments.ToArray();
            for (int i = 0; i < subs.Length; ++i) { subs[i].A = newId[subs[i].A]; subs[i].B = newId[subs[i].B]; }
            var compacted = new ConstrainedMesh2(kept, inputCount, map, tris, neighbours, TriangleLabels.ToArray(), subs,
                keptHeights, fullV, fullH, slotId, fullP, infinite) {
                BadTriangles = BadTriangles, InputAngleExemptedTriangles = InputAngleExemptedTriangles, SteinerLimitReached = SteinerLimitReached,
                DroppedInputPoints = DroppedInputPoints, DroppedInputSegments = DroppedInputSegments
            };
            if (ExistedBeforeRefinement != null) {
                var keptBefore = new bool[count];
                for (int v = 0; v < vertices.Length; ++v) if (keep[v]) keptBefore[newId[v]] = ExistedBeforeRefinement[v];
                compacted.ExistedBeforeRefinement = keptBefore;
            }
            if (keepMetadata) {
                compacted.SubsegmentSources = SubsegmentSources;
                compacted.SubsegmentSourceIds = SubsegmentSourceIds;
                if (SavedSources != null) {
                    var keptSources = new ConstrainedDelaunayMesh2.Source[SavedSources.Length];
                    for (int i = 0; i < SavedSources.Length; ++i) {
                        var s = SavedSources[i];
                        s.VA = s.VA >= 0 && s.VA < newId.Length ? newId[s.VA] : -1;
                        s.VB = s.VB >= 0 && s.VB < newId.Length ? newId[s.VB] : -1;
                        keptSources[i] = s;
                    }
                    compacted.SavedSources = keptSources;
                }
            }
            return compacted;
        }

        static int Next(int e) => e % 3 == 2 ? e - 2 : e + 1;
        static int Prev(int e) => e % 3 == 0 ? e + 2 : e - 1;
        bool Ghost(int s) => fullV[3 * s] == infinite || fullV[3 * s + 1] == infinite || fullV[3 * s + 2] == infinite;

        /// <summary>
        /// Locates a point in the closed triangles of the mesh, including points on edges and vertices. Of several triangles that
        /// contain it, the smallest id is returned. Exact; a walk in the triangulation of the hull behind the mesh.
        /// </summary>
        /// <param name="point">Finite coordinates with absolute values at most 1e70.</param>
        /// <param name="triangleId">The containing triangle, or -1 outside the domain.</param>
        /// <exception cref="ArgumentException">A coordinate is not finite or out of range.</exception>
        public bool TryLocate(Vector2d point, out int triangleId)
        {
            DelaunayMesh2.CheckCoordinate(point.x, point.y, "point");
            int hint = -1;
            return TryLocateMinArea(point, null, ref hint, out _, out triangleId);
        }

        /// <summary>
        /// Hinted exact point location in the full hull triangulation behind the mesh. Sets <paramref name="triangleId"/> to the
        /// smallest domain triangle id containing <paramref name="point"/> (or -1 outside the domain), and when <paramref name="areas"/>
        /// is non-null sets <paramref name="minArea"/> to the minimum non-null entry among all containing domain triangles.
        /// Updates <paramref name="hintSlot"/> for O(1) amortised walk cost.
        /// </summary>
        internal bool TryLocateMinArea(Vector2d point, double?[] areas, ref int hintSlot, out double? minArea, out int triangleId)
        {
            minArea = null;
            triangleId = -1;
            if (triangles.Length == 0) return false;
            int slots = fullV.Length / 3;
            int t = hintSlot >= 0 && hintSlot < slots && !Ghost(hintSlot) ? hintSlot : 0;
            while (t < slots && Ghost(t)) ++t;
            if (t == slots) return false;
            // deterministic stochastic walk: constrained triangulations need not be globally Delaunay, so varying the first edge tried
            // prevents cycling while staying deterministic; the result is exact regardless of the path taken
            uint state = 2463534242u ^ ((uint)t * 2654435761u);
            if (state == 0) state = 2463534242u;
            long limit = 4L * slots + 16;
            bool found = false;
            for (long step = 0; step < limit; ++step) {
                state ^= state << 13; state ^= state >> 17; state ^= state << 5;
                int start = (int)(state % 3), moved = -1;
                for (int j = 0; j < 3; ++j) {
                    int e = 3 * t + (start + j) % 3;
                    if (ExactPredicates.Orient2d(fullP[fullV[e]], fullP[fullV[Next(e)]], point) < 0) { moved = e; break; }
                }
                if (moved < 0) { found = true; break; }
                t = fullH[moved] / 3;
                if (Ghost(t)) return false;   // outside the hull
            }
            if (!found) {
                t = -1;
                for (int s = 0; s < slots && t < 0; ++s) if (!Ghost(s) && ContainsSlot(s, point)) t = s;
                if (t < 0) return false;
            }
            hintSlot = t;
            // all slots that contain the point: t, a neighbour across an edge through it, or the star of a vertex at it
            int best = int.MaxValue;
            double? bestArea = null;
            void Consider(int s)
            {
                if (Ghost(s)) return;
                int id = slotId[s];
                if (id < 0) return;
                if (id < best) best = id;
                if (areas != null) {
                    var a = areas[id];
                    if (a != null && (bestArea == null || a.Value < bestArea.Value)) bestArea = a;
                }
            }
            Consider(t);
            for (int k = 0; k < 3; ++k) {
                int e = 3 * t + k, v = fullV[e];
                if (fullP[v].x == point.x && fullP[v].y == point.y) {
                    int start = leaving[v], h = start;
                    do { Consider(h / 3); h = fullH[Prev(h)]; } while (h != start);
                }
                if (ExactPredicates.Orient2d(fullP[v], fullP[fullV[Next(e)]], point) == 0) Consider(fullH[e] / 3);
            }
            if (best == int.MaxValue) return false;
            triangleId = best;
            minArea = bestArea;
            return true;
        }

        /// <summary>
        /// Hinted exact point location for the exact rational centroid (a + b + c) / 3 in the full hull triangulation behind the mesh.
        /// Immune to double rounding of the centroid on thin, huge, subnormal, or mixed-scale triangles.
        /// </summary>
        internal bool TryLocateCentroidMinArea(Vector2d a, Vector2d b, Vector2d c, double?[] areas, ref int hintSlot, out double? minArea, out int triangleId)
        {
            minArea = null;
            triangleId = -1;
            if (triangles.Length == 0) return false;
            int slots = fullV.Length / 3;
            int t = hintSlot >= 0 && hintSlot < slots && !Ghost(hintSlot) ? hintSlot : 0;
            while (t < slots && Ghost(t)) ++t;
            if (t == slots) return false;
            uint state = 2463534242u ^ ((uint)t * 2654435761u);
            if (state == 0) state = 2463534242u;
            long limit = 4L * slots + 16;
            bool found = false;
            for (long step = 0; step < limit; ++step) {
                state ^= state << 13; state ^= state >> 17; state ^= state << 5;
                int start = (int)(state % 3), moved = -1;
                for (int j = 0; j < 3; ++j) {
                    int e = 3 * t + (start + j) % 3;
                    if (DelaunayMesh2.OrientCentroid2d(fullP[fullV[e]], fullP[fullV[Next(e)]], a, b, c) < 0) { moved = e; break; }
                }
                if (moved < 0) { found = true; break; }
                t = fullH[moved] / 3;
                if (Ghost(t)) return false;
            }
            if (!found) {
                t = -1;
                for (int s = 0; s < slots && t < 0; ++s) if (!Ghost(s) && ContainsSlotCentroid(s, a, b, c)) t = s;
                if (t < 0) return false;
            }
            hintSlot = t;
            int best = int.MaxValue;
            double? bestArea = null;
            void Consider(int s)
            {
                if (Ghost(s)) return;
                int id = slotId[s];
                if (id < 0) return;
                if (id < best) best = id;
                if (areas != null) {
                    var ar = areas[id];
                    if (ar != null && (bestArea == null || ar.Value < bestArea.Value)) bestArea = ar;
                }
            }
            Consider(t);
            for (int k = 0; k < 3; ++k) {
                int e = 3 * t + k, v = fullV[e];
                if (DelaunayMesh2.CentroidEqualsVertex(fullP[v], a, b, c)) {
                    int start = leaving[v], h = start;
                    do { Consider(h / 3); h = fullH[Prev(h)]; } while (h != start);
                }
                if (DelaunayMesh2.OrientCentroid2d(fullP[v], fullP[fullV[Next(e)]], a, b, c) == 0) Consider(fullH[e] / 3);
            }
            if (best == int.MaxValue) return false;
            triangleId = best;
            minArea = bestArea;
            return true;
        }

        bool ContainsSlot(int s, Vector2d p)
        {
            for (int k = 0; k < 3; ++k)
                if (ExactPredicates.Orient2d(fullP[fullV[3 * s + k]], fullP[fullV[3 * s + (k + 1) % 3]], p) < 0) return false;
            return true;
        }

        bool ContainsSlotCentroid(int s, Vector2d a, Vector2d b, Vector2d c)
        {
            for (int k = 0; k < 3; ++k)
                if (DelaunayMesh2.OrientCentroid2d(fullP[fullV[3 * s + k]], fullP[fullV[3 * s + (k + 1) % 3]], a, b, c) < 0) return false;
            return true;
        }
    }

    /// <summary> Outcome of a constrained triangulation. </summary>
    public sealed class ConstrainedTriangulation2Result
    {
        public Triangulation2Status Status { get; }
        public Triangulation2FailureKind FailureKind { get; }
        /// <summary> On failure, a coordinate where the problem was found. </summary>
        public Vector2d? ProblemCoordinate { get; }
        public string FailureDetail { get; }
        /// <summary> The mesh on Success or Empty, null on Failed. </summary>
        public ConstrainedMesh2 Mesh { get; }
        /// <summary> Inputs that were ignored or adjusted, with the reason (seeds on constraints, conflicting heights, ...). </summary>
        public IReadOnlyList<string> Diagnostics { get; }

        internal ConstrainedTriangulation2Result(Triangulation2Status status, Triangulation2FailureKind kind, ConstrainedMesh2 mesh,
            IReadOnlyList<string> diagnostics, Vector2d? problem = null, string detail = null)
        {
            Status = status; FailureKind = kind; Mesh = mesh; Diagnostics = diagnostics; ProblemCoordinate = problem; FailureDetail = detail;
        }
    }
}
