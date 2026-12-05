// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using g3.CoreMathPort;

namespace g3
{
    /// <summary>
    /// Quality mesh of a domain: the constrained Delaunay triangulation of <see cref="ConstrainedDelaunayMesh2"/>, refined by
    /// Delaunay refinement until every triangle meets the minimum angle, the maximum area and the size function, or the Steiner
    /// limit is reached. Conforming: every output triangle has an empty circumcircle, also across segments, except across
    /// locked segments, which are never split (spec O2, O9).
    /// </summary>
    /// <remarks>
    /// <para>Ruppert's algorithm (1995) with Shewchuk's refinements (2002): encroached subsegments are split first, a bad
    /// triangle gets a vertex at its circumcentre unless that would encroach a subsegment, which is then split instead; a
    /// subsegment at an input vertex is split at a power of two from it (concentric shells), so that small input angles do not
    /// make refinement run away. Triangles whose small angle lies between two constrained edges are not refined for their angle.
    /// Split points are computed on the original input segment, so they stay within rounding of it however often a piece is
    /// split (spec O12).</para>
    /// <para>Without <see cref="Conforming"/> (the default), only a vertex inside the diametral lens of a subsegment encroaches on it
    /// (Shewchuk 2002, section 6.4: the points that see it under at least 120 degrees, a narrower region than the diametral circle)
    /// when the angle bound is at most arcsin(sqrt 3 / 4) = 25.65 degrees, the bound the paper proves for lenses; above it the
    /// diametral circle is used. As the paper's rule says (after Chew 1993), before a subsegment is bisected the free vertices (made by
    /// refinement, on no constraint) in its open diametral circle that see its midpoint are deleted. The paper's termination proof is
    /// for circumcentres and midpoint bisection; this mesher also inserts off-centres, splits at concentric shells next to input
    /// vertices and, on the snap grid, rounds every point to a pixel centre, so termination here is measured (catalogue, corpus, Herne
    /// tiles), not proven, and the Steiner limit bounds every run. With Conforming the circle is always used (O2).</para>
    /// <para>Terminates: angles up to about 33 degrees converge on ordinary input; any input stops at the Steiner limit
    /// (default 10 x (points + segments) + 100 000, spec Q13). Pieces that are too short to split in doubles stay as they are.</para>
    /// <para>Locked segments and locked rings (<see cref="Mesh2Segment.Locked"/>, <see cref="Mesh2Ring.Locked"/>; spec O8, O9) are
    /// never split by refinement; crossing constraints are still split at their intersections when <see cref="ResolveCrossings"/> is on.
    /// When a bad triangle's circumcentre or off-centre walks into or lands on a locked edge, refinement falls back to the triangle's
    /// centroid (for area or size-function bounds) or to valid interior candidates with a strict insertion-radius floor (for angle bounds),
    /// leaving only triangles whose circumcentre is genuinely blocked behind a locked edge (listed in
    /// <see cref="ConstrainedMesh2.BadTriangles"/> when below the angle). Under both <see cref="MinAngle"/> and <see cref="MaxArea"/>,
    /// triangles incident to a locked edge of length L have an angle-consistent area floor of (L^2 / 4) tan(MinAngle); with
    /// <see cref="MinAngle"/> = 0 there is no area floor.</para>
    /// <para>Existing triangulations can be refined further via <see cref="Refine(TriangulationMesh2, IReadOnlyList{double?}, CancellationToken)"/>
    /// and <see cref="Refine(ConstrainedMesh2, IReadOnlyList{double?}, CancellationToken)"/> with optional per-triangle maximum areas (spec I8, O17).</para>
    /// </remarks>
    public sealed class QualityMesh2
    {
        /// <summary> Minimum angle in degrees, at least 0 and below 60 (0: no angle bound). Default 20 (spec O3). </summary>
        public double MinAngle = 20;
        /// <summary>
        /// Maximum triangle angle in degrees, in (60, 180], or null (the default: no bound; 180 is a valid bound that nothing can
        /// violate, so it changes nothing). Combined with <see cref="MinAngle"/>, <see cref="MaxArea"/> and <see cref="SizeFunction"/>
        /// (spec Q3, O4). Best effort: the minimum-angle termination proofs do not cover splitting for the maximum angle, so the
        /// run is bounded by <see cref="SteinerLimit"/> and the refinement work cap, and every triangle that still violates the bound
        /// is listed in <see cref="ConstrainedMesh2.BadTriangles"/>, which with this option is the union of the triangles below
        /// <see cref="MinAngle"/> and those above this angle. Below 90 degrees (every angle of every triangle acute) there is no
        /// guarantee at all. Near 90 degrees with small input angles (about 3 degrees) the run goes on to the Steiner limit and ends
        /// with <see cref="ConstrainedMesh2.SteinerLimitReached"/>. A triangle is left above the bound when its split fails (a locked
        /// edge or a blocked or unsplittable position, oracle exemptions), when the snap grid is below its two-pixel floor, or when the
        /// Steiner limit or the work cap stops the run.
        /// </summary>
        public double? MaxAngle;
        bool HasMaxAngle => MaxAngle.HasValue && MaxAngle.Value < 180;
        /// <summary> Maximum triangle area, or null. </summary>
        public double? MaxArea;
        /// <summary>
        /// Target size at a point: the longest edge of a triangle may be at most h(x, y) at its centroid (decision D9), or null. Must
        /// be deterministic and thread safe; it is combined with the other bounds by taking the stricter one.
        /// </summary>
        public Func<double, double, double> SizeFunction;
        /// <summary> Most Steiner points to insert, or null for 10 x (points + segments) + 100 000. Every insertion counts, also of a
        /// vertex that is deleted later (diametral lenses delete free vertices before a bisection), so the output may hold fewer Steiner
        /// points than the limit when it was reached. </summary>
        public int? SteinerLimit;
        /// <summary>
        /// Conforming Delaunay even without bounds: split subsegments until none is encroached (spec O2), encroachment by the
        /// diametral circle. Off (the default): the result is constrained Delaunay, and up to 25.65 degrees encroachment is by the
        /// diametral lens, which inserts fewer points.
        /// </summary>
        public bool Conforming;
        /// <summary> Split crossing constraints (default); off: a crossing is a failure. </summary>
        public bool ResolveCrossings = true;
        /// <summary>
        /// Snap tolerance in coordinate units (spec O11, decision D14), as <see cref="ConstrainedDelaunayMesh2.SnapTolerance"/>; 0: automatic
        /// only. Every vertex refinement adds is on the grid too (owner decision 2026-11-01): Steiner and split points are rounded to pixel
        /// centres when inserted; a triangle whose shortest edge is at most two pixels is not refined; a triangle whose rounded point is
        /// taken or within half a pixel of a constraint stays, and a subsegment without a valid split point on the grid stays; both are
        /// counted in the diagnostics.
        /// The input's own rounding moves a point by at most half a pixel per axis; refinement vertices are hot pixels too and may reroute other
        /// chains, so at a sub-pixel wedge a chain can end up to about 2 pixels from its input edge (MESHING2D_SNAP.md, D14, amended 2026-11-10).
        /// </summary>
        public double SnapTolerance;

        /// <summary>
        /// Thin-wedge collapse tolerance in coordinate units (spec O13, F-19), as <see cref="ConstrainedDelaunayMesh2.WedgeTolerance"/>;
        /// 0 (default): off. A moved vertex lies on its host within rounding, not exactly (see there). Typical production value:
        /// <c>3 * SnapTolerance</c>.
        /// </summary>
        public double WedgeTolerance;


        /// <summary>
        /// Optional decimal output grid precision (spec O12, F-65): when set to <c>d</c> in <c>0..15</c>, snaps the input and
        /// every constructed or Steiner vertex onto the decimal grid of spacing <c>10^-d</c> with exact decimal centres
        /// <c>k / 10^d</c> (bit-identical to <see cref="Math.Round(double, int)"/> to <c>d</c> places, so post-export decimal
        /// rounding changes no coordinate and flips no triangle). Inherits the snap-grid index limit (<c>|coord| * 10^d &lt; 2^40</c>);
        /// setting a non-zero <see cref="SnapTolerance"/> that disagrees with <c>10^-d</c> throws <see cref="ArgumentException"/>.
        /// <c>null</c> (default): disabled (uses <see cref="SnapTolerance"/>).
        /// </summary>
        public int? OutputDecimalPlaces;

        /// <summary>
        /// Remove redundant free interior Steiner points after refinement (spec O14, default <c>false</c>).
        /// Only free Steiner vertices (created by refinement and not on any constrained segment or hull boundary) are
        /// candidates; a vertex is removed only when the exact Delaunay retriangulation of its star polygon satisfies
        /// all active minimum-angle, area, non-encroachment, and Delaunay invariants without increasing the number of
        /// triangles below <see cref="MinAngle"/>. Disabled when <see cref="SizeFunction"/> is set (spec O14 / O6).
        /// Deterministic.
        /// </summary>
        public bool ReduceSteiner;

        /// <summary>
        /// Number of post-refinement Steiner-point smoothing passes (spec O15, F-64/c); 0 (default): off.
        /// Each pass visits every free Steiner vertex (created by refinement and not on any constraint or hull boundary)
        /// in deterministic vertex-index order and relocates it only if the move strictly improves the smallest angle of
        /// its incident star while keeping exact orientation, local/conforming Delaunay invariants, active area/size
        /// bounds, and the snap grid (when set).
        /// </summary>
        public int SmoothingPasses;

        /// <summary>
        /// Coarsening after refinement (opt-in, default 0: off): at most this many rounds, each a pass of the vertex removal of
        /// <see cref="ReduceSteiner"/>, a pass of the (2,1) move that replaces two adjacent free Steiner vertices by one point
        /// (M. A. Abdelkader, S. A. Mitchell, M. S. Ebeida, CG:YRF 2014; not on the snap grid) and one optimal-Delaunay-triangulation
        /// smoothing pass (L. Chen, J. Xu 2004). Every step is checked exactly as in <see cref="ReduceSteiner"/> and
        /// <see cref="SmoothingPasses"/> (a move need only keep the smallest angle above <see cref="MinAngle"/>), so the result meets
        /// every bound refinement met, with fewer triangles. The rounds stop when one neither removes nor moves a vertex, or after two
        /// idle rounds in a row (fewer removals than one in a thousand of the live Steiner vertices, at least one). Disabled like
        /// <see cref="ReduceSteiner"/>, with a diagnostic; serial and deterministic. The global path visits every vertex in a round;
        /// the opt-in <see cref="CoarseningLocalSmoothing"/> keeps a frontier between rounds. On the 200k-triangle benchmark the
        /// idle rule keeps 100 requested rounds below 10 s on net10.0 (docs/design/MESHING2D_GRADED_SEEDING.md).
        /// </summary>
        public int CoarseningRounds;

        /// <summary>
        /// Opt-in for <see cref="CoarseningRounds"/> (default false: every round visits every vertex): after the first round, the
        /// smoothing moves only vertices near the removals and (2,1) moves of the rounds, and each pass tries only the vertices whose
        /// neighbourhood changed since that pass last tried them. The later rounds then cost in proportion to what changes, not to
        /// the mesh (#1990); the result has somewhat more triangles than with the global smoothing (on 200k triangles about 0.7 to
        /// 0.8 % more for about 30 to 40 % less time; on small meshes about 2 % more and no gain; docs/design/MESHING2D_GRADED_SEEDING.md). Every bound is kept
        /// as with the default; deterministic. Ignored on the snap grid (its pixel checks reach beyond a vertex's neighbourhood).
        /// </summary>
        public bool CoarseningLocalSmoothing;

        /// <exception cref="ArgumentException">An option or the input is invalid (an angle outside [0, 60), a non-positive area, an invalid WedgeTolerance, or conflicting SnapTolerance / OutputDecimalPlaces).</exception>
        /// <exception cref="ArgumentOutOfRangeException"><see cref="OutputDecimalPlaces"/> is outside <c>[0, 15]</c>, or <see cref="SmoothingPasses"/> or <see cref="CoarseningRounds"/> is negative.</exception>
        public ConstrainedTriangulation2Result Compute(ConstrainedMesh2Input input, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            ValidateOptions(out double snapTolerance, out int decimalPlaces);
            if (input.Regions != null)
                foreach (var r in input.Regions)
                    if (r != null && r.MaxArea != null && !(r.MaxArea.Value > 0)) throw new ArgumentException("a region's MaxArea must be positive");

            // Thin-wedge collapse (spec O13) preprocesses the input; Refine of an existing mesh has no such step
            int origInputCount = input.Points?.Count ?? 0;
            int mergedV = 0, reroutedE = 0;
            if (WedgeTolerance > 0) {
                new ConstrainedDelaunayMesh2.Builder(input, true, cancellationToken).Validate();
                if (!ConstrainedDelaunayMesh2.HullHasNoArea(input))
                    input = WedgeCollapse2.Apply(input, WedgeTolerance, cancellationToken, out mergedV, out reroutedE);
                cancellationToken.ThrowIfCancellationRequested();
            }

            var result = ComputeCore(input, null, snapTolerance, decimalPlaces, cancellationToken);
            if (mergedV == 0 && reroutedE == 0) return result;

            var diagnostics = new List<string> {
                "wedge: tolerance " + WedgeTolerance.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                + ", merged " + mergedV + " vertices, rerouted " + reroutedE + " edges"
            };
            if (result.Diagnostics != null) diagnostics.AddRange(result.Diagnostics);
            return new ConstrainedTriangulation2Result(result.Status, result.FailureKind, result.Mesh?.WithInputCount(origInputCount), diagnostics,
                result.ProblemCoordinate, result.FailureDetail);
        }

        /// <summary>
        /// Refines an existing point-set triangulation further (spec I8, O17), keeping its vertices and convex hull while enforcing
        /// this instance's quality bounds and optional per-triangle maximum areas. Does not modify <paramref name="mesh"/> (spec I9).
        /// </summary>
        /// <param name="mesh">The triangulation to refine.</param>
        /// <param name="triangleMaxAreas">Optional per-triangle maximum area (length equal to <see cref="TriangulationMesh2.TriangleCount"/>;
        /// null entries leave that triangle without a per-triangle limit). Combined with <see cref="MaxArea"/> by taking the stricter bound.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is null.</exception>
        /// <exception cref="ArgumentException">An option is invalid, or <paramref name="triangleMaxAreas"/> has the wrong length or a non-positive/non-finite entry.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><see cref="OutputDecimalPlaces"/> is outside <c>[0, 15]</c>, or <see cref="SmoothingPasses"/> or <see cref="CoarseningRounds"/> is negative.</exception>
        public ConstrainedTriangulation2Result Refine(TriangulationMesh2 mesh, IReadOnlyList<double?> triangleMaxAreas = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            ValidateOptions(out double snapTolerance, out int decimalPlaces);
            var areas = ValidateTriangleAreas(triangleMaxAreas, mesh.TriangleCount);
            cancellationToken.ThrowIfCancellationRequested();
            if (mesh.TriangleCount == 0)
                return RefineEmptyMesh(mesh.Vertices, mesh.Vertices.Count, mesh.InputToVertex, null, snapTolerance, decimalPlaces, cancellationToken);
            var input = new ConstrainedMesh2Input { Points = mesh.Vertices.ToList() };
            var areaMap = areas == null ? null : new TriangleAreaMap(mesh, areas);
            return ComputeCore(input, areaMap, snapTolerance, decimalPlaces, cancellationToken);
        }

        /// <summary>
        /// Refines an existing constrained triangulation further (spec I8, O17), preserving its domain (outer boundaries, holes,
        /// islands), region labels, subsegment markers, locks, heights, input vertex mapping, and original constraint geometry (spec O12)
        /// while enforcing this instance's quality bounds and optional per-triangle maximum areas. Does not modify <paramref name="mesh"/> (spec I9).
        /// </summary>
        /// <param name="mesh">The constrained triangulation to refine.</param>
        /// <param name="triangleMaxAreas">Optional per-triangle maximum area (length equal to <see cref="ConstrainedMesh2.TriangleCount"/>;
        /// null entries leave that triangle without a per-triangle limit). Combined with <see cref="MaxArea"/> by taking the stricter bound.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is null.</exception>
        /// <exception cref="ArgumentException">An option is invalid, or <paramref name="triangleMaxAreas"/> has the wrong length or a non-positive/non-finite entry.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><see cref="OutputDecimalPlaces"/> is outside <c>[0, 15]</c>, or <see cref="SmoothingPasses"/> or <see cref="CoarseningRounds"/> is negative.</exception>
        public ConstrainedTriangulation2Result Refine(ConstrainedMesh2 mesh, IReadOnlyList<double?> triangleMaxAreas = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            ValidateOptions(out double snapTolerance, out int decimalPlaces);
            var areas = ValidateTriangleAreas(triangleMaxAreas, mesh.TriangleCount);
            cancellationToken.ThrowIfCancellationRequested();
            if (mesh.TriangleCount == 0)
                return RefineEmptyMesh(mesh.Vertices, mesh.InputCount, mesh.InputToVertex, mesh.Heights, snapTolerance, decimalPlaces, cancellationToken);

            bool hasTriangleAreas = areas != null;
            bool willRefine = MinAngle > 0 || HasMaxAngle || MaxArea != null || SizeFunction != null || Conforming || hasTriangleAreas;
            bool useSavedSources = snapTolerance == 0 && mesh.SavedSources != null && mesh.SubsegmentSourceIds != null
                && mesh.SubsegmentSourceIds.Length == mesh.Subsegments.Count;

            var segments = new List<Mesh2Segment>(mesh.Subsegments.Count);
            var segSourceIds = useSavedSources ? new List<int[]>(mesh.Subsegments.Count) : null;
            var edgeSet = new HashSet<long>(PairKeys.Comparer);
            static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

            for (int i = 0; i < mesh.Subsegments.Count; ++i) {
                var s = mesh.Subsegments[i];
                edgeSet.Add(EdgeKey(s.A, s.B));
                if (useSavedSources) {
                    segments.Add(new Mesh2Segment(s.A, s.B, s.Marker, s.Locked));
                    segSourceIds.Add(mesh.SubsegmentSourceIds[i]);
                } else if (s.Markers != null && s.Markers.Length > 0) {
                    for (int m = 0; m < s.Markers.Length; ++m)
                        segments.Add(new Mesh2Segment(s.A, s.B, s.Markers[m], s.Locked));
                } else {
                    segments.Add(new Mesh2Segment(s.A, s.B, s.Marker, s.Locked));
                }
            }

            // Preserve any interior region-label transition edges not already in Subsegments (defensive)
            for (int t = 0; t < mesh.TriangleCount; ++t) {
                var tri = mesh.Triangles[t];
                var nbs = mesh.Neighbours[t];
                int label = mesh.TriangleLabels[t];
                for (int k = 0; k < 3; ++k) {
                    int nb = nbs[k];
                    if (nb > t && mesh.TriangleLabels[nb] != label) {
                        int u = tri[(k + 1) % 3], v = tri[(k + 2) % 3];
                        if (edgeSet.Add(EdgeKey(u, v))) {
                            segments.Add(new Mesh2Segment(u, v));
                            segSourceIds?.Add(null);
                        }
                    }
                }
            }

            // Constrain domain boundary edges not already in Subsegments (e.g. convex hull edges of a point-set mesh) when refining or snapping
            int hullFrom = segments.Count;
            if (willRefine || snapTolerance > 0) {
                for (int t = 0; t < mesh.TriangleCount; ++t) {
                    var tri = mesh.Triangles[t];
                    var nbs = mesh.Neighbours[t];
                    for (int k = 0; k < 3; ++k) {
                        if (nbs[k] >= 0) continue;
                        int u = tri[(k + 1) % 3], v = tri[(k + 2) % 3];
                        if (edgeSet.Add(EdgeKey(u, v))) {
                            segments.Add(new Mesh2Segment(u, v));
                            segSourceIds?.Add(null);
                        }
                    }
                }
            }

            // Synthetic regions so Builder.Build maps tag > 0 back to each distinct nonzero region label
            var distinctLabels = new SortedSet<int>();
            for (int t = 0; t < mesh.TriangleCount; ++t) {
                int l = mesh.TriangleLabels[t];
                if (l != 0) distinctLabels.Add(l);
            }
            var regions = new List<Mesh2Region>(distinctLabels.Count);
            var labelToTag = new Dictionary<int, int>(distinctLabels.Count);
            foreach (int l in distinctLabels) {
                regions.Add(new Mesh2Region { Label = l });
                labelToTag.Add(l, regions.Count);
            }

            // Canonicalize D17 near-duplicate alias slots (i < InputCount with InputToVertex[i] != i) to their representative's
            // coordinates so pass 2 never splits an already-merged alias across a snap pixel boundary or resurrects it as a vertex.
            var points = new List<Vector2d>(mesh.Vertices.Count);
            for (int i = 0; i < mesh.Vertices.Count; ++i) {
                if (i < mesh.InputCount) {
                    int rep = mesh.InputToVertex[i];
                    points.Add(rep >= 0 && rep < mesh.Vertices.Count ? mesh.Vertices[rep] : mesh.Vertices[i]);
                } else {
                    points.Add(mesh.Vertices[i]);
                }
            }

            var input = new ConstrainedMesh2Input {
                Points = points,
                Segments = segments,
                Regions = regions,
                Heights = mesh.Heights?.ToList()
            };

            bool hasExtraHull = hullFrom < segments.Count;
            var result = ConstrainedDelaunayMesh2.Snapped(input, snapTolerance, cancellationToken, (snapped, snap) => {
                var builder = new ConstrainedDelaunayMesh2.Builder(snapped, ResolveCrossings, cancellationToken) {
                    OuterRingsCollapsed = snap?.OuterRingsCollapsed ?? false,
                    SnapRounded = snap != null
                };
                if (snap == null) {
                    if (useSavedSources) {
                        builder.PreloadedSources = mesh.SavedSources;
                        builder.SegmentSourceIds = segSourceIds;
                    }
                    if (mesh.ExistedBeforeRefinement != null) builder.PreloadedBeforeRefinement = mesh.ExistedBeforeRefinement;
                    if (hasExtraHull) builder.ExtraHullFrom = hullFrom;
                } else if (hasExtraHull) {
                    if (willRefine) {
                        builder.HullSegmentsFrom = snap.SegmentChainStart[hullFrom];
                        builder.HullSegmentsTo = snap.SegmentChainStart[input.Segments.Count];
                    } else {
                        builder.ExtraHullFrom = snap.SegmentChainStart[hullFrom];
                    }
                }
                int classifyHint = -1;
                builder.ClassifyTriangle = (pa, pb, pc) => {
                    if (!mesh.TryLocateCentroidMinArea(pa, pb, pc, null, ref classifyHint, out _, out int origT)) return -1;
                    int label = mesh.TriangleLabels[origT];
                    return label == 0 ? 0 : labelToTag[label];
                };
                var areaMap = areas == null ? null : new TriangleAreaMap(mesh, areas);
                var refiner = new Refiner(this, builder, snap, areaMap);
                builder.refine = refiner.Run;
                builder.IsBad = refiner.BelowAngle;
                builder.IsInputAngleExempted = refiner.InputAngleExempted;
                return builder.Run();
            }, decimalPlaces);

            if (result.Mesh == null) return result;
            var composedMap = new int[mesh.InputCount];
            for (int i = 0; i < mesh.InputCount; ++i) {
                int m = mesh.InputToVertex[i];
                composedMap[i] = m >= 0 && m < result.Mesh.InputToVertex.Count ? result.Mesh.InputToVertex[m] : -1;
            }
            var mappedMesh = result.Mesh.WithInputMapping(mesh.InputCount, composedMap, keepMetadata: snapTolerance == 0);
            return new ConstrainedTriangulation2Result(result.Status, result.FailureKind, mappedMesh, result.Diagnostics, result.ProblemCoordinate, result.FailureDetail);
        }

        ConstrainedTriangulation2Result RefineEmptyMesh(IReadOnlyList<Vector2d> vertices, int inputCount, IReadOnlyList<int> inputToVertex, IReadOnlyList<double> heights, double snapTolerance, int decimalPlaces, CancellationToken cancellationToken)
        {
            var points = new List<Vector2d>(vertices.Count);
            for (int i = 0; i < vertices.Count; ++i) {
                var p = snapTolerance > 0 && i < inputCount && inputToVertex[i] >= 0 && inputToVertex[i] < vertices.Count ? vertices[inputToVertex[i]] : vertices[i];
                points.Add(new Vector2d(p.x == 0 ? 0.0 : p.x, p.y == 0 ? 0.0 : p.y));
            }
            if (snapTolerance > 0) {
                var emptyInput = new ConstrainedMesh2Input {
                    Points = points,
                    Heights = heights?.ToList()
                };
                var snappedRes = ConstrainedDelaunayMesh2.Snapped(emptyInput, snapTolerance, cancellationToken, (snapped, snap) => {
                    var sv = new Vector2d[snapped.Points.Count];
                    for (int i = 0; i < sv.Length; ++i) {
                        var p = snapped.Points[i];
                        sv[i] = new Vector2d(p.x == 0 ? 0.0 : p.x, p.y == 0 ? 0.0 : p.y);
                    }
                    var smap = new int[sv.Length];
                    var first = new Dictionary<Vector2d, int>();
                    for (int i = 0; i < sv.Length; ++i) {
                        if (!first.TryGetValue(sv[i], out int f)) first.Add(sv[i], f = i);
                        smap[i] = f;
                    }
                    var smesh = new ConstrainedMesh2(sv, sv.Length, smap, new Index3i[0], new Index3i[0], new int[0], new Mesh2Subsegment[0],
                        snapped.Heights == null ? null : snapped.Heights.ToArray(), new int[0], new int[0], new int[0], new Vector2d[0], 0);
                    return new ConstrainedTriangulation2Result(Triangulation2Status.Empty, Triangulation2FailureKind.None, smesh, new string[0]);
                }, decimalPlaces);
                if (snappedRes.Mesh == null) return snappedRes;
                var composed = new int[inputCount];
                for (int i = 0; i < inputCount; ++i) {
                    int m = inputToVertex[i];
                    composed[i] = m >= 0 && m < snappedRes.Mesh.InputToVertex.Count ? snappedRes.Mesh.InputToVertex[m] : -1;
                }
                return new ConstrainedTriangulation2Result(snappedRes.Status, snappedRes.FailureKind,
                    snappedRes.Mesh.WithInputMapping(inputCount, composed, keepMetadata: false),
                    snappedRes.Diagnostics, snappedRes.ProblemCoordinate, snappedRes.FailureDetail);
            }
            var map = new int[inputToVertex.Count];
            for (int i = 0; i < map.Length; ++i) map[i] = inputToVertex[i];
            var empty = new ConstrainedMesh2(points.ToArray(), inputCount, map, new Index3i[0], new Index3i[0], new int[0], new Mesh2Subsegment[0],
                heights == null ? null : heights.ToArray(), new int[0], new int[0], new int[0], new Vector2d[0], 0);
            return new ConstrainedTriangulation2Result(Triangulation2Status.Empty, Triangulation2FailureKind.None, empty, new string[0]);
        }

        void ValidateOptions(out double snapTolerance, out int decimalPlaces)
        {
            if (double.IsNaN(MinAngle) || MinAngle < 0 || MinAngle >= 60) throw new ArgumentException("MinAngle must be at least 0 and below 60 degrees (decision D12)");
            if (MaxAngle != null && (double.IsNaN(MaxAngle.Value) || MaxAngle.Value <= 60 || MaxAngle.Value > 180)) throw new ArgumentException("MaxAngle must be above 60 and at most 180 degrees, or null (spec Q3)");
            if (MaxArea != null && !(MaxArea.Value > 0) || MaxArea != null && double.IsInfinity(MaxArea.Value)) throw new ArgumentException("MaxArea must be positive and finite");
            if (SteinerLimit != null && SteinerLimit.Value < 0) throw new ArgumentException("SteinerLimit must not be negative");
            if (WedgeTolerance != 0 && (double.IsNaN(WedgeTolerance) || !(WedgeTolerance > 0) || double.IsInfinity(WedgeTolerance)))
                throw new ArgumentException("WedgeTolerance must be zero or positive and finite (spec O13)");
            ConstrainedDelaunayMesh2.ResolveSnapGrid(SnapTolerance, OutputDecimalPlaces, out snapTolerance, out decimalPlaces);
            if (snapTolerance != 0 && (!(snapTolerance > 0) || double.IsInfinity(snapTolerance))) throw new ArgumentException("SnapTolerance must be zero or positive and finite (spec O11)");
            if (SmoothingPasses < 0) throw new ArgumentOutOfRangeException(nameof(SmoothingPasses), "SmoothingPasses must not be negative (spec O15)");
            if (CoarseningRounds < 0) throw new ArgumentOutOfRangeException(nameof(CoarseningRounds), "CoarseningRounds must not be negative");
        }

        static double?[] ValidateTriangleAreas(IReadOnlyList<double?> triangleMaxAreas, int triangleCount)
        {
            if (triangleMaxAreas == null) return null;
            if (triangleMaxAreas.Count != triangleCount)
                throw new ArgumentException("triangleMaxAreas must have one entry per triangle (" + triangleCount + " expected, got " + triangleMaxAreas.Count + ")", nameof(triangleMaxAreas));
            var copy = new double?[triangleCount];
            bool any = false;
            for (int i = 0; i < triangleCount; ++i) {
                var a = triangleMaxAreas[i];
                if (a != null) {
                    if (!(a.Value > 0) || double.IsInfinity(a.Value))
                        throw new ArgumentException("triangleMaxAreas[" + i + "] must be positive and finite", nameof(triangleMaxAreas));
                    copy[i] = a;
                    any = true;
                }
            }
            return any ? copy : null;
        }

        ConstrainedTriangulation2Result ComputeCore(ConstrainedMesh2Input input, TriangleAreaMap triangleAreas, double snapTolerance, int decimalPlaces, CancellationToken cancellationToken)
        {
            // On the grid, a hull domain's hull edges are snap-rounded with the segments (owner decision 2026-11-02, option C of
            // MESHING2D_HULL_GRID.md): appended as segments, their chains through hot pixels become the hull sources, so refinement
            // splits them in the envelopes of the true hull edges, as it splits segments
            int hullFrom = -1;
            if (snapTolerance > 0 && Refines(input, triangleAreas != null) && !(input.Rings ?? new List<Mesh2Ring>()).Any(r => r != null && !r.Hole)) {
                // (the input checked first, as Snapped does, so that a bad input gets its own message, not one of the hull; review)
                new ConstrainedDelaunayMesh2.Builder(input, true, cancellationToken).Validate();
                var hull = ExactHull(input.Points);
                if (hull.Count >= 3) {
                    var segments = new List<Mesh2Segment>(input.Segments ?? new List<Mesh2Segment>());
                    hullFrom = segments.Count;
                    for (int i = 0; i < hull.Count; ++i) segments.Add(new Mesh2Segment(hull[i], hull[(i + 1) % hull.Count]));
                    input = new ConstrainedMesh2Input { Points = input.Points, Segments = segments, Rings = input.Rings, HoleSeeds = input.HoleSeeds,
                        Regions = input.Regions, Heights = input.Heights };
                }
            }
            return ConstrainedDelaunayMesh2.Snapped(input, snapTolerance, cancellationToken, (snapped, snap) => {
                var builder = new ConstrainedDelaunayMesh2.Builder(snapped, ResolveCrossings, cancellationToken) { OuterRingsCollapsed = snap?.OuterRingsCollapsed ?? false, SnapRounded = snap != null };
                if (hullFrom >= 0) { builder.HullSegmentsFrom = snap.SegmentChainStart[hullFrom]; builder.HullSegmentsTo = snap.SegmentChainStart[input.Segments.Count]; }
                var refiner = new Refiner(this, builder, snap, triangleAreas);
                builder.refine = refiner.Run;
                builder.IsBad = refiner.BelowAngle;
                builder.IsInputAngleExempted = refiner.InputAngleExempted;
                return builder.Run();
            }, decimalPlaces);
        }

        /// <summary> Per-triangle area lookup on an existing mesh, using hinted exact point location at the exact rational centroid. </summary>
        internal sealed class TriangleAreaMap
        {
            readonly TriangulationMesh2 triMesh;
            readonly ConstrainedMesh2 conMesh;
            readonly double?[] areas;
            int hint = -1;

            internal TriangleAreaMap(TriangulationMesh2 mesh, double?[] areas) { triMesh = mesh; this.areas = areas; }
            internal TriangleAreaMap(ConstrainedMesh2 mesh, double?[] areas) { conMesh = mesh; this.areas = areas; }

            internal double? At(Vector2d a, Vector2d b, Vector2d c)
            {
                if (triMesh != null) return triMesh.TryLocateCentroidMinArea(a, b, c, areas, ref hint, out var area) ? area : null;
                return conMesh.TryLocateCentroidMinArea(a, b, c, areas, ref hint, out var cArea, out _) ? cArea : null;
            }
        }

        /// <summary> refinement runs: an angle, an area, a size, a region area, per-triangle areas, or conforming (as Refiner.Run decides) </summary>
        bool Refines(ConstrainedMesh2Input input, bool hasTriangleAreas = false)
        {
            if (MinAngle > 0 || HasMaxAngle || MaxArea != null || SizeFunction != null || Conforming || hasTriangleAreas) return true;
            foreach (var r in input.Regions ?? new List<Mesh2Region>()) if (r != null && r.MaxArea != null) return true;
            return false;
        }

        /// <summary> the corners of the convex hull of the points, counter-clockwise, collinear points left out (exact) </summary>
        static List<int> ExactHull(IList<Vector2d> points)
        {
            var order = Enumerable.Range(0, points.Count).Where(i => !double.IsNaN(points[i].x) && !double.IsNaN(points[i].y))
                .OrderBy(i => points[i].x).ThenBy(i => points[i].y).ToList();
            var unique = new List<int>();
            foreach (int i in order) if (unique.Count == 0 || points[unique[unique.Count - 1]] != points[i]) unique.Add(i);
            if (unique.Count < 3) return unique;
            var hull = new List<int>();
            for (int pass = 0; pass < 2; ++pass) {
                int start = hull.Count;
                for (int j = 0; j < unique.Count; ++j) {
                    int i = pass == 0 ? unique[j] : unique[unique.Count - 1 - j];
                    while (hull.Count >= start + 2 && ExactPredicates.Orient2d(points[hull[hull.Count - 2]], points[hull[hull.Count - 1]], points[i]) <= 0)
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(i);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull;
        }

        internal sealed class Refiner
        {
            readonly QualityMesh2 options;
            readonly ConstrainedDelaunayMesh2.Builder b;
            DelaunayKernel2 k;
            readonly double sin2Min;
            /// <summary> tan(theta) of the angle bound theta (0 without an angle bound): minimum area over a locked edge of length L is (L^2 / 4) * tan(theta) </summary>
            readonly double tanMin;
            /// <summary> encroachment by the diametral lens instead of the circle (Shewchuk 2002, section 6.4) </summary>
            readonly bool lenses;
            /// <summary> cot(theta / 2) of the angle bound theta: an off-centre lies |pq| cot(theta / 2) / 2 from the midpoint of pq </summary>
            readonly double halfCot;
            /// <summary> bad triangles are split at off-centres (Ungor 2004) instead of circumcentres </summary>
            readonly bool offCentres;

            /// <summary>
            /// benchmarks only (per thread): when set, refinement adds what it inserts and refuses here, by cause: 0 subsegments split as
            /// encroached, 1 subsegments split because a triangle's point lies behind them, 2 because the point encroaches them, 3
            /// circumcentres, 4 off-centres, 5 grid-blocked triangles, 6 subsegments with no split point on the grid (5 and 6 of the last sweep
            /// only, the others summed over all), 7 points chosen among candidates other than the default (<see cref="BestCandidate"/>; an array
            /// of 7 leaves them uncounted)
            /// </summary>
            [ThreadStatic] internal static long[] CountsForBenchmarks;
            int splitCause;

            /// <summary> benchmarks only: off-centres on or off (null: the default, on) </summary>
            [ThreadStatic] internal static bool? OffCentresForBenchmarks;
            /// <summary> tests only: the rule that keeps chains from coinciding (<see cref="ValidGridSplit"/>) on or off (null: the
            /// default, on); off gives the refinement of before the fix, whose outputs the oracle's tests of rule (ii') need </summary>
            [ThreadStatic] internal static bool? KeepChainsApartForTests;
            readonly bool keepChainsApart;
            /// <summary> tests and benchmarks only (per thread): the rule that keeps a split from routing a chain through another chain's vertex of
            /// refinement (a pinch) on or off (null: the default, on) </summary>
            [ThreadStatic] internal static bool? KeepPinchFreeForTests;
            readonly bool keepPinchFree;
            /// <summary> tests only (per thread): a bad triangle is queued again instead of split, a livelock that does work without progress,
            /// which the defect cap of the refinement loop must stop (#638) </summary>
            [ThreadStatic] internal static bool StallForTests;
            readonly Queue<long> segments = new Queue<long>();
            readonly TriangleQueue triangles;
            /// <summary> benchmarks and tests only (per thread): bad triangles split worst first (smallest angle first) or in the order queued
            /// (null: the default, worst first with an angle bound) </summary>
            [ThreadStatic] internal static bool? WorstFirstForBenchmarks;
            /// <summary> benchmarks and tests only (per thread): the split point of a triangle bad by its angle chosen among candidates on the
            /// bisector of its shortest edge (<see cref="BestCandidate"/>) or always the off-centre or circumcentre (null: the default, chosen) </summary>
            [ThreadStatic] internal static bool? BestCandidateForBenchmarks;
            readonly bool bestCandidate;
            /// <summary> benchmarks and tests only (per thread): the choice's candidates in the petal of the shortest edge
            /// (<see cref="PetalCandidates"/>) or step 1's on its bisector (null: the default, the petal) </summary>
            [ThreadStatic] internal static bool? PetalForBenchmarks;
            readonly bool petal;
            /// <summary> tests only (per thread): called for every choice of <see cref="BestCandidate"/> where the default point counts, with
            /// its insertion radius, the winner's (both squared, scaled), whether the winner is not the default point (only then it is
            /// used), and the winner </summary>
            [ThreadStatic] internal static Action<double, double, bool, Vector2d> PickedForTests;
            /// <summary> tests only (per thread): every angle test the choice reuses is checked against a fresh one (throws) </summary>
            [ThreadStatic] internal static bool CheckScoresForTests;
            /// <summary> tests only (per thread): the bound in <see cref="Score"/> off (every candidate's fan evaluated), to show that it
            /// leaves the choice unchanged </summary>
            [ThreadStatic] internal static bool ScoreBoundOffForTests;

            /// <summary>
            /// The queue of triangles to look at. Worst first: a binary heap keyed by the triangle's sin^2 of its smallest angle when queued
            /// (<see cref="MinSin2"/>, scale-free), ties in the order queued, so the order is deterministic; only triangles below the angle bound, the others follow in the order queued. Splitting the worst triangle
            /// first lets its new vertex remove the slightly bad triangles around it before they are split for themselves, which gives fewer
            /// triangles (measured: MESHING2D_GRADING.md; the ordering is a known heuristic, see MESHING2D_PROVENANCE.md). An entry may
            /// be stale (its slot refilled or freed); the main loop judges the triangle as it is when taken out.
            /// </summary>
            internal sealed class TriangleQueue
            {
                readonly Refiner r;
                readonly bool worstFirst;
                readonly Queue<int> fifo = new Queue<int>();
                readonly List<(double key, long seq, int t)> heap = new List<(double key, long seq, int t)>();
                long seq;

                internal TriangleQueue(Refiner r, bool worstFirst) { this.r = r; this.worstFirst = worstFirst; }

                internal int Count => heap.Count + fifo.Count;

                static bool Less((double key, long seq, int t) a, (double key, long seq, int t) b) => a.key < b.key || (a.key == b.key && a.seq < b.seq);

                internal void Enqueue(int t)
                {
                    if (!worstFirst) { fifo.Enqueue(t); return; }
                    // (a slot that is no real triangle now goes to the FIFO; the main loop drops it)
                    if (t >= r.k.TriangleSlots || r.k.IsGhost(t)) { fifo.Enqueue(t); return; }
                    double key = r.MinSin2(t);
                    // (a needle whose squared edges underflow even in the scaled frame gives 0/0: the worst, and a NaN would break the order)
                    if (double.IsNaN(key)) key = 0;
                    // only triangles below the angle bound are ordered; the others (bad by size, or not bad: most of those queued) wait in
                    // the FIFO behind them, in the order queued as before (a heap of every triangle queued cost a quarter of the time)
                    if (key >= r.sin2Min) { fifo.Enqueue(t); return; }
                    var item = (key, seq++, t);
                    heap.Add(item);
                    int i = heap.Count - 1;
                    while (i > 0) {
                        int parent = (i - 1) / 2;
                        if (!Less(item, heap[parent])) break;
                        heap[i] = heap[parent]; i = parent;
                    }
                    heap[i] = item;
                }

                internal int Dequeue()
                {
                    if (!worstFirst || heap.Count == 0) return fifo.Dequeue();
                    var top = heap[0];
                    var last = heap[heap.Count - 1];
                    heap.RemoveAt(heap.Count - 1);
                    int n = heap.Count, i = 0;
                    if (n > 0) {
                        while (true) {
                            int c = 2 * i + 1;
                            if (c >= n) break;
                            if (c + 1 < n && Less(heap[c + 1], heap[c])) ++c;
                            if (!Less(heap[c], last)) break;
                            heap[i] = heap[c]; i = c;
                        }
                        heap[i] = last;
                    }
                    return top.t;
                }
            }
            readonly HashSet<long> unsplittable = new HashSet<long>(PairKeys.Comparer);
            readonly HashSet<long> exempt = new HashSet<long>();
            long limit, inserted, splits;
            /// <summary> vertices below this id existed before refinement: input points and crossings, the apexes of input angles </summary>
            int firstSteiner;

            /// <summary> with a snap tolerance: the snapped input's grid, on which every vertex refinement adds must lie (owner decision
            /// 2026-11-01, MESHING2D_SNAP.md section 3g); null otherwise </summary>
            readonly SnapRounding2 snap;
            readonly SnapGrid grid;
            readonly TriangleAreaMap triangleAreas;
            /// <summary> triangles whose rounded circumcentre was refused (its pixel holds a vertex or is crossed by a constraint) </summary>
            internal long GridBlocked;
            /// <summary> subsegments with no valid split point on the grid </summary>
            internal long GridUnsplittable;

            internal Refiner(QualityMesh2 options, ConstrainedDelaunayMesh2.Builder builder, SnapRounding2 snap = null, TriangleAreaMap triangleAreas = null)
            {
                this.options = options; b = builder; this.snap = snap; grid = snap?.Grid; this.triangleAreas = triangleAreas;
                double s = Math.Sin(options.MinAngle * Math.PI / 180);
                sin2Min = s * s;
                hasMax = options.MaxAngle.HasValue && options.MaxAngle.Value < 180;
                if (hasMax) {
                    maxRefine = MaxAngleBound.ForRefine(options.MaxAngle.Value); maxReport = MaxAngleBound.ForReport(options.MaxAngle.Value);
                    areaFloor4 = 4 * JointAreaFloor(options.MinAngle, options.MaxAngle.Value);
                }
                tanMin = sin2Min > 0 ? Math.Sqrt(sin2Min / (1 - sin2Min)) : 0;
                halfCot = HalfCot(sin2Min);
                offCentres = OffCentresForBenchmarks ?? true;
                keepChainsApart = KeepChainsApartForTests ?? true;
                keepPinchFree = KeepPinchFreeForTests ?? keepChainsApart;
                deleteInCircle = DeleteInCircleForBenchmarks ?? true;
                // (without an angle bound the order and the split point stay as before: size refinement takes circumcentres)
                triangles = new TriangleQueue(this, WorstFirstForBenchmarks ?? options.MinAngle > 0);
                bestCandidate = BestCandidateForBenchmarks ?? options.MinAngle > 0;
                petal = PetalForBenchmarks ?? true;
                // lenses only for constrained Delaunay and up to the bound proven for them, arcsin(sqrt 3 / 4) = 25.65 degrees, ie
                // sin^2 <= 3/16 (exact in doubles); above it the diametral circle (owner decision 2026-11-02, rule 3i)
                lenses = LensesForBenchmarks ?? (!options.Conforming && options.MinAngle > 0 && sin2Min <= 3.0 / 16);
                checkVertexSources = CheckVertexSourcesForTests;
            }
            readonly bool checkVertexSources;
            bool hasSizeBound, anyLocked;
            /// <summary> MaxAngle is set (below 180); the bound refinement splits against, and the nominal one BadTriangles reports (MaxAngleBound) </summary>
            readonly bool hasMax;
            readonly MaxAngleBound maxRefine, maxReport;
            /// <summary> 4 A_min / L^2: the joint area floor of a triangle on a locked edge of length L under both angle bounds, 0 for none (with MaxAngle only) </summary>
            readonly double areaFloor4;

            /// <summary>
            /// A_min / L^2 for a triangle on a locked edge of length L with all angles in [theta_min, theta_max] (docs/design/Q3_MAX_ANGLE.md,
            /// section 3): the base angles are at least alpha = max(theta_min, 180 - 2 theta_max) and the area grows with both of them, so the
            /// least area is that of the isosceles triangle with base angles theta_min when theta_max >= 180 - 2 theta_min, otherwise that of
            /// the triangle with base angles alpha and 180 - theta_max - alpha. 0 when alpha is 0 (no floor)
            /// </summary>
            internal static double JointAreaFloor(double minDeg, double maxDeg)
            {
                double tmin = minDeg * Math.PI / 180, tmax = maxDeg * Math.PI / 180;
                double eff = Math.Max(tmin, Math.PI - 2 * tmax);
                if (!(eff > 0)) return 0;
                if (tmax >= Math.PI - 2 * tmin) return 0.25 * CoreMath.Tan(tmin);
                return 0.5 * CoreMath.Sin(eff) * CoreMath.Sin(tmax + eff) / CoreMath.Sin(tmax);
            }

            static int Next(int e) => e % 3 == 2 ? e - 2 : e + 1;
            static long Key(int a, int c) => a < c ? ((long)a << 32) | (uint)c : ((long)c << 32) | (uint)a;

            /// <summary> vertex v lies on a hull chain: one of its constrained edges carries a hull source </summary>
            bool OnHullChain(int v)
            {
                foreach (int e in k.Star(v)) {
                    if (k.Seg[e] < 0) continue;
                    foreach (int src in k.Sources[k.Seg[e]]) if (b.sources[src].Hull) return true;
                }
                return false;
            }

            bool InDomain(int t) => k.Tag[t] >= 0 && !k.IsGhost(t);

            /// <summary> per vertex: in a triangle of the domain </summary>
            bool[] DomainVertices()
            {
                var result = new bool[k.VertexCount];
                for (int t = 0; t < k.TriangleSlots; ++t)
                    if (InDomain(t)) for (int j = 0; j < 3; ++j) result[k.V[3 * t + j]] = true;
                return result;
            }

            /// <summary>
            /// No silent deletion: a part of the domain narrower than the automatic tolerance can vanish in refinement (a sliver tail of a
            /// hull domain whose sides merged: the hull flood or the carve takes its triangles, and its input points and segments end up in
            /// no triangle; the oracle excuses a part whose twice area is at most tube times perimeter, OracleReport.VanishedPoints /
            /// VanishedSegments). Reported here: the input points in the domain before refinement and in no triangle after it, and the
            /// input segments with such an end point (a segment that only crosses a vanished part and keeps both ends is not named). The
            /// mesh is unchanged. (Off the snap grid; on it, the
            /// "snap grid:" diagnostics report collapsed and pinched parts.)
            /// </summary>
            void ReportDropped(bool[] domainBefore)
            {
                var domainAfter = DomainVertices();
                var points = new List<int>();
                for (int i = 0; i < b.n; ++i) {
                    int v = b.KV(i);
                    if (v < domainBefore.Length && domainBefore[v] && !domainAfter[v]) points.Add(i);
                }
                var droppedPoint = new HashSet<int>(points);
                var segments = new List<int>();
                var input = b.input.Segments ?? new List<Mesh2Segment>();
                for (int si = 0; si < input.Count; ++si) {
                    if (droppedPoint.Contains(input[si].A) || droppedPoint.Contains(input[si].B))
                        segments.Add(si);
                }
                if (points.Count == 0 && segments.Count == 0) return;
                b.DroppedInputPoints = points.ToArray();
                b.DroppedInputSegments = segments.ToArray();
                string List(List<int> ids) => ids.Count <= 20 ? string.Join(", ", ids) : string.Join(", ", ids.Take(20)) + ", ...";
                b.diagnostics.Add(points.Count + " input points are in no triangle (and " + segments.Count + " input segments end at one): their part of the domain is "
                    + "narrower than the automatic tolerance and vanished in refinement (points " + List(points) + "; segments " + List(segments) + ")");
            }

            /// <summary>
            /// the input segments (no ring, no hull source) with a constrained edge that has no domain triangle on either side and lies on
            /// the domain's boundary (the edge also carries a ring or hull source): a part that collapsed onto its boundary. A free
            /// segment outside the domain shares no edge with the boundary along that piece and does not count.
            /// </summary>
            HashSet<int> SegmentsWithoutArea()
            {
                var result = new HashSet<int>();
                int domainRings = b.outerRings + b.holeRings;
                for (int e = 0; e < 3 * k.TriangleSlots; ++e) {
                    int f = k.H[e];
                    if (f < e || k.Seg[e] < 0 || InDomain(e / 3) || InDomain(f / 3)) continue;
                    var srcs = k.Sources[k.Seg[e]];
                    if (!srcs.Any(src => b.sources[src].Hull || b.sources[src].Ring >= 0 && b.sources[src].Ring < domainRings)) continue;
                    foreach (int src in srcs) if (b.sources[src].Ring < 0 && !b.sources[src].Hull) result.Add(src);
                }
                return result;
            }

            /// <summary> test hook: constraints lifted and vertices deleted by carves, summed over runs on this thread </summary>
            [ThreadStatic] internal static long LiftedForTests, CarvedForTests;

            /// <summary>
            /// Removes what lies outside the domain before refinement (spec Q7: a hole removes everything inside its ring; O2: the
            /// output's triangles are judged against the output's vertices, owner 2026-11-03). A constraint with the outside on both
            /// sides is lifted if it is a piece of free segments (rings stay), and the triangulation made constrained Delaunay again across
            /// it; then every made vertex (a crossing, a hot pixel centre that snap rounding added) whose triangles all lie outside is
            /// deleted. Input points stay. Left in place, such content
            /// was split by the conforming queue, encroached on the domain's segments and blocked split points on the grid (T15),
            /// though nothing of it reaches the output.
            /// </summary>
            void CarveOutside()
            {
                var lifted = new List<long>();
                for (int e = 0; e < 3 * k.TriangleSlots; ++e) {
                    int f = k.H[e];
                    if (f < e || k.Seg[e] < 0) continue;
                    int t = e / 3, u = f / 3;
                    if (k.IsGhost(t) || k.IsGhost(u) || k.Tag[t] >= 0 || k.Tag[u] >= 0) continue;
                    // only pieces of free segments: a ring's edges stay, also where both sides are outside (a hole reaching beyond the
                    // outer ring, D5), so that ring parity (InsideFromScratch, the tag check) still sees every ring
                    if (k.Sources[k.Seg[e]].Any(src => b.sources[src].Ring >= 0)) continue;
                    k.Unconstrain(e);
                    lifted.Add(Key(k.V[e], k.V[Next(e)]));
                }
                if (lifted.Count == 0) return;
                LiftedForTests += lifted.Count;
                k.RestoreDelaunay(lifted);
                // made vertices: those of the constrained phase, and on the grid the hot pixel centres snap rounding appended (input
                // points stay); DeleteVertex refuses a vertex on a constraint, on the hull, or with a triangle inside the domain
                int firstMadeInput = snap?.InputCount ?? int.MaxValue;
                for (int v = firstMadeInput == int.MaxValue ? k.N + 1 : 0; v < k.VertexCount; ++v)
                    if (v != k.Infinite && OutsideOnly(v) && k.DeleteVertex(v, firstMadeInput)) ++CarvedForTests;
            }

            bool OutsideOnly(int v)
            {
                bool any = false;
                foreach (int e in k.Star(v)) {
                    int t = e / 3;
                    if (k.IsGhost(t) || k.Tag[t] >= 0) return false;
                    any = true;
                }
                return any;
            }

            internal ConstrainedTriangulation2Result Run(ConstrainedDelaunayMesh2.Builder builder)
            {
                CoarseningRoundsRunForTests = 0;
                k = b.k;
                anyLocked = false;
                for (int si = 0; si < b.sources.Count; ++si) if (b.sources[si].Locked) { anyLocked = true; break; }
                hasSizeBound = options.MaxArea != null || options.SizeFunction != null || triangleAreas != null || HasRegionArea();
                int segmentCount = (b.input.Segments?.Count ?? 0);
                foreach (var r in b.input.Rings ?? new List<Mesh2Ring>()) segmentCount += r.Vertices.Length;
                limit = options.SteinerLimit ?? 10L * (b.n + segmentCount) + 100000;
                // (hull chains appended for refinement on the grid: refinement runs, also where the snapped input lost the region area
                // that asked for it, so that the hull is constrained and flooded as on every grid path; review)
                bool any = options.MinAngle > 0 || hasMax || hasSizeBound || options.Conforming || b.HullFromSegments;
                if (!any) return null;
                // (what is in the domain before refinement: an input point or segment that refinement leaves in no triangle is reported)
                var domainBefore = grid == null ? DomainVertices() : null;
                var hullFailure = ConstrainHull();
                if (hullFailure != null) return hullFailure;
                // (Q17: what snapping already collapsed, to tell it apart from what refinement pinches; taken before the carve, which
                // lifts such pieces when the outside lies on both sides of them)
                var collapsedBySnapping = grid != null ? SegmentsWithoutArea() : null;
                CarveOutside();
                firstSteiner = k.VertexCount;
                b.RefinementStart = firstSteiner;
                k.Dirty = new List<int>();
                QueueAll();
                // steps: dequeues, for the cancellation check; work: the dequeues that split or try to (the defect cap counts these)
                long steps = 0, work = 0;
                int sweepStart = k.VertexCount;
                while (true) {
                    if (segments.Count == 0 && triangles.Count == 0) {
                        // the second phase: relocation, then every triangle again, now also judged by the maximum angle
                        if (hasMax && !maxPhase) {
                            maxPhase = true;
                            // (the relocation judges again the triangles it changes that the first phase gave up: their exemptions
                            // are dropped there; the others stay, so a bound no triangle reaches changes nothing)
                            RelocateForMaxAngle();
                            // on the grid the switch takes the place of the re-sweep below: after a sweep that inserted vertices the
                            // refusals are dropped and the counts start again, as there
                            if (grid != null && k.VertexCount != sweepStart) {
                                unsplittable.Clear(); exempt.Clear();
                                GridBlocked = 0; GridUnsplittable = 0;
                            }
                            sweepStart = k.VertexCount;
                            QueueAll();
                            continue;
                        }
                        // On the grid a refusal is not final: a split point or circumcentre refused because a constraint crossed its pixel
                        // becomes valid when that constraint is split and its pieces bend away (found by the grid fuzz test). When the
                        // queues drain after a sweep that inserted vertices, the refusals are dropped and everything is looked at again;
                        // a sweep without insertions ends refinement, so the counts reported are those of the final sweep. Each further
                        // sweep needs an insertion in the one before, and insertions are bounded by the grid and the Steiner limit.
                        if (grid == null || k.VertexCount == sweepStart || (unsplittable.Count == 0 && exempt.Count == 0)) break;
                        sweepStart = k.VertexCount;
                        unsplittable.Clear(); exempt.Clear();
                        GridBlocked = 0; GridUnsplittable = 0;
                        QueueAll();
                    }
                    if ((++steps & 255) == 0) b.cancel.ThrowIfCancellationRequested();
                    // every vertex made since the input counts, crossings included (O7: the limit counts every Steiner point of the run)
                    // (at the limit an insertion is refused and reports the limit; the queues then drain without inserting, so the flag
                    // is set only when a bound was left unmet, not on a mesh that needs nothing; review of M3)
                    inserted = k.VertexCount - (k.N + 1);
                    // every split attempt inserts or retires its entry; a cap far above that only stops a defect, which is reported as
                    // one, not as the Steiner limit (review of M3). It counts work, not dequeues: a stale entry is retired at once, and
                    // stale entries are only made by work (Collect queues the triangles an insertion rewrote, once per flip that touched
                    // them), so they drain. Counting them hit the cap on a channel 2^-38 wide at a small Steiner limit, where splits across
                    // the channel flip the same triangles many times: a burst of 600k dequeues for 34k entries of distinct triangles (#638)
                    if (work > 64 * (limit + k.TriangleSlots) + 100000)
                        return b.Fail(Triangulation2FailureKind.RefinementLimit, null, "refinement did not settle within " + work + " split attempts (" + steps + " dequeues)");
                    if (segments.Count > 0) {
                        long key = segments.Dequeue();
                        int e = k.FindEdge((int)(key >> 32), (int)(key & 0xffffffff));
                        if (e < 0 || k.Seg[e] < 0 || !Encroached(e)) continue;
                        splitCause = 0;
                        ++work;
                        var failure = SplitSegment(e);
                        if (failure != null) return failure;
                        continue;
                    }
                    int t0 = triangles.Dequeue();
                    // (a deletion frees triangle slots: an entry past the end is stale; one whose slot was refilled is judged as it is now,
                    // and the triangle that moved out of the last slot was queued under its new slot)
                    if (t0 >= k.TriangleSlots || !InDomain(t0) || !Bad(t0)) continue;
                    ++work;
                    if (StallForTests) { triangles.Enqueue(t0); continue; }
                    var fail = SplitTriangle(t0);
                    if (fail != null) return fail;
                }
                CheckTagsNow();
                k.Dirty = null;
                // a hull tip narrower than a pixel may collapse (owner decision 2026-11-02, Q-H4): both hull chains run through one hot
                // pixel next to the corner, and the corner and the vertices of the shared chain are left in no triangle; reported, as
                // snapping reports collapsed segments
                if (b.HullFromSegments) {
                    var inDomain = new HashSet<int>();
                    for (int t = 0; t < k.TriangleSlots; ++t)
                        if (InDomain(t)) for (int j = 0; j < 3; ++j) inDomain.Add(k.V[3 * t + j]);
                    int collapsed = 0;
                    for (int v = 0; v < firstSteiner; ++v) if (v != k.Infinite && !inDomain.Contains(v) && OnHullChain(v)) ++collapsed;
                    if (collapsed > 0) b.diagnostics.Add("snap grid: " + collapsed + " vertices of the hull chains in no triangle (hull tips narrower than a pixel collapsed)");
                }
                // parts narrower than a pixel may collapse (owner decision 2026-11-02, spec Q17): input segments with a piece that has no
                // triangle on either side, those without one already after snapping and those that lost theirs in refinement (a split
                // point of one side's chain landing on the other side's, say) reported apart
                if (collapsedBySnapping != null) {
                    var collapsedAfter = SegmentsWithoutArea();
                    int pinched = collapsedAfter.Count(s => !collapsedBySnapping.Contains(s));
                    if (collapsedBySnapping.Count > 0) b.diagnostics.Add("snap grid: " + collapsedBySnapping.Count + " input segments with pieces on parts that snapping collapsed (no triangle on either side after snapping)");
                    if (pinched > 0) b.diagnostics.Add("snap grid: " + pinched + " input segments with pieces on parts that refinement pinched (a triangle on a side after snapping, none after refinement)");
                }
                if (domainBefore != null) ReportDropped(domainBefore);
                if (CountsForBenchmarks != null) { CountsForBenchmarks[5] += GridBlocked; CountsForBenchmarks[6] += GridUnsplittable; }
                if (grid != null && (GridBlocked > 0 || GridUnsplittable > 0))
                    b.diagnostics.Add("snap grid: " + GridBlocked + " triangles kept because the pixel of their circumcentre (or off-centre and then circumcentre) is taken or crossed by a constraint, "
                        + GridUnsplittable + " subsegments with no split point on the grid");
                // the result is a constrained Delaunay triangulation in any case, also when the limit stopped refinement
                var bad = k.NonDelaunayEdges();
                if (bad.Count > 0) k.RestoreDelaunay(bad);
                if (options.ReduceSteiner && options.SizeFunction == null && triangleAreas == null && !b.SteinerLimitReached) ReduceSteiner();
                if (options.CoarseningRounds > 0 && (options.SizeFunction != null || triangleAreas != null || b.SteinerLimitReached))
                    b.diagnostics.Add("coarsening skipped: CoarseningRounds is ignored " + (b.SteinerLimitReached ? "when the Steiner limit was reached" : "with a size function or per-triangle areas"));
                if (options.CoarseningRounds > 0 && options.SizeFunction == null && triangleAreas == null && !b.SteinerLimitReached) {
                    siftAborted = false;
                    // (bounded: at most CoarseningRounds rounds, each one removal pass (O(V) frontier work) and one smoothing pass)
                    // (stops when a round changes nothing, or after two idle rounds in a row: the smoothing alone keeps drifting by small
                    // steps that free nothing, measured 2026-11-30. A round is idle when it removes fewer than ceil(S / IdleRemovalRatio) of
                    // the S live Steiner vertices, at least one: the rounds stop on small relative progress (#1990: on 200 000 triangles
                    // the old rounds 10 to 30 removed 220 triangles in 18 s; the idle rule brought 100 requested rounds below 10 s).
                    // Integers only: the same rounds at every 2^k scale)
                    if ((options.CoarseningLocalSmoothing || FrontierOnlyForTests) && grid == null) {
                        coarseDirty = new byte[k.VertexCount + 16];
                        for (int v = 0; v < coarseDirty.Length; ++v) coarseDirty[v] = DirtyAll;
                        k.Dirty = new List<int>();
                    }
                    for (int round = 0, idle = 0; round < options.CoarseningRounds; ++round) {
                        CoarseningRoundsRunForTests = round + 1;
                        int removed = ReduceSteiner();
                        removed += SiftPass();
                        // (a (2,1) move whose made fan is not the checked one stops the coarsening: reported, never silent)
                        if (siftAborted) { b.diagnostics.Add("coarsening stopped: " + siftAbortReason); break; }
                        int moved = OdtSmooth();
                        idle = IdleRound(removed, LiveSteinerCount()) ? idle + 1 : 0;
                        if ((moved == 0 && removed == 0) || idle >= 2) break;
                    }
                    coarseDirty = null; k.Dirty = null;
                }
                if (options.SmoothingPasses > 0) SmoothSteiner();
                return null;
            }

            static int Prev(int e) => e % 3 == 0 ? e + 2 : e - 1;

            /// <summary> a coarsening round is idle when it removes fewer than ceil(steiner / this) live Steiner vertices (#1990) </summary>
            internal const int IdleRemovalRatio = 1000;

            /// <summary> tests only (per thread): the coarsening rounds the last run started (0 when it did not coarsen) </summary>
            [ThreadStatic] internal static int CoarseningRoundsRunForTests;

            /// <summary> removed &lt; max(1, ceil(steiner / IdleRemovalRatio)), in integers </summary>
            internal static bool IdleRound(int removed, int steiner) => removed == 0 || (long)removed * IdleRemovalRatio < steiner;

            /// <summary> the Steiner vertices still in the mesh (a deleted vertex keeps its index with an empty star) </summary>
            int LiveSteinerCount()
            {
                int n = 0;
                for (int v = firstSteiner; v < k.VertexCount; ++v) {
                    if (v == k.Infinite) continue;
                    foreach (int e in k.Star(v)) { ++n; break; }
                }
                return n;
            }

            bool LockedSeg(int segId)
            {
                if (!anyLocked) return false;
                var srcs = k.Sources[segId];
                for (int i = 0; i < srcs.Count; ++i) if (b.sources[srcs[i]].Locked) return true;
                return false;
            }

            /// <summary>
            /// The frontier of <see cref="QualityMesh2.CoarseningLocalSmoothing"/>: per vertex, one bit per pass (removal, (2,1) move,
            /// smoothing), set while the vertex's neighbourhood changed since that pass last tried it. Every decision of the three passes
            /// reads only the triangles at the vertex and those sharing an edge with them (the (2,1) move: also those of its neighbours),
            /// so a vertex whose bit is clear would be refused again: skipping it changes nothing. The smoothing bit is set only by
            /// removals and (2,1) moves, not by the smoothing's own moves: that is the local smoothing (after the first round, which tries
            /// every vertex). Null when the option is off and on the snap grid (every vertex is tried).
            /// </summary>
            byte[] coarseDirty;
            const byte DirtyReduce = 1, DirtySift = 2, DirtyOdt = 4, DirtyAll = 7;

            /// <summary> v is to be tried by the pass of <paramref name="bit"/> (clears the bit: it is tried now) </summary>
            bool TakeDirty(int v, byte bit)
            {
                if (coarseDirty == null || v >= coarseDirty.Length) return true;
                if ((coarseDirty[v] & bit) == 0) return false;
                coarseDirty[v] &= (byte)~bit;
                return true;
            }

            void MarkDirty(int v, byte bits)
            {
                if (v < 0 || v == k.Infinite) return;
                if (v >= coarseDirty.Length) {
                    int old = coarseDirty.Length;
                    Array.Resize(ref coarseDirty, Math.Max(v + 1, 2 * old));
                    for (int i = old; i < coarseDirty.Length; ++i) coarseDirty[i] = DirtyAll;
                }
                coarseDirty[v] |= bits;
            }

            /// <summary>
            /// Marks the neighbourhood of every triangle slot the kernel wrote since the last call (k.Dirty) and of the star of
            /// <paramref name="moved"/> (a vertex the smoothing moved, or -1): the vertices of those triangles and of the triangles sharing
            /// an edge with them, and their neighbours for the (2,1) move (a pair is tried from its smaller vertex). A smoothing move marks
            /// the removal and the (2,1) move only
            /// </summary>
            void FlushChanges(int moved)
            {
                if (coarseDirty == null) return;
                var touched = coarseTouched; touched.Clear();
                void Around(int t)
                {
                    if (t < 0 || t >= k.TriangleSlots) return;
                    for (int j = 0; j < 3; ++j) {
                        int e = 3 * t + j;
                        touched.Add(k.V[e]);
                        int f = k.H[e];
                        if (f >= 0) touched.Add(k.V[Prev(f)]);
                    }
                }
                foreach (int t in k.Dirty) Around(t);
                k.Dirty.Clear();
                if (moved >= 0) foreach (int e in k.Star(moved)) Around(e / 3);
                byte bits = moved >= 0 && !FrontierOnlyForTests ? (byte)(DirtyReduce | DirtySift) : DirtyAll;
                for (int i = 0; i < touched.Count; ++i) {
                    int v = touched[i];
                    if (v < 0 || v == k.Infinite || v >= k.VertexCount) continue;
                    MarkDirty(v, bits);
                    foreach (int e in k.Star(v)) MarkDirty(k.V[Next(e)], DirtySift);
                }
            }

            readonly List<int> coarseTouched = new List<int>(64);

            /// <summary> tests only (per thread): the frontier with the global smoothing (a smoothing move marks every pass); the result
            /// must be the default's bit for bit </summary>
            [ThreadStatic] internal static bool FrontierOnlyForTests;
            /// <summary> tests only (per thread): the vertices the three passes tried, summed over the runs (also those of
            /// <see cref="QualityMesh2.ReduceSteiner"/> outside the coarsening) </summary>
            [ThreadStatic] internal static long CoarseningTriesForTests;

            /// <summary>
            /// Post-refinement Steiner-point reduction (spec O14): deterministically removes redundant free interior
            /// Steiner vertices when the exact Delaunay retriangulation of their star polygon satisfies every active
            /// minimum-angle, area, non-encroachment, and Delaunay constraint. Disabled when SizeFunction is set.
            /// Uses a deterministic dirty-neighbor frontier after the first pass so total work stays O(V).
            /// </summary>
            int ReduceSteiner()
            {
                const int maxStarDegree = 64;
                int vc = k.VertexCount;
                if (firstSteiner >= vc) return 0;

                var frontier = new List<int>(vc - firstSteiner);
                for (int v = firstSteiner; v < vc; ++v)
                    if (v != k.Infinite) frontier.Add(v);
                var nextFrontier = new List<int>(64);
                var inNext = new bool[vc];
                var neighbors = new List<int>(32);

                int checkedCount = 0, removed = 0;
                while (frontier.Count > 0) {
                    nextFrontier.Clear();
                    for (int fi = 0; fi < frontier.Count; ++fi) {
                        if ((++checkedCount & 255) == 0) b.cancel.ThrowIfCancellationRequested();
                        int v = frontier[fi];
                        // (with the local smoothing, only the vertices whose neighbourhood changed since their last try, read when they are
                        // reached: a removal before them in this sweep marks them, so the neighbours a removal collects for the next sweep
                        // are marked too, unless a try after the removal cleared the mark with nothing changed since)
                        if (!TakeDirty(v, DirtyReduce)) continue;
                        ++CoarseningTriesForTests;
                        neighbors.Clear();

                        bool deleted = k.DeleteVertexIf(v, (tV, tH, outer, outerSeg, m, tag) => {
                            if (tag < 0) return false;
                            double? regionMaxArea = options.MaxArea;
                            if (tag > 0) {
                                var ra = b.input.Regions[tag - 1].MaxArea;
                                if (ra != null) regionMaxArea = regionMaxArea == null ? ra : Math.Min(regionMaxArea.Value, ra.Value);
                            }
                            for (int i = 0; i < m; ++i) {
                                int a = tV[3 * i], c = tV[3 * i + 1], d = tV[3 * i + 2];
                                var pa = k.Point(a); var pc = k.Point(c); var pd = k.Point(d);
                                if (!NewTriangleWithinBounds(pa, pc, pd, regionMaxArea, out _)) return false;

                                for (int j = 0; j < 3; ++j) {
                                    int lh = tH[3 * i + j];
                                    if (lh >= 0) continue;
                                    int bi = -lh - 1;
                                    int twin = outer[bi];
                                    int nt = twin / 3;
                                    int segId = outerSeg[bi];
                                    int u = tV[3 * i + j];
                                    int w = tV[3 * i + (j + 1) % 3];
                                    int apex = tV[3 * i + (j + 2) % 3];
                                    var pu = k.Point(u); var pw = k.Point(w); var pApex = k.Point(apex);
                                    if (segId < 0) {
                                        if (!k.IsGhost(nt)) {
                                            int opp = k.V[Prev(twin)];
                                            if (ExactPredicates.InCircle(pu, pw, pApex, k.Point(opp)) > 0) return false;
                                        }
                                    } else {
                                        if (!LockedSeg(segId) && EncroachesOn(pu, pw, pApex)) return false;
                                        if (options.Conforming && !k.IsGhost(nt)) {
                                            int opp = k.V[Prev(twin)];
                                            if (ExactPredicates.InCircle(pu, pw, pApex, k.Point(opp)) > 0) return false;
                                        }
                                    }
                                }
                            }

                            // Collect boundary ring and immediate opposite vertices whose local neighborhood changed
                            for (int bi = 0; bi < outer.Length; ++bi) {
                                int twin = outer[bi];
                                int nt = twin / 3;
                                int rv = k.V[twin];
                                if (rv >= firstSteiner && rv != k.Infinite) neighbors.Add(rv);
                                if (!k.IsGhost(nt)) {
                                    int opp = k.V[Prev(twin)];
                                    if (opp >= firstSteiner && opp != k.Infinite) neighbors.Add(opp);
                                }
                            }
                            return true;
                        }, maxStarDegree);

                        if (deleted) {
                            FlushChanges(-1);
                            ++removed;
                            for (int ni = 0; ni < neighbors.Count; ++ni) {
                                int u = neighbors[ni];
                                if (!inNext[u]) {
                                    inNext[u] = true;
                                    nextFrontier.Add(u);
                                }
                            }
                        }
                    }
                    if (nextFrontier.Count == 0) break;
                    nextFrontier.Sort();
                    for (int i = 0; i < nextFrontier.Count; ++i) inNext[nextFrontier[i]] = false;
                    var tmp = frontier; frontier = nextFrontier; nextFrontier = tmp;
                }
                return removed;
            }

            /// <summary>
            /// Post-refinement Steiner-point smoothing (spec O15, F-64/c): moves free interior Steiner vertices
            /// in deterministic index order using offset coordinates (exact precision at 2^20 and UTM offsets)
            /// and accepts a move only when it strictly improves the star's minimum angle while preserving exact
            /// orientation, Delaunay/conforming invariants, area/size bounds, and snap-grid rules.
            /// </summary>
            void SmoothSteiner()
            {
                const double halfSqrt3 = 0.8660254037844386;
                var star = new List<int>(16);
                var targetDx = new double[3];
                var targetDy = new double[3];
                double[] alphas = { 1.0, 0.5, 0.25 };
                int checkedCount = 0;

                for (int pass = 0; pass < options.SmoothingPasses; ++pass) {
                    b.cancel.ThrowIfCancellationRequested();
                    int moved = 0;
                    for (int v = firstSteiner; v < k.VertexCount; ++v) {
                        if ((++checkedCount & 255) == 0) b.cancel.ThrowIfCancellationRequested();
                        if (v == k.Infinite) continue;

                        star.Clear();
                        bool free = true;
                        foreach (int e in k.Star(v)) {
                            int t = e / 3;
                            if (k.IsGhost(t) || !InDomain(t) || k.Seg[e] >= 0 || k.Seg[Prev(e)] >= 0) {
                                free = false;
                                break;
                            }
                            star.Add(e);
                        }
                        if (!free || star.Count < 3) continue;

                        var oldPos = k.Point(v);
                        int deg = star.Count;
                        double oldMinSin2 = double.MaxValue;
                        int worstIdx = 0;
                        int oldBelow = 0;
                        double sumDx = 0, sumDy = 0;
                        double sumCcDx = 0, sumCcDy = 0;
                        int ccCount = 0;

                        for (int i = 0; i < deg; ++i) {
                            int e = star[i];
                            int t = e / 3;
                            var pu = k.Point(k.V[Next(e)]);
                            var pw = k.Point(k.V[Prev(e)]);
                            double s2 = TriMinSin2ForTriangle(t, v, oldPos);
                            if (s2 < oldMinSin2) { oldMinSin2 = s2; worstIdx = i; }
                            if (options.MinAngle > 0 && s2 < sin2Min) ++oldBelow;

                            double dux = pu.x - oldPos.x, duy = pu.y - oldPos.y;
                            double dwx = pw.x - oldPos.x, dwy = pw.y - oldPos.y;
                            sumDx += dux;
                            sumDy += duy;

                            // Scaled local circumcentre offset (overflow/underflow-free, 2^k scale invariant).
                            if (TryLocalCircumcentreOffset(dux, duy, dwx, dwy, out double ccDx, out double ccDy)) {
                                sumCcDx += ccDx;
                                sumCcDy += ccDy;
                                ++ccCount;
                            }
                        }

                        // Store target offsets directly (no +oldPos/-oldPos round-trip) for full precision at 2^20 / UTM.
                        int targetCount = 0;
                        // Target 0: Laplacian link centroid offset
                        targetDx[targetCount] = sumDx / deg;
                        targetDy[targetCount] = sumDy / deg;
                        ++targetCount;
                        // Target 1: Average circumcentre offset of incident triangles
                        if (ccCount > 0) {
                            targetDx[targetCount] = sumCcDx / ccCount;
                            targetDy[targetCount] = sumCcDy / ccCount;
                            ++targetCount;
                        }
                        // Target 2: Equilateral apex offset across the worst triangle's link edge
                        {
                            int we = star[worstIdx];
                            var pu = k.Point(k.V[Next(we)]);
                            var pw = k.Point(k.V[Prev(we)]);
                            double dux = pu.x - oldPos.x, duy = pu.y - oldPos.y;
                            double dwx = pw.x - oldPos.x, dwy = pw.y - oldPos.y;
                            double ex = dwx - dux, ey = dwy - duy;
                            targetDx[targetCount] = 0.5 * (dux + dwx) - halfSqrt3 * ey;
                            targetDy[targetCount] = 0.5 * (duy + dwy) + halfSqrt3 * ex;
                            ++targetCount;
                        }

                        double bestMinSin2 = oldMinSin2 * (1.0 + 1e-12);
                        Vector2d bestPos = oldPos;
                        bool hasBest = false;

                        for (int ti = 0; ti < targetCount; ++ti) {
                            double tdx = targetDx[ti];
                            double tdy = targetDy[ti];
                            for (int ai = 0; ai < alphas.Length; ++ai) {
                                double a = alphas[ai];
                                var cand = new Vector2d(oldPos.x + a * tdx, oldPos.y + a * tdy);
                                if (!Usable(cand)) continue;
                                if (grid != null) {
                                    if (!RoundableOnGrid(grid, cand)) continue;
                                    cand = grid.Round(cand);
                                }
                                cand = new Vector2d(cand.x == 0 ? 0.0 : cand.x, cand.y == 0 ? 0.0 : cand.y);
                                if (cand == oldPos) continue;
                                if (CanMoveSteiner(v, oldPos, cand, star, oldBelow, bestMinSin2, out double candMinSin2)) {
                                    bestMinSin2 = candMinSin2;
                                    bestPos = cand;
                                    hasBest = true;
                                }
                            }
                        }

                        if (hasBest) {
                            k.X[v] = bestPos.x;
                            k.Y[v] = bestPos.y;
                            if (grid != null) {
                                while (pixels.Count <= v) pixels.Add((long.MinValue, long.MinValue));
                                pixels[v] = (grid.Pixel(bestPos.x), grid.Pixel(bestPos.y));
                            }
                            if (b.heights != null) b.SetHeightOnReference(v);
                            ++moved;
                        }
                    }
                    if (moved == 0) break;
                }
            }

            /// <summary> at most this many passes of <see cref="RelocateForMaxAngle"/> (a work bound: each pass visits every free Steiner vertex
            /// once; the passes stop earlier when one moves nothing) </summary>
            internal const int MaxAngleRelocationPasses = 16;
            /// <summary> tests only (per thread): the passes of <see cref="RelocateForMaxAngle"/> to run, instead of the constant </summary>
            [ThreadStatic] internal static int? RelocationPassesForTests;
            /// <summary> tests only (per thread): vertices moved by <see cref="RelocateForMaxAngle"/>, summed over the runs </summary>
            [ThreadStatic] internal static int RelocatedForTests;
            /// <summary> tests only (per thread): candidate positions evaluated by <see cref="RelocateForMaxAngle"/>, summed over the runs </summary>
            [ThreadStatic] internal static long RelocationEvaluationsForTests;
            /// <summary>
            /// The relocation leaves stars of more triangles than this alone: a candidate's evaluation costs O(degree) and a star has
            /// O(degree) candidates, so the cap keeps a pass linear in the mesh (review of PR 2: a fan of 1897 triangles at a Steiner-limited
            /// run took 72 s). Refinement with an angle bound makes stars of about 6 triangles; 32 leaves room for the graded ones
            /// </summary>
            internal const int MaxRelocationDegree = 32;
            /// <summary> tests only (per thread): the degree cap to use instead of <see cref="MaxRelocationDegree"/> </summary>
            [ThreadStatic] internal static int? MaxRelocationDegreeForTests;
            readonly List<int> relocStar = new List<int>(16);
            readonly List<int> relocAbove = new List<int>(16);
            readonly List<Vector2d> relocCandidates = new List<Vector2d>(24);

            /// <summary>
            /// Between the two phases of the maximum angle (<see cref="maxPhase"/>): every free Steiner vertex (<see cref="FreeSteiner"/>:
            /// made by refinement, no constraint and no hull edge at it; input vertices and vertices on constraints never move) whose star
            /// has a triangle above the maximum angle moves, in vertex-index order, to the candidate that lowers the largest angle of its star most: the
            /// centroid of its link, the area-weighted mean of its triangles' circumcentres (the ODT point, L. Chen, J. Xu 2004; over the triangles whose circumcentre
            /// lies within 4 times the triangle's own scale (a power of two), so the flattest ones may be left out) and, for each
            /// star triangle, the apex of the equilateral triangle over its link edge, each at the steps 1, 1/2, 1/4 towards it (ties to
            /// the earlier). A move is made only if it lowers that largest angle (judged by rounded cosines: a guide, not a proof) and <see cref="CanMoveSteiner"/> accepts it (orientation,
            /// the minimum angle kept or not lowered, no triangle newly above the maximum angle, area, encroachment, Delaunay: the exact
            /// checks of every move). The moves need not settle by themselves (a neighbour's move can raise a star's angle again):
            /// the passes stop when one moves nothing, or after <see cref="MaxAngleRelocationPasses"/> (cut there, more obtuse triangles are
            /// left to the second phase: the result stays correct). The offsets are taken in a frame scaled by a power of two per star: an
            /// input scaled by 2^k moves by 2^k times the same offsets. Not on the snap grid (the moves would need rounding), not after the
            /// Steiner limit stopped the first phase, not in stars of more than <see cref="MaxRelocationDegree"/> triangles: a candidate's
            /// test costs O(degree) and a star has O(degree) candidates, so a pass costs at most a constant per vertex.
            /// The idea of moving vertices to lower the largest angle: H. Erten, A. Ungor, ISVD 2009 (paper only).
            /// </summary>
            void RelocateForMaxAngle()
            {
                // (not on the snap grid: the moves would need rounding; not after the Steiner limit stopped the first phase: its stars
                // can have thousands of triangles, and the second phase stops at once anyway)
                if (grid != null || b.SteinerLimitReached) return;
                int passes = RelocationPassesForTests ?? MaxAngleRelocationPasses;
                for (int pass = 0; pass < passes; ++pass) {
                    b.cancel.ThrowIfCancellationRequested();
                    if (RelocationPass() == 0) break;
                }
            }

            /// <summary> the smallest cosine of the corners of v's star with v at p (the cosine of its largest angle), in the frame
            /// scaled by 2^-ex around p </summary>
            double StarLargestAngleCos(Vector2d p, List<int> star, int ex)
            {
                double minCos = 1;
                for (int i = 0; i < star.Count; ++i) {
                    int e = star[i];
                    var u = ScaleB(k.Point(k.V[Next(e)]) - p, -ex); var w = ScaleB(k.Point(k.V[Prev(e)]) - p, -ex);
                    var o = Vector2d.Zero;
                    minCos = Math.Min(minCos, CornerCos(o, u, w));
                    minCos = Math.Min(minCos, CornerCos(u, w, o));
                    minCos = Math.Min(minCos, CornerCos(w, o, u));
                }
                return minCos;
            }

            static double CornerCos(Vector2d a, Vector2d b, Vector2d c)
            {
                var d1 = b - a; var d2 = c - a;
                double l = Math.Sqrt(d1.LengthSquared * d2.LengthSquared);
                return l > 0 ? d1.Dot(d2) / l : -1;
            }

            int RelocationPass()
            {
                var star = relocStar; var cands = relocCandidates;
                int moved = 0, checkedCount = 0, degreeCap = MaxRelocationDegreeForTests ?? MaxRelocationDegree;
                for (int v = firstSteiner; v < k.VertexCount; ++v) {
                    if ((++checkedCount & 255) == 0) b.cancel.ThrowIfCancellationRequested();
                    if (v == k.Infinite || !FreeSteiner(v)) continue;
                    star.Clear();
                    foreach (int e in k.Star(v)) { star.Add(e); if (star.Count > degreeCap) break; }
                    if (star.Count < 3 || star.Count > degreeCap) continue;
                    var p0 = k.Point(v);
                    int ex = int.MinValue;
                    for (int i = 0; i < star.Count; ++i) {
                        var u = k.Point(k.V[Next(star[i])]) - p0;
                        ex = Math.Max(ex, ScaleOf(u.x, u.y, 0, 0));
                    }
                    // only stars with a triangle above the maximum angle (a bound no triangle reaches changes nothing)
                    var aboveTri = relocAbove; aboveTri.Clear();
                    for (int i = 0; i < star.Count; ++i) {
                        int e = star[i];
                        if (maxRefine.AnyCornerAbove(p0, k.Point(k.V[Next(e)]), k.Point(k.V[Prev(e)]))) aboveTri.Add(i);
                    }
                    if (aboveTri.Count == 0) continue;
                    double old = StarLargestAngleCos(p0, star, ex);
                    double oldMinSin2 = double.MaxValue; int oldBelow = 0;
                    for (int i = 0; i < star.Count; ++i) {
                        double s2 = TriMinSin2ForTriangle(star[i] / 3, v, p0);
                        oldMinSin2 = Math.Min(oldMinSin2, s2);
                        if (options.MinAngle > 0 && s2 < sin2Min) ++oldBelow;
                    }
                    // the candidates as offsets from p0 in the frame scaled by 2^-ex
                    cands.Clear();
                    Vector2d cen = Vector2d.Zero, sc = Vector2d.Zero; double sa = 0;
                    for (int i = 0; i < star.Count; ++i) {
                        var u = ScaleB(k.Point(k.V[Next(star[i])]) - p0, -ex); var w = ScaleB(k.Point(k.V[Prev(star[i])]) - p0, -ex);
                        cen += u;
                        if (TryLocalCircumcentreOffset(u.x, u.y, w.x, w.y, out double cx, out double cy)) {
                            double a = Math.Abs(u.x * w.y - u.y * w.x);
                            sa += a; sc += new Vector2d(cx, cy) * a;
                        }
                    }
                    cands.Add(cen / star.Count);
                    if (sa > 0) cands.Add(sc / sa);
                    // (the apexes over every link edge: taking only those of the triangles above the bound cost 25 to 38 % more
                    // triangles on the pinned graded inputs; the degree cap bounds the work instead)
                    for (int i = 0; i < star.Count; ++i) {
                        var u = ScaleB(k.Point(k.V[Next(star[i])]) - p0, -ex); var w = ScaleB(k.Point(k.V[Prev(star[i])]) - p0, -ex);
                        var m = (u + w) * 0.5; var d = w - u; var n = new Vector2d(-d.y, d.x);
                        // (towards p0's side of uw: the apex of the equilateral triangle on that side)
                        if (n.Dot(-m) < 0) n = -n;
                        double nl = n.Length;
                        if (nl > 0) cands.Add(m + n * (0.8660254037844386 * d.Length / nl));
                    }
                    double best = old; Vector2d bestPos = p0;
                    double required = options.MinAngle > 0 ? Math.Min(oldMinSin2, sin2Min) : oldMinSin2;
                    for (int ci = 0; ci < cands.Count; ++ci)
                        for (double step = 1; step >= 0.25; step *= 0.5) {
                            var off = cands[ci] * step;
                            var c = new Vector2d(p0.x + ExactPoint3.ScaleB(off.x, ex), p0.y + ExactPoint3.ScaleB(off.y, ex));
                            if (!Usable(c) || c == p0) continue;
                            ++RelocationEvaluationsForTests;
                            double nc = StarLargestAngleCos(c, star, ex);
                            if (!(nc > best)) continue;
                            if (!CanMoveSteiner(v, p0, c, star, oldBelow, required, out _)) continue;
                            best = nc; bestPos = c;
                        }
                    if (bestPos == p0) continue;
                    k.X[v] = bestPos.x; k.Y[v] = bestPos.y;
                    if (b.heights != null) b.SetHeightOnReference(v);
                    // (the star's triangles changed shape, same vertex sets: a refusal of the first phase is no longer final)
                    for (int i = 0; i < star.Count; ++i) exempt.Remove(TriangleKey(star[i] / 3));
                    ++moved; ++RelocatedForTests;
                }
                return moved;
            }

            /// <summary>
            /// One optimal-Delaunay-triangulation smoothing pass (<see cref="QualityMesh2.CoarseningRounds"/>; L. Chen, J. Xu 2004): every
            /// free Steiner vertex, in vertex-index order, moves towards the area-weighted mean of its triangles' circumcentres, by the
            /// first of the steps 1, 1/2, 1/4 that <see cref="CanMoveSteiner"/> accepts with the star's smallest angle kept above the
            /// minimum-angle bound (or not lowered where it is already below it). The offsets are taken in a frame scaled by a power of
            /// two (the star's largest offset to unit size), so an input scaled by 2^k moves by 2^k times the same offset. Returns the
            /// number of vertices moved.
            /// </summary>
            int OdtSmooth()
            {
                var star = odtStar; star.Clear();
                var off = odtOffsets;
                int moved = 0, checkedCount = 0;
                for (int v = firstSteiner; v < k.VertexCount; ++v) {
                    if ((++checkedCount & 255) == 0) b.cancel.ThrowIfCancellationRequested();
                    if (v == k.Infinite || !TakeDirty(v, DirtyOdt)) continue;
                    ++CoarseningTriesForTests;
                    star.Clear();
                    bool free = true;
                    foreach (int e in k.Star(v)) {
                        int t = e / 3;
                        if (k.IsGhost(t) || !InDomain(t) || k.Seg[e] >= 0 || k.Seg[Prev(e)] >= 0) { free = false; break; }
                        star.Add(e);
                    }
                    if (!free || star.Count < 3) continue;
                    var oldPos = k.Point(v);
                    int deg = star.Count, ex = int.MinValue, oldBelow = 0;
                    double oldMinSin2 = double.MaxValue;
                    off.Clear();
                    for (int i = 0; i < deg; ++i) {
                        int e = star[i];
                        var pu = k.Point(k.V[Next(e)]); var pw = k.Point(k.V[Prev(e)]);
                        off.Add((pu.x - oldPos.x, pu.y - oldPos.y, pw.x - oldPos.x, pw.y - oldPos.y));
                        ex = Math.Max(ex, ScaleOf(pu.x - oldPos.x, pu.y - oldPos.y, pw.x - oldPos.x, pw.y - oldPos.y));
                        double s2 = TriMinSin2ForTriangle(e / 3, v, oldPos);
                        if (s2 < oldMinSin2) oldMinSin2 = s2;
                        if (options.MinAngle > 0 && s2 < sin2Min) ++oldBelow;
                    }
                    double sumA = 0, sumX = 0, sumY = 0;
                    bool ok = true;
                    for (int i = 0; i < deg && ok; ++i) {
                        var (ux, uy, wx, wy) = off[i];
                        ux = ExactPoint3.ScaleB(ux, -ex); uy = ExactPoint3.ScaleB(uy, -ex); wx = ExactPoint3.ScaleB(wx, -ex); wy = ExactPoint3.ScaleB(wy, -ex);
                        if (!TryLocalCircumcentreOffset(ux, uy, wx, wy, out double cx, out double cy)) { ok = false; break; }
                        double a = Math.Abs(ux * wy - uy * wx);
                        sumA += a; sumX += a * cx; sumY += a * cy;
                    }
                    if (!ok || !(sumA > 0)) continue;
                    double tx = ExactPoint3.ScaleB(sumX / sumA, ex), ty = ExactPoint3.ScaleB(sumY / sumA, ex);
                    // (the threshold of CanMoveSteiner is strict: a star above the bound stays above it, one below it gets no worse)
                    double required = options.MinAngle > 0 ? Math.Min(oldMinSin2, sin2Min) : oldMinSin2;
                    for (double step = 1; step >= 0.25; step *= 0.5) {
                        var cand = new Vector2d(oldPos.x + step * tx, oldPos.y + step * ty);
                        if (!Usable(cand)) continue;
                        if (grid != null) {
                            if (!RoundableOnGrid(grid, cand)) continue;
                            cand = grid.Round(cand);
                        }
                        cand = new Vector2d(cand.x == 0 ? 0.0 : cand.x, cand.y == 0 ? 0.0 : cand.y);
                        if (cand == oldPos) continue;
                        if (!CanMoveSteiner(v, oldPos, cand, star, oldBelow, required, out _)) continue;
                        k.X[v] = cand.x; k.Y[v] = cand.y;
                        if (grid != null) {
                            while (pixels.Count <= v) pixels.Add((long.MinValue, long.MinValue));
                            pixels[v] = (grid.Pixel(cand.x), grid.Pixel(cand.y));
                        }
                        if (b.heights != null) b.SetHeightOnReference(v);
                        FlushChanges(v);
                        ++moved;
                        break;
                    }
                }
                return moved;
            }

            /// <summary>
            /// A triangle (a, b, c) that a removal (O14) or a (2,1) move of the coarsening would create keeps every per-triangle bound:
            /// positively oriented, its smallest angle not below <see cref="QualityMesh2.MinAngle"/> (sin2: its sin^2), no corner above
            /// <see cref="QualityMesh2.MaxAngle"/>, within the area bound
            /// </summary>
            bool NewTriangleWithinBounds(Vector2d a, Vector2d b, Vector2d c, double? maxArea, out double sin2)
            {
                sin2 = 0;
                if (ExactPredicates.Orient2d(a, b, c) <= 0) return false;
                sin2 = TriMinSin2(a, b, c);
                if (options.MinAngle > 0 && sin2 < sin2Min) return false;
                if (hasMax && maxRefine.AnyCornerAbove(a, b, c)) return false;
                return maxArea == null || !ExceedsScaledArea(a, b, c, maxArea.Value);
            }

            /// <summary> the (2,1) move skips cavities with more boundary vertices than this (as the removal caps the star degree) </summary>
            const int MaxSiftDegree = 64;
            bool siftAborted;
            string siftAbortReason;

            void Abort(string reason) { siftAborted = true; siftAbortReason = reason; ++SiftMismatchForTests; }

            /// <summary> tests only (per thread): sifts whose fan was not reproduced exactly by the deletions and the insertion (expected 0) </summary>
            [ThreadStatic] internal static int SiftMismatchForTests;

            readonly HashSet<int> siftCavity = new HashSet<int>();
            readonly Dictionary<int, int> siftNext = new Dictionary<int, int>(), siftOuter = new Dictionary<int, int>();
            readonly List<int> siftRing = new List<int>(), siftNeighbours = new List<int>();
            readonly List<Vector2d> siftCandidates = new List<Vector2d>();

            /// <summary>
            /// The (2,1) move of <see cref="QualityMesh2.CoarseningRounds"/> ("Delaunay sifting": M. A. Abdelkader, S. A. Mitchell,
            /// M. S. Ebeida, <i>Steiner point reduction in planar Delaunay meshes</i>, CG:YRF 2014): two adjacent free Steiner vertices v
            /// and w are replaced by one point q of their cavity (the triangles at v or w) when the fan from q to the cavity's boundary meets
            /// every active bound: q in the kernel of the cavity (every fan triangle positively oriented), every fan triangle at least
            /// <see cref="QualityMesh2.MinAngle"/> and at most <see cref="QualityMesh2.MaxAngle"/>, within the area bound, no subsegment of
            /// the boundary encroached (unless locked), and the fan's inner edges strictly and the boundary edges locally Delaunay against the triangles
            /// outside (across segments only in the conforming mode). The candidates, in this order, are the centroid of the boundary
            /// vertices, the midpoint of vw, the optimal-Delaunay point of the cavity (L. Chen, J. Xu 2004) and the halfway points between
            /// the centroid and the other two; the one with the largest smallest fan angle wins, ties to the earlier. The fan is then made by
            /// deleting v and w and inserting q (with the fan's inner edges strictly Delaunay, the insertion's flips reproduce the fan). Pairs are taken in vertex-index order. The
            /// candidates are computed in a frame at v scaled by a power of two: an input scaled by 2^k gives the same moves scaled by 2^k.
            /// Not on the snap grid; cavities of more than 64 boundary vertices are skipped. A (2,1) move whose made fan is not the checked one
            /// stops the coarsening for the run, with a diagnostic. Returns the number of vertices removed (one per sift).
            /// </summary>
            int SiftPass()
            {
                if (grid != null) return 0;
                int sifted = 0, checkedCount = 0;
                var cav = siftCavity; var next = siftNext; var outerOf = siftOuter; var ring = siftRing; var cands = siftCandidates; var nbrs = siftNeighbours;
                for (int v = firstSteiner; v < k.VertexCount; ++v) {
                    if ((++checkedCount & 255) == 0) b.cancel.ThrowIfCancellationRequested();
                    if (siftAborted) return sifted;
                    if (v == k.Infinite || !TakeDirty(v, DirtySift)) continue;
                    ++CoarseningTriesForTests;
                    if (!FreeSteiner(v)) continue;
                    nbrs.Clear();
                    foreach (int e in k.Star(v)) nbrs.Add(k.V[Next(e)]);
                    for (int ni = 0; ni < nbrs.Count; ++ni) {
                        int w = nbrs[ni];
                        if (w <= v || !FreeSteiner(w)) continue;
                        if (TrySift(v, w, cav, next, outerOf, ring, cands)) { FlushChanges(-1); ++sifted; break; }
                        if (siftAborted) return sifted;
                    }
                }
                return sifted;
            }

            bool TrySift(int v, int w, HashSet<int> cav, Dictionary<int, int> next, Dictionary<int, int> outerOf, List<int> ring, List<Vector2d> cands)
            {
                cav.Clear(); next.Clear(); outerOf.Clear(); ring.Clear();
                int tag = int.MinValue;
                foreach (int e in k.Star(v)) { tag = k.Tag[e / 3]; break; }
                foreach (int e in k.Star(v)) {
                    int t = e / 3;
                    // Stryker disable once Statement: v is free (FreeSteiner: no constrained edge at v), so its star's triangles are joined
                    // across unconstrained edges, and tags change only across constrained edges: one tag on v's star; a guard only
                    if (k.Tag[t] != tag) return false;
                    cav.Add(t);
                }
                foreach (int e in k.Star(w)) { int t = e / 3; if (k.Tag[t] != tag) return false; cav.Add(t); }
                // the cavity's boundary: the edges of its triangles with neither end v nor w, counter-clockwise
                foreach (int t in cav)
                    for (int e = 3 * t; e < 3 * t + 3; ++e) {
                        int a = k.V[e], c = k.V[Next(e)];
                        if (a == v || a == w || c == v || c == w) continue;
                        // Stryker disable once Statement: covered by the ring checks below: if the boundary touches itself at a, two of its edges
                        // leave a and the overwrite drops one, a -> b; b is the end of no other boundary edge, so the walk from start never
                        // reaches b: it closes with fewer than next.Count vertices, or never closes (ring.Count > next.Count): refused
                        if (next.ContainsKey(a)) return false;   // (the boundary touches itself: not a simple polygon)
                        next[a] = c; outerOf[a] = e;
                    }
                if (next.Count < 3 || next.Count > MaxSiftDegree) return false;
                int start = int.MaxValue;
                foreach (int a in next.Keys) if (a < start) start = a;
                for (int cur = start; ;) {
                    ring.Add(cur);
                    if (!next.TryGetValue(cur, out cur) || ring.Count > next.Count) return false;
                    if (cur == start) break;
                }
                if (ring.Count != next.Count) return false;
                double? regionMaxArea = options.MaxArea;
                if (tag > 0) { var ra = b.input.Regions[tag - 1].MaxArea; if (ra != null) regionMaxArea = regionMaxArea == null ? ra : Math.Min(regionMaxArea.Value, ra.Value); }
                // the candidates in the frame at v scaled by 2^-ex (ex: the cavity's largest offset)
                var pv = k.Point(v);
                int ex = int.MinValue;
                foreach (int a in ring) { var d = k.Point(a) - pv; ex = Math.Max(ex, ScaleOf(d.x, d.y, 0, 0)); }
                Vector2d Loc(Vector2d p) => ScaleB(p - pv, -ex);
                Vector2d cen = Vector2d.Zero;
                foreach (int a in ring) cen += Loc(k.Point(a));
                cen /= ring.Count;
                var mid = Loc(k.Point(w)) * 0.5;
                cands.Clear();
                cands.Add(cen); cands.Add(mid);
                double sa = 0; Vector2d sc = Vector2d.Zero;
                foreach (int t in cav) {
                    var A = Loc(k.Point(k.V[3 * t])); var B = Loc(k.Point(k.V[3 * t + 1])); var C = Loc(k.Point(k.V[3 * t + 2]));
                    if (!TryLocalCircumcentreOffset(B.x - A.x, B.y - A.y, C.x - A.x, C.y - A.y, out double cx, out double cy)) continue;
                    double ar = Math.Abs((B.x - A.x) * (C.y - A.y) - (B.y - A.y) * (C.x - A.x));
                    sa += ar; sc += (A + new Vector2d(cx, cy)) * ar;
                }
                if (sa > 0) { var odt = sc / sa; cands.Add(odt); cands.Add((odt + cen) * 0.5); }
                cands.Add((cen + mid) * 0.5);
                Vector2d best = default; double bestS2 = -1;
                for (int ci = 0; ci < cands.Count; ++ci) {
                    var q = new Vector2d(pv.x + ExactPoint3.ScaleB(cands[ci].x, ex), pv.y + ExactPoint3.ScaleB(cands[ci].y, ex));
                    if (!Usable(q)) continue;
                    double minS2 = double.MaxValue; bool good = true;
                    for (int i = 0; i < ring.Count && good; ++i) {
                        int a = ring[i], c = ring[(i + 1) % ring.Count], pr = ring[(i + ring.Count - 1) % ring.Count];
                        var pa = k.Point(a); var pc = k.Point(c);
                        // (the same test as for each new triangle of the O14 removal. Its orientation part keeps q in the cavity's kernel, the
                        // condition for the fan to be a triangulation at all. Here it is measured, not proven, never to decide alone: of 7740
                        // candidates it refused on the angles benchmark, and in 13.7 million random and 1.2 million collinear probes of the
                        // review, every one also failed another test; kept. For the O14 removal it is provably redundant: the star's
                        // retriangulation by ear clipping and Lawson flips is positively oriented by construction)
                        if (!NewTriangleWithinBounds(pa, pc, q, regionMaxArea, out double s2)) { good = false; break; }
                        // the fan's inner edge q-a between the fan triangles (pr, a, q) and (a, c, q), strictly Delaunay: with a tie
                        // (cocircular) the cavity's triangulation after the deletions may keep the other diagonal, which insertion
                        // does not flip (review of #1989: 134 mismatches in 216 runs with >)
                        if (ExactPredicates.InCircle(k.Point(pr), pa, q, pc) >= 0) { good = false; break; }
                        // the boundary edge a-c against the triangle outside it
                        int oe = k.H[outerOf[a]], ot = oe / 3, segId = k.Seg[outerOf[a]];
                        bool outsideIn = !k.IsGhost(ot) && ExactPredicates.InCircle(pa, pc, q, k.Point(k.V[Prev(oe)])) > 0;
                        if (segId >= 0) {
                            if (!LockedSeg(segId) && EncroachesOn(pa, pc, q)) { good = false; break; }
                            // (across a subsegment, conforming mode: for an unlocked subsegment without lenses, when neither q nor the vertex o
                            // opposite encroaches it, o lies outside the circle through its ends and q; but a locked subsegment skips q's
                            // encroachment test, and there this test decides: review of #1989, locked random segments)
                            if (options.Conforming && outsideIn) { good = false; break; }
                        } else if (outsideIn) { good = false; break; }
                        minS2 = Math.Min(minS2, s2);
                    }
                    if (good && minS2 > bestS2) { bestS2 = minS2; best = q; }
                }
                if (bestS2 < 0) return false;
                // (both are free: the deletions cannot refuse; the fan is the unique constrained Delaunay triangulation of the cavity with q)
                // (both are free and inside the domain: the deletions are not expected to refuse; if one does, or the made fan is not the
                // checked one, the coarsening stops for this run with a diagnostic: never going on silently after a broken invariant)
                if (!k.DeleteVertex(v)) { Abort("a free Steiner vertex could not be deleted"); return false; }
                if (!k.DeleteVertex(w)) { Abort("the second vertex of a (2,1) move could not be deleted"); return true; }
                { int fe = k.FindEdge(ring[0], ring[1]); if (fe >= 0) k.LocateHint(fe / 3); }
                int qv = k.InsertPoint(best.x, best.y);
                if (b.heights != null) b.SetHeightOnReference(qv);
                int deg = 0;
                foreach (int e in k.Star(qv)) {
                    ++deg;
                    // the made fan, checked again with every per-triangle bound (angles, maximum angle, area)
                    if (!NewTriangleWithinBounds(k.Point(k.V[e]), k.Point(k.V[Next(e)]), k.Point(k.V[Prev(e)]), regionMaxArea, out _)) { Abort("a triangle of a (2,1) move broke a bound"); return true; }
                }
                if (deg != ring.Count) { Abort("a (2,1) move made another fan than the checked one"); return true; }
                return true;
            }

            bool FreeSteiner(int v)
            {
                bool any = false;
                foreach (int e in k.Star(v)) {
                    int t = e / 3;
                    if (k.IsGhost(t) || !InDomain(t) || k.Seg[e] >= 0 || k.Seg[Prev(e)] >= 0) return false;
                    any = true;
                }
                return any;
            }


            readonly List<int> odtStar = new List<int>(16);
            readonly List<(double ux, double uy, double wx, double wy)> odtOffsets = new List<(double, double, double, double)>(16);

            double TriMinSin2ForTriangle(int t, int v, Vector2d pos)
            {
                int v0 = k.V[3 * t], v1 = k.V[3 * t + 1], v2 = k.V[3 * t + 2];
                return TriMinSin2(v0 == v ? pos : k.Point(v0), v1 == v ? pos : k.Point(v1), v2 == v ? pos : k.Point(v2));
            }

            bool CanMoveSteiner(int v, Vector2d oldPos, Vector2d cand, List<int> star, int oldBelow, double minRequiredSin2, out double candMinSin2)
            {
                candMinSin2 = 0;
                int deg = star.Count;
                double minS2 = double.MaxValue;
                int newBelow = 0;

                // 1. Exact positive orientation, angle improvement, and area/size preservation on every triangle in star
                double? regionMaxArea = options.MaxArea;
                int tag = k.Tag[star[0] / 3];
                if (tag > 0) {
                    var ra = b.input.Regions[tag - 1].MaxArea;
                    if (ra != null) regionMaxArea = regionMaxArea == null ? ra : Math.Min(regionMaxArea.Value, ra.Value);
                }

                long candPx = 0, candPy = 0;
                if (grid != null) {
                    candPx = grid.Pixel(cand.x);
                    candPy = grid.Pixel(cand.y);
                }

                for (int i = 0; i < deg; ++i) {
                    int e = star[i];
                    int t = e / 3;
                    int u = k.V[Next(e)];
                    int w = k.V[Prev(e)];
                    var pu = k.Point(u);
                    var pw = k.Point(w);

                    if (ExactPredicates.Orient2d(cand, pu, pw) <= 0) return false;
                    // a move may not make a triangle exceed MaxAngle that did not
                    if (hasMax && maxRefine.AnyCornerAbove(cand, pu, pw) && !maxRefine.AnyCornerAbove(oldPos, pu, pw)) return false;
                    double s2 = TriMinSin2ForTriangle(t, v, cand);
                    if (s2 <= minRequiredSin2) return false;
                    if (s2 < minS2) minS2 = s2;
                    if (options.MinAngle > 0 && s2 < sin2Min) {
                        if (exempt.Contains(TriangleKey(t))) return false;
                        ++newBelow;
                        if (newBelow > oldBelow) return false;
                        // Preserve oracle small-angle / grid-floor exemptions if a triangle remains below MinAngle.
                        if (TriMinSin2ForTriangle(t, v, oldPos) >= sin2Min) return false;
                        if (grid != null && BelowFloor(t) && !PairWithinGridFloor(candPx, candPy, u, w)) return false;
                        if (ShortestEdgeCorner(cand, pu, pw) != ShortestEdgeCorner(oldPos, pu, pw)) return false;
                    }

                    double? triMaxArea = regionMaxArea;
                    if (triangleAreas != null) {
                        var ta = triangleAreas.At(cand, pu, pw);
                        if (ta != null) triMaxArea = triMaxArea == null ? ta : Math.Min(triMaxArea.Value, ta.Value);
                    }
                    if (triMaxArea != null && ExceedsScaledArea(cand, pu, pw, triMaxArea.Value)) {
                        double? oldMaxArea = regionMaxArea;
                        if (triangleAreas != null) {
                            var taOld = triangleAreas.At(oldPos, pu, pw);
                            if (taOld != null) oldMaxArea = oldMaxArea == null ? taOld : Math.Min(oldMaxArea.Value, taOld.Value);
                        }
                        if (oldMaxArea == null
                            || !ExceedsScaledArea(oldPos, pu, pw, oldMaxArea.Value)
                            || CompareScaledTriArea(cand, pu, pw, oldPos, pu, pw) > 0)
                            return false;
                    }

                    if (options.SizeFunction != null) {
                        var gc = new Vector2d(cand.x + ((pu.x - cand.x) + (pw.x - cand.x)) / 3.0, cand.y + ((pu.y - cand.y) + (pw.y - cand.y)) / 3.0);
                        double hNew = options.SizeFunction(gc.x, gc.y);
                        if (double.IsNaN(hNew) || hNew <= 0) return false;
                        if (ExceedsScaledSize(cand, pu, pw, hNew)) {
                            var oldGc = new Vector2d(oldPos.x + ((pu.x - oldPos.x) + (pw.x - oldPos.x)) / 3.0, oldPos.y + ((pu.y - oldPos.y) + (pw.y - oldPos.y)) / 3.0);
                            double hOld = options.SizeFunction(oldGc.x, oldGc.y);
                            if (double.IsNaN(hOld) || hOld <= 0
                                || !ExceedsScaledSize(oldPos, pu, pw, hOld)
                                || CompareScaledTriLongestEdge(cand, pu, pw, oldPos, pu, pw) > 0)
                                return false;
                        }
                    }
                }

                // 2. Grid pixel collision and constraint-crossing checks (snap rounding invariant + Q17).
                // Seed TrianglesNear from the star triangle containing cand (guaranteed in star since step 1 verified strict star kernel)
                // and pad by a full pixel width so non-dyadic grids never miss a grazing triangle.
                if (grid != null) {
                    int tCand = star[0] / 3;
                    for (int i = 0; i < deg; ++i) {
                        int e = star[i];
                        var pu = k.Point(k.V[Next(e)]);
                        var pw = k.Point(k.V[Prev(e)]);
                        if (ExactPredicates.Orient2d(oldPos, pu, cand) >= 0 && ExactPredicates.Orient2d(pw, oldPos, cand) >= 0) {
                            tCand = e / 3;
                            break;
                        }
                    }
                    double pad = grid.W;
                    foreach (int nt in TrianglesNear(tCand, cand.x - pad, cand.y - pad, cand.x + pad, cand.y + pad)) {
                        for (int j = 0; j < 3; ++j) {
                            int ne = 3 * nt + j;
                            int nv = k.V[ne];
                            if (nv != v && nv != k.Infinite) {
                                var (px, py) = PixelOf(nv);
                                if (px == candPx && py == candPy) return false;
                            }
                            if (k.Seg[ne] >= 0 && grid.CrossesInterior(k.Point(k.V[ne]), k.Point(k.V[Next(ne)]), candPx, candPy))
                                return false;
                        }
                    }
                }

                // 3. Exact local Delaunay on every spoke edge and link edge (Lawson's Delaunay Lemma => global Delaunay)
                for (int i = 0; i < deg; ++i) {
                    int e = star[i];
                    int u = k.V[Next(e)];
                    int w = k.V[Prev(e)];
                    var pu = k.Point(u);
                    var pw = k.Point(w);

                    // Spoke edge e (v -> u), twin f (u -> v), opposite vertex w2 = V[Prev(f)]
                    int f = k.H[e];
                    int w2 = k.V[Prev(f)];
                    if (w2 != k.Infinite) {
                        var pw2 = k.Point(w2);
                        if (ExactPredicates.InCircle(cand, pu, pw, pw2) > 0) return false;
                    }

                    // Link edge le (u -> w)
                    int le = Next(e);
                    int twin = k.H[le];
                    int nt = twin / 3;
                    if (k.Seg[le] < 0) {
                        if (!k.IsGhost(nt)) {
                            int opp = k.V[Prev(twin)];
                            var popp = k.Point(opp);
                            if (ExactPredicates.InCircle(cand, pu, pw, popp) > 0) return false;
                        }
                    } else {
                        // Constrained link edge: never introduce encroachment on unlocked edges, and preserve conforming Delaunay
                        // across all constrained edges (unconditionally on unlocked edges so off-segment excuses cannot be amplified).
                        bool locked = Locked(le);
                        if (!locked && !EncroachesOn(pu, pw, oldPos) && EncroachesOn(pu, pw, cand)) return false;
                        if (options.Conforming && !k.IsGhost(nt)) {
                            int opp = k.V[Prev(twin)];
                            var popp = k.Point(opp);
                            if (ExactPredicates.InCircle(cand, pu, pw, popp) > 0
                                && (!locked || ExactPredicates.InCircle(oldPos, pu, pw, popp) <= 0))
                                return false;
                        }
                    }
                }

                candMinSin2 = minS2;
                return true;
            }

            bool PairWithinGridFloor(long cx, long cy, int u, int w)
            {
                double fl = FloorPixelsForBenchmarks ?? 2;
                double f2 = fl * fl;
                var (ux, uy) = PixelOf(u);
                var (wx, wy) = PixelOf(w);
                double d1x = cx - ux, d1y = cy - uy;
                if (d1x * d1x + d1y * d1y <= f2) return true;
                double d2x = cx - wx, d2y = cy - wy;
                if (d2x * d2x + d2y * d2y <= f2) return true;
                double d3x = ux - wx, d3y = uy - wy;
                return d3x * d3x + d3y * d3y <= f2;
            }

            static double TriMinSin2(Vector2d a, Vector2d b, Vector2d c)
            {
                double qx = b.x - a.x, qy = b.y - a.y, rx = c.x - a.x, ry = c.y - a.y;
                if (qx == 0 && qy == 0 && rx == 0 && ry == 0) return 0;
                int ex = ScaleOf(qx, qy, rx, ry);
                var q0 = new Vector2d(ExactPoint3.ScaleB(qx, -ex), ExactPoint3.ScaleB(qy, -ex));
                var r0 = new Vector2d(ExactPoint3.ScaleB(rx, -ex), ExactPoint3.ScaleB(ry, -ex));
                double area2 = 2.0 * LocalArea(q0, r0);
                if (!(area2 > 0)) return 0;
                double best = double.MaxValue;
                for (int j = 0; j < 3; ++j) {
                    var p = Corner(j, q0, r0); var q = Corner(j + 1, q0, r0); var r = Corner(j + 2, q0, r0);
                    double l1 = (q - p).LengthSquared, l2 = (r - p).LengthSquared;
                    double s2 = area2 * area2 / (l1 * l2);
                    if (s2 < best) best = s2;
                }
                return best;
            }

            static bool ExceedsScaledArea(Vector2d a, Vector2d b, Vector2d c, double maxArea)
            {
                if (double.IsPositiveInfinity(maxArea)) return false;
                double qx = b.x - a.x, qy = b.y - a.y, rx = c.x - a.x, ry = c.y - a.y;
                if (qx == 0 && qy == 0 && rx == 0 && ry == 0) return false;
                int ex = ScaleOf(qx, qy, rx, ry);
                qx = ExactPoint3.ScaleB(qx, -ex); qy = ExactPoint3.ScaleB(qy, -ex);
                rx = ExactPoint3.ScaleB(rx, -ex); ry = ExactPoint3.ScaleB(ry, -ex);
                double localArea = 0.5 * (qx * ry - qy * rx);
                double scaledBound = ExactPoint3.ScaleB(maxArea, -2 * ex);
                if (double.IsPositiveInfinity(scaledBound)) return false;
                return localArea > scaledBound * (1.0 - 1.0 / (1L << 40));
            }

            static int CompareScaledTriArea(Vector2d a1, Vector2d b1, Vector2d c1, Vector2d a2, Vector2d b2, Vector2d c2)
            {
                double q1x = b1.x - a1.x, q1y = b1.y - a1.y, r1x = c1.x - a1.x, r1y = c1.y - a1.y;
                double q2x = b2.x - a2.x, q2y = b2.y - a2.y, r2x = c2.x - a2.x, r2y = c2.y - a2.y;
                int ex = Math.Max(ScaleOf(q1x, q1y, r1x, r1y), ScaleOf(q2x, q2y, r2x, r2y));
                double s1 = ExactPoint3.ScaleB(q1x, -ex) * ExactPoint3.ScaleB(r1y, -ex) - ExactPoint3.ScaleB(q1y, -ex) * ExactPoint3.ScaleB(r1x, -ex);
                double s2 = ExactPoint3.ScaleB(q2x, -ex) * ExactPoint3.ScaleB(r2y, -ex) - ExactPoint3.ScaleB(q2y, -ex) * ExactPoint3.ScaleB(r2x, -ex);
                return s1.CompareTo(s2);
            }

            static bool ExceedsScaledSize(Vector2d a, Vector2d b, Vector2d c, double h)
            {
                if (double.IsPositiveInfinity(h)) return false;
                double qx = b.x - a.x, qy = b.y - a.y, rx = c.x - a.x, ry = c.y - a.y;
                if (qx == 0 && qy == 0 && rx == 0 && ry == 0) return false;
                int ex = ScaleOf(qx, qy, rx, ry);
                qx = ExactPoint3.ScaleB(qx, -ex); qy = ExactPoint3.ScaleB(qy, -ex);
                rx = ExactPoint3.ScaleB(rx, -ex); ry = ExactPoint3.ScaleB(ry, -ex);
                double l0 = (rx - qx) * (rx - qx) + (ry - qy) * (ry - qy);
                double l1 = rx * rx + ry * ry;
                double l2 = qx * qx + qy * qy;
                double localLong2 = Math.Max(l0, Math.Max(l1, l2));
                double sh = ExactPoint3.ScaleB(h, -ex);
                if (double.IsPositiveInfinity(sh)) return false;
                double hBound = sh * sh * (1.0 - 1.0 / (1L << 40));
                return localLong2 > hBound;
            }

            static int CompareScaledTriLongestEdge(Vector2d a1, Vector2d b1, Vector2d c1, Vector2d a2, Vector2d b2, Vector2d c2)
            {
                double q1x = b1.x - a1.x, q1y = b1.y - a1.y, r1x = c1.x - a1.x, r1y = c1.y - a1.y;
                double q2x = b2.x - a2.x, q2y = b2.y - a2.y, r2x = c2.x - a2.x, r2y = c2.y - a2.y;
                int ex = Math.Max(ScaleOf(q1x, q1y, r1x, r1y), ScaleOf(q2x, q2y, r2x, r2y));
                double sq1x = ExactPoint3.ScaleB(q1x, -ex), sq1y = ExactPoint3.ScaleB(q1y, -ex), sr1x = ExactPoint3.ScaleB(r1x, -ex), sr1y = ExactPoint3.ScaleB(r1y, -ex);
                double sq2x = ExactPoint3.ScaleB(q2x, -ex), sq2y = ExactPoint3.ScaleB(q2y, -ex), sr2x = ExactPoint3.ScaleB(r2x, -ex), sr2y = ExactPoint3.ScaleB(r2y, -ex);
                double m1 = Math.Max((sr1x - sq1x) * (sr1x - sq1x) + (sr1y - sq1y) * (sr1y - sq1y), Math.Max(sr1x * sr1x + sr1y * sr1y, sq1x * sq1x + sq1y * sq1y));
                double m2 = Math.Max((sr2x - sq2x) * (sr2x - sq2x) + (sr2y - sq2y) * (sr2y - sq2y), Math.Max(sr2x * sr2x + sr2y * sr2y, sq2x * sq2x + sq2y * sq2y));
                return m1.CompareTo(m2);
            }

            static bool TryLocalCircumcentreOffset(double qx, double qy, double rx, double ry, out double ccDx, out double ccDy)
            {
                ccDx = 0; ccDy = 0;
                if (qx == 0 && qy == 0 && rx == 0 && ry == 0) return false;
                int ex = ScaleOf(qx, qy, rx, ry);
                qx = ExactPoint3.ScaleB(qx, -ex); qy = ExactPoint3.ScaleB(qy, -ex);
                rx = ExactPoint3.ScaleB(rx, -ex); ry = ExactPoint3.ScaleB(ry, -ex);
                double det = 2.0 * (qx * ry - qy * rx);
                if (Math.Abs(det) < 1e-12) return false;
                double q2 = qx * qx + qy * qy, r2 = rx * rx + ry * ry;
                double cx = (ry * q2 - qy * r2) / det;
                double cy = (qx * r2 - rx * q2) / det;
                if (cx * cx + cy * cy > 16.0) return false;
                ccDx = ExactPoint3.ScaleB(cx, ex);
                ccDy = ExactPoint3.ScaleB(cy, ex);
                return !double.IsNaN(ccDx) && !double.IsInfinity(ccDx) && !double.IsNaN(ccDy) && !double.IsInfinity(ccDy);
            }

            bool HasRegionArea()
            {
                foreach (var r in b.input.Regions ?? new List<Mesh2Region>()) if (r != null && r.MaxArea != null) return true;
                return false;
            }

            /// <summary> without outer rings the hull is the boundary (D13): its edges become constraints, so it does not grow </summary>
            ConstrainedTriangulation2Result ConstrainHull()
            {
                if (b.outerRings > 0 || b.OuterRingsCollapsed || b.ClassifyTriangle != null) return null;
                var pieces = new List<ConstrainedDelaunayMesh2.Builder.Piece>();
                // (on the grid the hull edges came in as snapped segments, hull sources already: only the flood below)
                for (int t = 0; t < k.TriangleSlots && !b.HullFromSegments; ++t) {
                    if (!k.IsGhost(t)) continue;
                    for (int j = 0; j < 3; ++j) {
                        int e = 3 * t + j;
                        if (k.V[e] == k.Infinite || k.V[Next(e)] == k.Infinite || k.Seg[e] >= 0) continue;
                        // each hull edge its own source with its coordinates, so that splits are computed on the original edge
                        // e runs along the ghost, the domain on its right: stored reversed, the domain is on the left of A -> B
                        int a0 = k.V[Next(e)], b0 = k.V[e];
                        b.sources.Add(new ConstrainedDelaunayMesh2.Source { Ring = -1, Hull = true, AX = k.X[a0], AY = k.Y[a0], BX = k.X[b0], BY = k.Y[b0], VA = a0, VB = b0, Input = -1 });
                        pieces.Add(new ConstrainedDelaunayMesh2.Builder.Piece { U = a0, W = b0, Sources = new List<int> { b.sources.Count - 1 } });
                    }
                }
                // through the builder's piece insertion: a vertex within the tolerance of a hull edge becomes a vertex of the boundary
                // (O11; a point a few ulps inside a hull edge would otherwise encroach it for ever)
                var pending = new Stack<ConstrainedDelaunayMesh2.Builder.Piece>();
                long guard = 0;
                foreach (var piece in pieces) {
                    pending.Push(piece);
                    while (pending.Count > 0) {
                        if (++guard > 100000 + 16L * pieces.Count) return b.Fail(Triangulation2FailureKind.NodingLimit, null, "the hull edges did not settle");
                        var failure = b.InsertPiece(pending.Pop(), pending);
                        if (failure != null) return failure;
                    }
                }
                // what lies between such a boundary chain and the old hull edge is outside: reachable from a ghost without crossing a constraint
                var queue = new Queue<int>();
                for (int t = 0; t < k.TriangleSlots; ++t) if (k.IsGhost(t)) queue.Enqueue(t);
                while (queue.Count > 0) {
                    int t = queue.Dequeue();
                    for (int j = 0; j < 3; ++j) {
                        int e = 3 * t + j;
                        if (k.Seg[e] >= 0) continue;
                        int t2 = k.H[e] / 3;
                        if (k.IsGhost(t2) || k.Tag[t2] < 0) continue;
                        k.Tag[t2] = -1;
                        queue.Enqueue(t2);
                    }
                }
                return null;
            }

            /// <summary>
            /// the triangles of the domain, and the constrained edges that may be encroached: of the domain, and with Conforming of every
            /// triangle, since there a vertex anywhere encroaches (Encroached), and a constraint inside a hole that is encroached and left
            /// as it is hides a vertex across the hole from the domain's edges (found with the grid fuzz with holes: a segment inside a
            /// hole, between a hole edge and a vertex on the opposite hole edge, left the domain not Delaunay across the hole)
            /// </summary>
            void QueueAll()
            {
                for (int t = 0; t < k.TriangleSlots; ++t) {
                    if (InDomain(t)) triangles.Enqueue(t);
                    if (options.Conforming ? !k.IsGhost(t) : InDomain(t)) QueueEdges(t);
                }
            }

            void QueueEdges(int t)
            {
                for (int j = 0; j < 3; ++j) {
                    int e = 3 * t + j;
                    if (k.Seg[e] >= 0) segments.Enqueue(Key(k.V[e], k.V[Next(e)]));
                }
            }

            /// <summary> the piece a split lifted: its sources, its ends, and the tags on its left and right before the split </summary>
            struct LiftedPiece
            {
                internal List<int> Sources;
                internal Vector2d U, W;
                internal int Left, Right;
            }

            int TagOf(int t) => k.IsGhost(t) ? -1 : k.Tag[t];

            /// <summary> the tag the triangle of half-edge h takes from the lifted piece, if h lies on it; int.MinValue otherwise </summary>
            int TagFromPiece(int h, LiftedPiece? lifted)
            {
                if (lifted == null || k.Seg[h] < 0) return int.MinValue;
                var piece = lifted.Value;
                // only an edge with exactly the piece's sources: one that also carries another constraint (a split point that rounded
                // onto a constraint through the same end, at a tiny angle) closed the wedge between them, and its sides need not have
                // the tags the piece's sides had (found with the corpus run, earcut's water-huge)
                var own = k.Sources[k.Seg[h]];
                if (own.Count != piece.Sources.Count) return int.MinValue;
                foreach (int s in own) if (!piece.Sources.Contains(s)) return int.MinValue;
                // on the lifted piece: both ends between its ends (the pieces of a split lie on it, the other pieces of its source do not)
                // (in a scale by a power of two: the squares do not underflow at small magnitudes)
                var d0 = piece.W - piece.U;
                int ex = ScaleOf(d0.x, d0.y, 0, 0);
                var d = ScaleB(d0, -ex); double l2 = d.LengthSquared;
                var a = ScaleB(k.Point(k.V[h]) - piece.U, -ex); var c = ScaleB(k.Point(k.V[Next(h)]) - piece.U, -ex);
                double ta = a.Dot(d), tc = c.Dot(d);
                double slack = l2 * 1e-9;
                if (ta < -slack || tc < -slack || ta > l2 + slack || tc > l2 + slack) return int.MinValue;
                return (c - a).Dot(d) > 0 ? piece.Left : piece.Right;
            }

            /// <summary>
            /// tests only: after operations compare the tags with domain membership computed from scratch (slow). Per thread, so
            /// that a test switching it on does not reach meshers that other tests run in parallel (refinement runs on the calling thread)
            /// </summary>
            [ThreadStatic] internal static bool CheckTagsForTests;
            /// <summary> tests only: splits that rerouted a piece through a vertex already there (counted per thread) </summary>
            [ThreadStatic] internal static long ReroutesForTests;
            string lastOperation;
            long operations;

            // tests only: the check recomputes the domain from scratch, so it is quadratic in the number of operations when it runs after
            // each one. On meshes of this many triangles or more it runs after operations 1, 2, 4, 8, ... and at the end of refinement (a wrong tag that heals between two checks goes unseen there; smaller meshes are checked after every operation)
            const int DenseCheckBelowTriangles = 2000;

            void CheckTags()
            {
                ++operations;
                if (!CheckTagsForTests || (b.input.HoleSeeds?.Count ?? 0) > 0 || b.ClassifyTriangle != null) return;
                if (k.TriangleSlots >= DenseCheckBelowTriangles && (operations & (operations - 1)) != 0) return;
                CheckTagsNow();
            }

            void CheckTagsNow()
            {
                if (!CheckTagsForTests || (b.input.HoleSeeds?.Count ?? 0) > 0 || b.ClassifyTriangle != null) return;
                var inside = b.InsideFromScratch();
                // The rule "a ghost neighbour counts as outside" in Collect reads -1 and not the ghost's stored tag, because every ghost's tag
                // is -1; with that invariant the two are the same (so are ignoring the ghost, since the sliver is also tagged from the sides
                // of the lifted piece: both mutants survive the tag tests, evidence in the PR #447). A change that breaks it fails here.
                for (int t = 0; t < inside.Length; ++t)
                    if (k.IsGhost(t) && k.Tag[t] != -1)
                        throw new InvalidOperationException("tag of ghost triangle " + t + " is " + k.Tag[t] + ", not -1, after operation " + operations + ": " + lastOperation);
                for (int t = 0; t < inside.Length; ++t)
                    if (!k.IsGhost(t) && (k.Tag[t] >= 0) != inside[t])
                        throw new InvalidOperationException("tag of triangle " + t + " (" + string.Join(" ", new[] { k.V[3 * t], k.V[3 * t + 1], k.V[3 * t + 2] }.Select(q => q + "=(" + k.X[q].ToString("R") + ", " + k.Y[q].ToString("R") + ")")) + ") is " + k.Tag[t]
                            + ", inside " + inside[t] + ", edges constrained " + k.Seg[3 * t] + " " + k.Seg[3 * t + 1] + " " + k.Seg[3 * t + 2]
                            + ", neighbour tags " + TagOf(k.H[3 * t] / 3) + " " + TagOf(k.H[3 * t + 1] / 3) + " " + TagOf(k.H[3 * t + 2] / 3)
                            + ", after operation " + operations + ": " + lastOperation);
            }

            int[] collectMark = new int[0], collectPrevTag = new int[0];
            int collectGen;
            readonly List<int> collectDirty = new List<int>();
            readonly Queue<int> collectQueue = new Queue<int>();

            /// <summary> after an insertion: the rewritten triangles may be bad, their constrained edges encroached </summary>
            void Collect(LiftedPiece? lifted = null)
            {
                // Tags change only across constraints. A split briefly lifts the constraint of the piece it splits, and the flips around
                // it may then cross the boundary, so the rewritten triangles take their tags anew: from the unchanged triangles they are
                // joined to by unconstrained edges (a breadth-first search into the rewritten region), and from the sides of the
                // pieces of the lifted piece, which keep the tags its sides had (a small hole or region enclosed by constraints has no
                // unchanged neighbour through an unconstrained edge; found by the review of M3). Any other rewritten triangle keeps its tag.
                int slots = k.TriangleSlots;
                if (collectMark.Length < slots) {
                    int cap = Math.Max(slots, 2 * collectMark.Length);
                    Array.Resize(ref collectMark, cap);
                    Array.Resize(ref collectPrevTag, cap);
                }
                int gen = NextGeneration(ref collectGen, collectMark);
                var dirty = collectDirty; dirty.Clear();
                var kDirty = k.Dirty;
                // (a slot a deletion freed after it was written is past the end now)
                for (int di = 0; di < kDirty.Count; ++di) {
                    int t = kDirty[di];
                    if (t >= slots || k.IsGhost(t) || collectMark[t] == gen) continue;
                    collectMark[t] = gen;
                    collectPrevTag[t] = k.Tag[t];
                    k.Tag[t] = int.MinValue;
                    dirty.Add(t);
                }
                var queue = collectQueue; queue.Clear();
                for (int di = 0; di < dirty.Count; ++di) {
                    int t = dirty[di];
                    for (int j = 0; j < 3; ++j) {
                        int e = 3 * t + j;
                        int fromPiece = TagFromPiece(e, lifted);
                        if (fromPiece != int.MinValue) {
                            if (k.Tag[t] == int.MinValue) { k.Tag[t] = fromPiece; queue.Enqueue(t); }
                            continue;
                        }
                        if (k.Seg[e] >= 0) continue;
                        int t2 = k.H[e] / 3;
                        if (k.Tag[t2] == int.MinValue) continue;
                        // a ghost counts as an unchanged neighbour outside: a sliver left between a rerouted boundary piece and the old,
                        // now unconstrained hull edge is outside the domain (found with M3, F-39)
                        int tag = k.IsGhost(t2) ? -1 : k.Tag[t2];
                        if (k.Tag[t] == int.MinValue) { k.Tag[t] = tag; queue.Enqueue(t); }
                    }
                }
                while (queue.Count > 0) {
                    int t = queue.Dequeue();
                    for (int j = 0; j < 3; ++j) {
                        int e = 3 * t + j;
                        if (k.Seg[e] >= 0) continue;
                        int t2 = k.H[e] / 3;
                        if (k.IsGhost(t2) || k.Tag[t2] != int.MinValue) continue;
                        k.Tag[t2] = k.Tag[t];
                        queue.Enqueue(t2);
                    }
                }
                for (int di = 0; di < dirty.Count; ++di) {
                    int t = dirty[di];
                    if (k.Tag[t] == int.MinValue) k.Tag[t] = collectPrevTag[t];
                }
                CheckTags();
                for (int di = 0; di < kDirty.Count; ++di) {
                    int t = kDirty[di];
                    if (t >= slots || k.IsGhost(t)) continue;
                    triangles.Enqueue(t);
                    QueueEdges(t);
                }
                kDirty.Clear();
            }

            bool Locked(int e)
            {
                if (!anyLocked) return false;
                var srcs = k.Sources[k.Seg[e]];
                for (int i = 0; i < srcs.Count; ++i) if (b.sources[srcs[i]].Locked) return true;
                return false;
            }

            /// <summary> a vertex of a triangle in the domain at the edge lies strictly inside its diametral circle (exact) </summary>
            bool Encroached(int e)
            {
                if (Locked(e) || unsplittable.Contains(Key(k.V[e], k.V[Next(e)]))) return false;
                for (int side = 0; side < 2; ++side) {
                    int h = side == 0 ? e : k.H[e];
                    int t = h / 3;
                    // conforming (O2) asks for empty circumcircles against all vertices, so a vertex of a hole or of the outside
                    // encroaches too
                    if (options.Conforming ? k.IsGhost(t) : !InDomain(t)) continue;
                    int apex = k.V[Next(Next(h))];
                    if (EncroachesOn(k.Point(k.V[h]), k.Point(k.V[Next(h)]), k.Point(apex))) {
                        bool exemptHere = ApexExempt(e, apex);
                        ApexLogForTests?.Add((k.Point(k.V[e]), k.Point(k.V[Next(e)]), k.Point(apex), exemptHere));
                        if (!exemptHere) return true;
                        // the conforming mode (O2) leaves a subsegment unsplit for an exempt vertex only while it is a Delaunay edge
                        // (MESHING2D_SMALL_ANGLES_CONFORMING.md, rule C); else the exemption is revoked and the split is needed by every
                        // conforming solution
                        if (options.Conforming && ConformingDelaunayCheckForTests != false && !LocallyDelaunayAt(e)) { Note(16); return true; }
                    }
                }
                return false;
            }

            /// <summary>
            /// the subsegment e is a locally Delaunay edge of the kernel's triangulation: the apex of each of its two triangles (holes and
            /// outside included, as the conforming mode counts them) is not strictly inside the circumcircle of the other (exact). A ghost
            /// side counts as Delaunay (a hull edge: the lemma of Delaunay's theorem needs no test there). With every constrained edge
            /// locally Delaunay at the end, the kernel's triangulation is the Delaunay triangulation of all vertices (O2).
            /// </summary>
            bool LocallyDelaunayAt(int e)
            {
                int h2 = k.H[e];
                if (h2 < 0 || k.IsGhost(e / 3) || k.IsGhost(h2 / 3)) return true;
                return IsLocallyDelaunay(k.Point(k.V[e]), k.Point(k.V[Next(e)]), k.Point(k.V[Next(Next(e))]), k.Point(k.V[Next(Next(h2))]));
            }

            /// <summary>
            /// the edge ab with the apexes c and d on its two sides is locally Delaunay: d is not strictly inside the circumcircle of abc
            /// (exact; a cocircular pair counts as Delaunay, as in the oracle and in the Delaunay lemma)
            /// </summary>
            internal static bool IsLocallyDelaunay(Vector2d a, Vector2d b, Vector2d c, Vector2d d) => ExactPredicates.InCircle(a, b, c, d) <= 0;

            /// <summary> tests only: false drops the Delaunay check of rule C in the conforming mode (the exemption then breaks O2; the tests show it) </summary>
            [ThreadStatic] internal static bool? ConformingDelaunayCheckForTests;

            /// <summary> tests only: false turns the small-angle exemption of ApexExempt off </summary>
            [ThreadStatic] internal static bool? SmallAngleExemptionForTests;
            /// <summary> tests only: every vertex encroachment Encroached looks at (the subsegment's ends, the vertex, whether it is exempt) </summary>
            [ThreadStatic] internal static List<(Vector2d U, Vector2d W, Vector2d V, bool Exempt)> ApexLogForTests;

            /// <summary> Vertex v existed before the first quality refinement pass (input point or crossing, not a Steiner point of this or an earlier pass). </summary>
            bool ExistedBeforeRefinement(int v)
            {
                if (v >= firstSteiner) return false;
                if (b.PreloadedBeforeRefinement != null && v >= 0 && v < k.Representative.Length) {
                    int rep = k.Representative[v];
                    if (rep >= 0 && rep < b.PreloadedBeforeRefinement.Length) return b.PreloadedBeforeRefinement[rep];
                }
                return true;
            }

            /// <summary>
            /// The small-angle rule (MESHING2D_SMALL_ANGLES.md, owner decision 2026-11-06; in the conforming mode with the Delaunay check of Encroached, MESHING2D_SMALL_ANGLES_CONFORMING.md, owner decision 2026-11-08): subsegment e is
            /// not split for vertex v when all of these hold.
            /// - v is a vertex refinement made on exactly one source c: not an input vertex, not a crossing, no third source (Shewchuk 2002
            ///   section 6.2 applies its cure only then: not for a parent that "is an input vertex or lies on a nonincident segment").
            /// - c and a source a of e make an input angle below 60 degrees (SmallPairSin2; the bound until 2026-11-09), their closed input segments meeting exactly (PairOf).
            /// - (i) an end u of e is a vertex on c too (e starts at the apex, or at the crossing of a and c), and v lies on e's side of u;
            ///   or (ii) v and an end of e lie at distances from the apex within a factor of 1.5, on the same side (NearSmallAngle).
            /// Splitting e for such a v is the partner's follow-up in section 6.2's figure-eight cycle (a circumcentre halves a subsegment at
            /// the apex, the partner follows by encroachment, and the next free edge is shorter; found with ext/cdt/island: 38 octaves of
            /// splits towards a 2.6 degree apex of a hull edge and a segment). Only this vertex encroachment is exempt: a circumcentre or
            /// off-centre that is behind e or would encroach it still splits it, and the rule excuses no triangle.
            /// </summary>
            bool ApexExempt(int e, int v)
            {
                // the conforming mode (rule C) has no lenses and no Chew deletion; with lenses forced on by a benchmark the rule stays off there.
                // On the snap grid rule C is on too (MESHING2D_SMALL_ANGLES_CONFORMING.md section 8): a split it forces late can be refused by
                // the pinch rule of ValidGridSplit, and the oracle excuses those subsegments and may demand more (its pinch rule judges chain identity
                // from the output's subsegment graph, Oracle.OwnStretch, as the mesher goes by source)
                if (options.Conforming && lenses || !(sin2Min > 0) || SmallAngleExemptionForTests == false || k.Seg[e] < 0) return false;
                // v is a vertex refinement made on one source c, nothing else: not an input vertex, not a crossing, no third source
                // (Shewchuk 2002 section 6.2 splits for a parent that is an input vertex or lies on a nonincident segment)
                if (ExistedBeforeRefinement(v)) return false;
                int sv = EnsureVertSrc(v);
                if (sv < 1) return false;
                int c = sv - 1;
                var segSrcs = k.Sources[k.Seg[e]];
                for (int si = 0; si < segSrcs.Count; ++si) {
                    int a = segSrcs[si];
                    if (a == c) continue;
                    var pair = PairOf(a, c);
                    if (!pair.Meets) continue;
                    for (int end = 0; end < 2; ++end) {
                        int u = end == 0 ? k.V[e] : k.V[Next(e)], w = end == 0 ? k.V[Next(e)] : k.V[e];
                        // (i) a shell subsegment: u is on c too, and v on e's side of u (at a crossing the opposite ray is the supplement)
                        if (DotSign(k.Point(v), k.Point(w), k.Point(u)) > 0 && VertexHasSource(u, c)) { Note(pair.Kind == 1 ? 8 : 9); return true; }
                        // (ii) matched radii: v and an end of e at distances from the apex within a factor of 1.5, on the same side
                        if (NearSmallAngle(a, c, k.Point(u), k.Point(v), strict: false)) { Note(pair.Kind == 1 ? 8 : 9); return true; }
                    }
                }
                return false;
            }

            /// <summary> benchmarks: one more in CountsForBenchmarks[slot] (8 apex exemptions at a shared endpoint, 9 at a T-junction or a
            /// crossing; 10-12 triangles given up: no circumcentre, a locked or unsplittable subsegment in the way, no vertex made; 13-15
            /// subsegments left unsplit off the grid: below MinRoundedSplitExponent, no progress, near another source; 16 exemptions revoked in the
            /// conforming mode because the subsegment was not locally Delaunay) </summary>
            static void Note(int slot)
            {
                var n = CountsForBenchmarks;
                if (n != null && slot < n.Length) ++n[slot];
            }

            /// <summary> sign of (a - p) . (b - p), exact: a floating-point filter, then integers </summary>
            internal static int DotSign(Vector2d a, Vector2d c, Vector2d p)
            {
                double ax = a.x - p.x, ay = a.y - p.y, cx = c.x - p.x, cy = c.y - p.y;
                double l = ax * cx, r = ay * cy, d = l + r;
                double bound = (Math.Abs(l) + Math.Abs(r)) * 4.5e-16;   // 2 roundings of the differences, 3 of the products and the sum
                if (d > bound && Math.Abs(d) > 1e-290) return 1;
                if (-d > bound && Math.Abs(d) > 1e-290) return -1;
                double[] v = { a.x, a.y, c.x, c.y, p.x, p.y };
                var m = new BigInteger[6];
                var ex = new int[6];
                int emin = int.MaxValue;
                for (int i = 0; i < 6; ++i) { ExactPoint3.Decompose(v[i], out m[i], out ex[i]); if (!m[i].IsZero) emin = Math.Min(emin, ex[i]); }
                if (emin == int.MaxValue) return 0;
                var q = new BigInteger[6];
                for (int i = 0; i < 6; ++i) q[i] = m[i].IsZero ? BigInteger.Zero : m[i] << (ex[i] - emin);
                return ((q[0] - q[4]) * (q[2] - q[4]) + (q[1] - q[5]) * (q[3] - q[5])).Sign;
            }

            /// <summary> benchmarks and tests only (per thread): lenses on or off regardless of the rule; null: the rule </summary>
            [ThreadStatic] internal static bool? LensesForBenchmarks;

            /// <summary> p encroaches on the subsegment ac: p lies in its open diametral circle, or with lenses in its closed diametral
            /// lens </summary>
            bool EncroachesOn(Vector2d a, Vector2d c, Vector2d p) => lenses ? InLens(a, c, p) : DotSign(a, c, p) < 0;

            /// <summary>
            /// p lies in the closed diametral lens of ac (Shewchuk 2002, section 6.4: the intersection of two disks of radius |ac| / sqrt 3
            /// centred on the bisector, |ac| / (2 sqrt 3) from ac on either side; its boundary sees ac under 120 degrees): the angle apc is
            /// at least 120 degrees, ie (pa . pc) &lt; 0 and 4 (pa . pc)^2 &gt;= |pa|^2 |pc|^2. Exact: a floating-point filter, then integers.
            /// The boundary counts as inside, as in the paper; points exactly on it have irrational coordinates, so in doubles it decides
            /// nothing.
            /// </summary>
            internal static bool InLens(Vector2d a, Vector2d c, Vector2d p)
            {
                if (DotSign(a, c, p) >= 0) return false;
                double ax = a.x - p.x, ay = a.y - p.y, cx = c.x - p.x, cy = c.y - p.y;
                double d = ax * cx + ay * cy, la = ax * ax + ay * ay, lc = cx * cx + cy * cy;
                double lhs = 4 * d * d, rhs = la * lc, scale = lhs + rhs;
                // with |pa|^2 and |pc|^2 each in the normal range, their errors are a few ulps, and the error of d is at most some 4 ulps of
                // |pa| |pc| (Cauchy-Schwarz; d itself may cancel), so lhs and rhs are within some 40 ulps of rhs <= scale: a relative margin
                // of 2^-40 decides safely. A factor near underflow loses its relative accuracy (review: |pa|^2 subnormal next to a large
                // |pc|^2), so each factor is checked, not only the sum; outside the range, or closer, integers decide
                if (la > 1e-280 && lc > 1e-280 && la < 1e140 && lc < 1e140 && Math.Abs(lhs - rhs) > scale * (1.0 / (1L << 40))) return lhs > rhs;
                double[] v = { a.x, a.y, c.x, c.y, p.x, p.y };
                var m = new BigInteger[6];
                var ex = new int[6];
                int emin = int.MaxValue;
                for (int i = 0; i < 6; ++i) { ExactPoint3.Decompose(v[i], out m[i], out ex[i]); if (!m[i].IsZero) emin = Math.Min(emin, ex[i]); }
                if (emin == int.MaxValue) return false;
                var q = new BigInteger[6];
                for (int i = 0; i < 6; ++i) q[i] = m[i].IsZero ? BigInteger.Zero : m[i] << (ex[i] - emin);
                BigInteger ux = q[0] - q[4], uy = q[1] - q[5], wx = q[2] - q[4], wy = q[3] - q[5];
                BigInteger dot = ux * wx + uy * wy;
                return 4 * dot * dot >= (ux * ux + uy * uy) * (wx * wx + wy * wy);
            }

            // ------------------------------------------------------------ bad triangles

            /// <summary> floor(log2 |x|) for finite x != 0, from the bits </summary>
            internal static int Exponent(double x)
            {
                long bits = BitConverter.DoubleToInt64Bits(Math.Abs(x));
                int e = (int)((bits >> 52) & 0x7FF);
                if (e != 0) return e - 1023;
                bits = BitConverter.DoubleToInt64Bits(Math.Abs(x) * 18446744073709551616.0);   // subnormal: times 2^64 (exact)
                return (int)((bits >> 52) & 0x7FF) - 1023 - 64;
            }

            /// <summary> the exponent that brings the largest of the values to [1, 2), 0 if all are zero </summary>
            internal static int ScaleOf(double a, double b, double c, double d)
            {
                double m = Math.Max(Math.Max(Math.Abs(a), Math.Abs(b)), Math.Max(Math.Abs(c), Math.Abs(d)));
                return m > 0 ? Exponent(m) : 0;
            }

            static Vector2d ScaleB(Vector2d v, int n) => new Vector2d(ExactPoint3.ScaleB(v.x, n), ExactPoint3.ScaleB(v.y, n));

            /// <summary>
            /// The triangle's edges from its first vertex, scaled by a power of two to unit size: the products of the angle and
            /// circumcentre computations then neither underflow nor overflow, and an input scaled by 2^k gives the same values bit
            /// for bit (review of M3: at 2^-500 the squared lengths underflowed and no triangle counted as bad)
            /// </summary>
            Vector2d Local(int t, out Vector2d q, out Vector2d r, out int ex)
            {
                var a = k.Point(k.V[3 * t]);
                var d1 = k.Point(k.V[3 * t + 1]) - a; var d2 = k.Point(k.V[3 * t + 2]) - a;
                ex = ScaleOf(d1.x, d1.y, d2.x, d2.y);
                q = ScaleB(d1, -ex); r = ScaleB(d2, -ex);
                return a;
            }

            /// <summary> the area of the scaled triangle of <see cref="Local"/> </summary>
            static double LocalArea(Vector2d q, Vector2d r) => 0.5 * (q.x * r.y - q.y * r.x);

            double Area(int t)
            {
                Local(t, out var q, out var r, out int ex);
                return ExactPoint3.ScaleB(LocalArea(q, r), 2 * ex);
            }

            static Vector2d Corner(int j, Vector2d q0, Vector2d r0) { j %= 3; return j == 0 ? Vector2d.Zero : j == 1 ? q0 : r0; }

            /// <summary> sin^2 of the smallest angle </summary>
            double MinSin2(int t)
            {
                double best = double.MaxValue;
                Local(t, out var q0, out var r0, out _);
                double area2 = 2 * LocalArea(q0, r0);
                for (int j = 0; j < 3; ++j) {
                    // (the corners 0, q0, r0 without an array: this runs for every triangle queued)
                    var p = Corner(j, q0, r0); var q = Corner(j + 1, q0, r0); var r = Corner(j + 2, q0, r0);
                    double l1 = (q - p).LengthSquared, l2 = (r - p).LengthSquared;
                    double s2 = area2 * area2 / (l1 * l2);
                    if (s2 < best) best = s2;
                }
                return best;
            }

            /// <summary>
            /// the corner of the smallest angle (ties to the first). sin^2 of that angle is the same to a few ulps whichever of two nearly
            /// equal shortest edges is taken, but the corner is not: at a near-180 degree triangle the rounded products l1 l2 can order
            /// the two small angles the wrong way, or tie, and the oracle takes the exactly shortest edge (SpansSmallInputAngle), so the
            /// corner is chosen exactly
            /// </summary>
            int SmallestAngleCorner(int t) => ShortestEdgeCorner(k.Point(k.V[3 * t]), k.Point(k.V[3 * t + 1]), k.Point(k.V[3 * t + 2]));

            /// <summary>
            /// the corner opposite the shortest edge of the triangle abc, ie the corner of its smallest angle, exact (ties: the first). A
            /// floating-point filter, then integers when the two shortest squared lengths are within 2^-40 of each other or out of range
            /// </summary>
            internal static int ShortestEdgeCorner(Vector2d a, Vector2d b, Vector2d c)
            {
                double l0 = (b - c).LengthSquared, l1 = (c - a).LengthSquared, l2 = (a - b).LengthSquared;
                int j = l1 < l0 ? 1 : 0;
                double lj = j == 1 ? l1 : l0;
                if (l2 < lj) { j = 2; lj = l2; }
                // the nearest rival of the minimum (the squared lengths each carry a relative error of a few ulps)
                double rival = j == 0 ? Math.Min(l1, l2) : j == 1 ? Math.Min(l0, l2) : Math.Min(l0, l1);
                bool inRange = l0 > 1e-280 && l1 > 1e-280 && l2 > 1e-280 && l0 < 1e140 && l1 < 1e140 && l2 < 1e140;
                if (inRange && rival - lj > rival * (1.0 / (1L << 40))) return j;
                double[] v = { a.x, a.y, b.x, b.y, c.x, c.y };
                var m = new BigInteger[6];
                var ex = new int[6];
                int emin = int.MaxValue;
                for (int i = 0; i < 6; ++i) { ExactPoint3.Decompose(v[i], out m[i], out ex[i]); if (!m[i].IsZero) emin = Math.Min(emin, ex[i]); }
                if (emin == int.MaxValue) return 0;
                var q = new BigInteger[6];
                for (int i = 0; i < 6; ++i) q[i] = m[i].IsZero ? BigInteger.Zero : m[i] << (ex[i] - emin);
                BigInteger Len2(int p1, int p2) { var dx = q[2 * p1] - q[2 * p2]; var dy = q[2 * p1 + 1] - q[2 * p2 + 1]; return dx * dx + dy * dy; }
                BigInteger e0 = Len2(1, 2), e1 = Len2(2, 0), e2 = Len2(0, 1);
                int best = 0; BigInteger bl = e0;
                if (e1 < bl) { best = 1; bl = e1; }
                if (e2 < bl) best = 2;
                return best;
            }

            /// <summary> for the output's list of bad triangles: below the minimum angle </summary>
            internal bool BelowAngle(int t) => options.MinAngle > 0 && MinSin2(t) < sin2Min || hasMax && AboveMaxReport(t);
            internal bool InputAngleExempted(int t) => options.MinAngle > 0 && MinSin2(t) < sin2Min && !BadByAngle(t);

            bool AboveMaxReport(int t) => maxReport.AnyCornerAbove(k.Point(k.V[3 * t]), k.Point(k.V[3 * t + 1]), k.Point(k.V[3 * t + 2]));

            /// <summary>
            /// The maximum angle is refined for in a second phase (Q3_MAX_ANGLE.md 4.2): the first phase refines for every other bound and
            /// leaves the triangles above the maximum angle alone; when its queues drain, the free Steiner vertices are moved to lower the
            /// largest angles of their stars (<see cref="RelocateForMaxAngle"/>), every triangle is queued again, and those still above the
            /// maximum angle are split. Neither part gains alone; together they need about a third fewer triangles at 100 degrees and a quarter fewer at 95
            /// (measured 2026-12-01, Q3_MAX_ANGLE.md 4.2)
            /// </summary>
            bool maxPhase;

            /// <summary> t has an angle above MaxAngle (the refinement bound, a hair stricter than the reported one; MaxAngleBound.ForRefine),
            /// counted only in the second phase </summary>
            bool BadByMaxAngle(int t) => hasMax && maxPhase && maxRefine.AnyCornerAbove(k.Point(k.V[3 * t]), k.Point(k.V[3 * t + 1]), k.Point(k.V[3 * t + 2]));

            /// <summary> t is bad by either angle bound (the angle part of Bad, and what a candidate point's score counts) </summary>
            bool BadByAnyAngle(int t) => BadByAngle(t) || BadByMaxAngle(t);

            /// <summary> the squared length of the longest locked edge of t, in the scale of <see cref="Local"/> </summary>
            double LongestLocked2(int t, Vector2d q, Vector2d r)
            {
                if (!anyLocked) return 0;
                double best = 0;
                for (int j = 0; j < 3; ++j) {
                    int e = 3 * t + j;
                    if (k.Seg[e] >= 0 && Locked(e)) best = Math.Max(best, (Corner(j + 1, q, r) - Corner(j, q, r)).LengthSquared);
                }
                return best;
            }

            /// <summary> exact check whether any unlocked edge of t is strictly longer than every locked edge of t (BigInteger tie-breaker for BadBySize) </summary>
            bool UnlockedLongerThanLocked(int t)
            {
                var p0 = k.Point(k.V[3 * t]); var p1 = k.Point(k.V[3 * t + 1]); var p2 = k.Point(k.V[3 * t + 2]);
                double[] v = { p0.x, p0.y, p1.x, p1.y, p2.x, p2.y };
                var m = new BigInteger[6];
                var ex = new int[6];
                int emin = int.MaxValue;
                for (int i = 0; i < 6; ++i) { ExactPoint3.Decompose(v[i], out m[i], out ex[i]); if (!m[i].IsZero) emin = Math.Min(emin, ex[i]); }
                if (emin == int.MaxValue) return false;
                var q = new BigInteger[6];
                for (int i = 0; i < 6; ++i) q[i] = m[i].IsZero ? BigInteger.Zero : m[i] << (ex[i] - emin);
                BigInteger maxUnlocked = BigInteger.Zero, maxLocked = BigInteger.Zero;
                for (int j = 0; j < 3; ++j) {
                    int a = j, c = (j + 1) % 3;
                    BigInteger dx = q[2 * c] - q[2 * a], dy = q[2 * c + 1] - q[2 * a + 1];
                    BigInteger len2 = dx * dx + dy * dy;
                    int e = 3 * t + j;
                    if (k.Seg[e] >= 0 && Locked(e)) { if (len2 > maxLocked) maxLocked = len2; }
                    else { if (len2 > maxUnlocked) maxUnlocked = len2; }
                }
                return maxUnlocked > maxLocked;
            }

            bool BadBySize(int t)
            {
                if (!hasSizeBound) return false;
                Local(t, out var q0, out var r0, out int ex);
                double localArea = LocalArea(q0, r0), area = ExactPoint3.ScaleB(localArea, 2 * ex);
                double localLocked2 = LongestLocked2(t, q0, r0);
                // O5, O9: a triangle over a locked edge of length L cannot shrink below (L^2 / 4) * tan(theta) without
                // violating MinAngle = theta (isosceles with base L and base angles theta). With no angle bound (tanMin == 0)
                // there is no area floor (F-25). Relative margin on the threshold plus an absolute cancellation bound on 4 * localArea
                // (2 * (q0.x * r0.y - q0.y * r0.x)) guarantees areaExempt is never true when the oracle's exact rational test is false.
                double areaErr = (Math.Abs(q0.x * r0.y) + Math.Abs(q0.y * r0.x)) * (1.0 / (1L << 40));
                bool areaExempt = tanMin > 0 && localLocked2 * tanMin * (1 - 1.0 / (1L << 40)) > 4 * localArea + areaErr;
                // with MaxAngle too the floor is the joint one (never below the one above)
                if (!areaExempt && hasMax && areaFloor4 > 0) areaExempt = localLocked2 * areaFloor4 * (1 - 1.0 / (1L << 40)) > 4 * localArea + areaErr;
                double? maxArea = options.MaxArea;
                if (k.Tag[t] > 0) {
                    var ra = b.input.Regions[k.Tag[t] - 1].MaxArea;
                    if (ra != null) maxArea = maxArea == null ? ra : Math.Min(maxArea.Value, ra.Value);
                }
                if (triangleAreas != null) {
                    var ta = triangleAreas.At(k.Point(k.V[3 * t]), k.Point(k.V[3 * t + 1]), k.Point(k.V[3 * t + 2]));
                    if (ta != null) maxArea = maxArea == null ? ta : Math.Min(maxArea.Value, ta.Value);
                }
                // (a margin of 2^-40 below the bound: the area in doubles may round down below it while the exact area is above)
                if (maxArea != null && area > maxArea.Value * (1 - 1.0 / (1L << 40)) && !areaExempt) return true;
                if (options.SizeFunction != null) {
                    var a = k.Point(k.V[3 * t]); var c = k.Point(k.V[3 * t + 1]); var d = k.Point(k.V[3 * t + 2]);
                    var g = (a + c + d) / 3;
                    double h = options.SizeFunction(g.x, g.y);
                    double localUnlocked2 = 0, localLongest = 0;
                    for (int j = 0; j < 3; ++j) {
                        double l2 = (Corner(j + 1, q0, r0) - Corner(j, q0, r0)).LengthSquared;
                        if (l2 > localLongest) localLongest = l2;
                        int e = 3 * t + j;
                        if (!(k.Seg[e] >= 0 && Locked(e)) && l2 > localUnlocked2) localUnlocked2 = l2;
                    }
                    double longest = ExactPoint3.ScaleB(localLongest, 2 * ex);
                    if (longest > h * h * (1 - 1.0 / (1L << 40))) {
                        if (localLocked2 == 0 || localUnlocked2 > localLocked2 * (1 + 1.0 / (1L << 40))) return true;
                        if (localUnlocked2 >= localLocked2 * (1 - 1.0 / (1L << 40)) && UnlockedLongerThanLocked(t)) return true;
                    }
                }
                return false;
            }

            bool Bad(int t)
            {
                if (exempt.Contains(TriangleKey(t))) return false;
                // on the grid: at two pixels or less no better point can be placed, so neither angle nor size is refined (section 3g)
                if (grid != null && BelowFloor(t)) return false;
                return BadBySize(t) || BadByAngle(t) || BadByMaxAngle(t);
            }

            /// <summary> t is below the angle bound and that is not forced by the input (the angle part of <see cref="Bad"/>) </summary>
            bool BadByAngle(int t)
            {
                if (options.MinAngle <= 0) return false;
                if (MinSin2(t) >= sin2Min) return false;
                int corner = SmallestAngleCorner(t);
                // the small angle lies between two constrained edges: forced by the input (O3)
                int ea = 3 * t + corner, eb = 3 * t + (corner + 2) % 3;
                if (k.Seg[ea] >= 0 && k.Seg[eb] >= 0) return false;
                // the shortest edge spans a small input angle: its ends lie on two input segments that meet at an angle below 60
                // degrees (SmallPairSin2), at about the same distance from where they meet. Such a triangle cannot be improved without refining towards
                // the apex for ever (Shewchuk 2002, small input angles)
                if (SpansSmallAngle(k.V[3 * t + (corner + 1) % 3], k.V[3 * t + (corner + 2) % 3])) return false;
                return true;
            }

            /// <summary>
            /// benchmarks and tests only (Meshing2Benchmark gridcounts, and QualityMesh2OptimizationTests to read the stale empty (-1)
            /// vertex-source cache state below the 2-pixel grid angle floor): the floor in pixels instead of two, 0 for none, to measure
            /// what the floor saves (MESHING2D_SNAP.md section 3g, item 6). Per thread, like the tag check switch
            /// </summary>
            [ThreadStatic] internal static double? FloorPixelsForBenchmarks;

            /// <summary> the shortest edge of t is at most two pixels (the angle floor on the grid, MESHING2D_SNAP.md section 3g) </summary>
            bool BelowFloor(int t)
            {
                // every vertex is a pixel centre: the edge lengths in pixels are exact from the pixel indices (doubles of k w round, so a
                // lattice edge of two pixels may differ from 2 w by a hair; review of #277)
                double f = FloorPixelsForBenchmarks ?? 2;
                for (int j = 0; j < 3; ++j) {
                    var (ax, ay) = PixelOf(k.V[3 * t + j]); var (bx, by) = PixelOf(k.V[3 * t + (j + 1) % 3]);
                    double dx = ax - bx, dy = ay - by;
                    if (dx * dx + dy * dy <= f * f) return true;
                }
                return false;
            }

            /// <summary> the pixel indices of vertex v, cached per refiner: refinement never moves a vertex after inserting it and
            /// never reuses an id, and SmoothSteiner updates pixels[v] whenever it relocates a free Steiner vertex, so the cache stays
            /// valid; the exact index is costly (most of the mesher's time on the Herne tiles).
            /// long.MinValue marks an entry not computed yet (an index of -2^63 would only be recomputed each time) </summary>
            (long x, long y) PixelOf(int v)
            {
                while (pixels.Count <= v) pixels.Add((long.MinValue, long.MinValue));
                if (pixels[v].x == long.MinValue) {
                    var p = k.Point(v);
                    long x = grid.Pixel(p.x), y = grid.Pixel(p.y);
                    pixels[v] = (x, y);
                }
                return pixels[v];
            }
            readonly List<(long x, long y)> pixels = new List<(long x, long y)>();

            /// <summary> a constrained edge crosses the open pixel of grid point c (c lies in triangle at): a vertex there would sit within half a
            /// pixel of a constraint (D14) </summary>
            bool ConstraintInPixel(int at, Vector2d c)
            {
                long kx = grid.Pixel(c.x), ky = grid.Pixel(c.y);
                double h = grid.W / 2;
                double x0 = c.x - h, y0 = c.y - h, x1 = c.x + h, y1 = c.y + h;
                double pad = 1.5 * grid.W;
                double qMinX = c.x - pad, qMaxX = c.x + pad, qMinY = c.y - pad, qMaxY = c.y + pad;
                if (nearMark.Length < k.TriangleSlots) Array.Resize(ref nearMark, Math.Max(k.TriangleSlots, 2 * nearMark.Length));
                int gen = NextGeneration(ref nearGen, nearMark);
                var stack = nearStack; stack.Clear();
                nearMark[at] = gen;
                stack.Push(at);
                while (stack.Count > 0) {
                    int t = stack.Pop();
                    if (k.IsGhost(t)) {
                        if (t == at) {
                            for (int j = 0; j < 3; ++j) {
                                int t2 = k.H[3 * t + j] / 3;
                                if (nearMark[t2] != gen) { nearMark[t2] = gen; stack.Push(t2); }
                            }
                        }
                        continue;
                    }
                    int tb = 3 * t;
                    int v0 = k.V[tb], v1 = k.V[tb + 1], v2 = k.V[tb + 2];
                    double px0 = k.X[v0], py0 = k.Y[v0], px1 = k.X[v1], py1 = k.Y[v1], px2 = k.X[v2], py2 = k.Y[v2];
                    double lx = Math.Min(px0, Math.Min(px1, px2)), hx = Math.Max(px0, Math.Max(px1, px2));
                    if (hx < x0 || lx > x1) continue;
                    double ly = Math.Min(py0, Math.Min(py1, py2)), hy = Math.Max(py0, Math.Max(py1, py2));
                    if (hy < y0 || ly > y1) continue;
                    for (int j = 0; j < 3; ++j) {
                        int e = tb + j;
                        if (k.Seg[e] >= 0) {
                            var a = k.Point(k.V[e]); var bPt = k.Point(k.V[Next(e)]);
                            if (Math.Max(a.x, bPt.x) >= qMinX && Math.Min(a.x, bPt.x) <= qMaxX
                                && Math.Max(a.y, bPt.y) >= qMinY && Math.Min(a.y, bPt.y) <= qMaxY
                                && grid.CrossesInterior(a, bPt, kx, ky)) return true;
                        }
                    }
                    for (int j = 0; j < 3; ++j) {
                        int t2 = k.H[tb + j] / 3;
                        if (nearMark[t2] != gen) { nearMark[t2] = gen; stack.Push(t2); }
                    }
                }
                return false;
            }

            /// <summary>
            /// The real triangles whose bounding box meets the box, found from triangle t0 across all edges. t0 may be a ghost (the outer
            /// side of a hull edge): the search then starts from its real neighbour (a ghost start found nothing, so a grid split of a
            /// hull edge was not checked against the constraints near it, and its pieces crossed another chain at an unrounded vertex;
            /// found with the Herne tiles at snap 0.01). Reuses <see cref="nearResult"/>; callers must finish reading it before the next call.
            /// </summary>
            List<int> TrianglesNear(int t0, double x0, double y0, double x1, double y1)
            {
                var result = nearResult; result.Clear();
                if (nearMark.Length < k.TriangleSlots) Array.Resize(ref nearMark, Math.Max(k.TriangleSlots, 2 * nearMark.Length));
                int gen = NextGeneration(ref nearGen, nearMark);
                var stack = nearStack; stack.Clear();
                nearMark[t0] = gen;
                stack.Push(t0);
                while (stack.Count > 0) {
                    int t = stack.Pop();
                    if (k.IsGhost(t)) {
                        if (t == t0) {
                            for (int j = 0; j < 3; ++j) {
                                int t2 = k.H[3 * t + j] / 3;
                                if (nearMark[t2] != gen) { nearMark[t2] = gen; stack.Push(t2); }
                            }
                        }
                        continue;
                    }
                    int tb = 3 * t;
                    int v0 = k.V[tb], v1 = k.V[tb + 1], v2 = k.V[tb + 2];
                    double px0 = k.X[v0], py0 = k.Y[v0], px1 = k.X[v1], py1 = k.Y[v1], px2 = k.X[v2], py2 = k.Y[v2];
                    double lx = Math.Min(px0, Math.Min(px1, px2)), hx = Math.Max(px0, Math.Max(px1, px2));
                    if (hx < x0 || lx > x1) continue;
                    double ly = Math.Min(py0, Math.Min(py1, py2)), hy = Math.Max(py0, Math.Max(py1, py2));
                    if (hy < y0 || ly > y1) continue;
                    result.Add(t);
                    for (int j = 0; j < 3; ++j) {
                        int t2 = k.H[tb + j] / 3;
                        if (nearMark[t2] != gen) { nearMark[t2] = gen; stack.Push(t2); }
                    }
                }
                return result;
            }
            int[] nearMark = new int[0];
            int nearGen;
            readonly Stack<int> nearStack = new Stack<int>();
            readonly List<int> nearResult = new List<int>();
            int[] validVertMark = new int[0];
            int validVertGen;
            readonly List<(Vector2d a, Vector2d b)> gridOriginsBuf = new List<(Vector2d a, Vector2d b)>();
            readonly List<(double d, Vector2d c, long px, long py)> gridCandidatesBuf = new List<(double d, Vector2d c, long px, long py)>();
            readonly List<(double d, Vector2d c, long px, long py)> gridWiderBuf = new List<(double d, Vector2d c, long px, long py)>();
            readonly HashSet<(long, long)> gridSeenPixelsBuf = new HashSet<(long, long)>();
            IReadOnlyList<(Vector2d a, Vector2d b)>[] cachedOriginLists = new IReadOnlyList<(Vector2d a, Vector2d b)>[0];
            static readonly Comparison<(double d, Vector2d c, long px, long py)> CandidateDistOrder = (a, c) =>
                a.d != c.d ? a.d.CompareTo(c.d) : a.c.x != c.c.x ? a.c.x.CompareTo(c.c.x) : a.c.y.CompareTo(c.c.y);

            IReadOnlyList<(Vector2d a, Vector2d b)> OriginListOf(int si)
            {
                if (si >= cachedOriginLists.Length) Array.Resize(ref cachedOriginLists, Math.Max(si + 1, Math.Max(16, 2 * cachedOriginLists.Length)));
                var all = cachedOriginLists[si];
                if (all == null) {
                    var ss = b.sources[si];
                    all = snap.Origins(new Vector2d(ss.AX, ss.AY), new Vector2d(ss.BX, ss.BY));
                    if (all.Count == 0) all = new[] { (new Vector2d(ss.AX, ss.AY), new Vector2d(ss.BX, ss.BY)) };
                    cachedOriginLists[si] = all;
                }
                return all;
            }

            /// <summary>
            /// The split point of constrained edge u-w on the grid (MESHING2D_SNAP.md section 3g): the point at the given fraction between
            /// u and w is taken on the input segment the edge comes from (O12), and its pixel's centre is used if it is valid; else the
            /// neighbouring pixels of the input segment's envelope between u and w, nearest first. Valid: no constraint crosses its pixel,
            /// and the new edges u-q, q-w cross no vertex's pixel and no other constraint. A vertex already at q is fine: the chain is
            /// then routed through it, as snap rounding routes a segment through every hot pixel of its envelope (a Steiner point there
            /// would otherwise block the split and leave the subsegment encroached; found by the fuzz test).
            /// </summary>
            bool GridSplitPoint(int e, Vector2d pu, Vector2d pw, List<int> src, double fraction, out Vector2d q)
            {
                q = default(Vector2d);
                // the input segments of all sources of the piece (snapped chains of several input segments can share it): the split point
                // must lie in every one's envelope, so that no chain leaves its own (found by the fuzz test)
                var origins = gridOriginsBuf; origins.Clear();
                for (int sIdx = 0; sIdx < src.Count; ++sIdx) {
                    var all = OriginListOf(src[sIdx]);
                    for (int oi = 0; oi < all.Count; ++oi) {
                        var o = all[oi];
                        if (!origins.Contains(o)) origins.Add(o);
                    }
                }
                int originCount = origins.Count;
                Vector2d A = origins[0].a, B = origins[0].b;
                bool InAllEnvelopes(long px, long py, bool own)
                {
                    for (int i = own ? 0 : 1; i < originCount; ++i)
                        if (!grid.CrossesInterior(origins[i].a, origins[i].b, px, py) && !OnPixelCentre(origins[i], px, py)) return false;
                    return true;
                }
                var dir = B - A;
                int es = ScaleOf(dir.x, dir.y, 0, 0);
                var dirs = ScaleB(dir, -es); double l2 = dirs.LengthSquared;
                if (!(l2 > 0)) return false;
                double Along(Vector2d p) => ScaleB(p - A, -es).Dot(dirs) / l2;
                double tu = Along(pu), tw = Along(pw), lo = Math.Min(tu, tw), hi = Math.Max(tu, tw);
                var target = A + dir * (tu + (tw - tu) * fraction);
                long kx = grid.Pixel(target.x), ky = grid.Pixel(target.y);
                var candidates = gridCandidatesBuf; candidates.Clear();
                for (long dx = -1; dx <= 1; ++dx)
                    for (long dy = -1; dy <= 1; ++dy) {
                        long cx = kx + dx, cy = ky + dy;
                        var c = new Vector2d(grid.Centre(cx), grid.Centre(cy));
                        double tc = Along(c);
                        if (!(tc > lo && tc < hi)) continue;
                        if ((dx != 0 || dy != 0) && !grid.CrossesInterior(A, B, cx, cy)) continue;
                        if (originCount > 1 && !InAllEnvelopes(cx, cy, false)) continue;
                        candidates.Add((ScaleB(c - target, -es).LengthSquared, c, cx, cy));
                    }
                if (candidates.Count > 1) candidates.Sort(CandidateDistOrder);
                for (int ci = 0; ci < candidates.Count; ++ci) {
                    var cand = candidates[ci];
                    if (cand.c != pu && cand.c != pw && ValidGridSplit(e, pu, pw, cand.c, cand.px, cand.py)) { q = cand.c; return true; }
                }
                // none next to the target (vertices crowd it): the other pixels of the envelope between u and w, nearest to the target
                // first, sampled every half pixel along the input segment (at most 256 samples; found by the fuzz test on a long subsegment)
                var seenPixels = gridSeenPixelsBuf; seenPixels.Clear();
                for (long dx = -1; dx <= 1; ++dx) for (long dy = -1; dy <= 1; ++dy) seenPixels.Add((kx + dx, ky + dy));
                var wider = gridWiderBuf; wider.Clear();
                double span = Math.Abs(tw - tu) * Math.Sqrt(dir.LengthSquared);
                int samples = MathUtil.ToIntSaturating(Math.Min(256, Math.Max(2, Math.Ceiling(2 * span / grid.W))));
                for (int i = 1; i < samples; ++i) {
                    var sp = A + dir * (tu + (tw - tu) * i / samples);
                    long sx = grid.Pixel(sp.x), sy = grid.Pixel(sp.y);
                    for (long dx = -1; dx <= 1; ++dx)
                        for (long dy = -1; dy <= 1; ++dy) {
                            long cx = sx + dx, cy = sy + dy;
                            if (!seenPixels.Add((cx, cy))) continue;
                            var c = new Vector2d(grid.Centre(cx), grid.Centre(cy));
                            double tc = Along(c);
                            if (!(tc > lo && tc < hi) || !grid.CrossesInterior(A, B, cx, cy) || (originCount > 1 && !InAllEnvelopes(cx, cy, false))) continue;
                            wider.Add((ScaleB(c - target, -es).LengthSquared, c, cx, cy));
                        }
                }
                if (wider.Count > 1) wider.Sort(CandidateDistOrder);
                for (int wi = 0; wi < wider.Count; ++wi) {
                    var cand = wider[wi];
                    if (cand.c != pu && cand.c != pw && ValidGridSplit(e, pu, pw, cand.c, cand.px, cand.py)) { q = cand.c; return true; }
                }
                return false;
            }

            /// <summary> the input segment passes through the centre of pixel (px, py) (a degenerate envelope contact, eg along a grid line) </summary>
            bool OnPixelCentre((Vector2d a, Vector2d b) o, long px, long py)
            {
                var c = new Vector2d(grid.Centre(px), grid.Centre(py));
                return ExactPredicates.Orient2d(o.a, o.b, c) == 0 && c.x >= Math.Min(o.a.x, o.b.x) && c.x <= Math.Max(o.a.x, o.b.x) && c.y >= Math.Min(o.a.y, o.b.y) && c.y <= Math.Max(o.a.y, o.b.y);
            }

            bool ValidGridSplit(int e, Vector2d pu, Vector2d pw, Vector2d q, long qx, long qy)
            {
                double h = grid.W;
                double uqMinX = Math.Min(pu.x, q.x), uqMaxX = Math.Max(pu.x, q.x), uqMinY = Math.Min(pu.y, q.y), uqMaxY = Math.Max(pu.y, q.y);
                double qwMinX = Math.Min(q.x, pw.x), qwMaxX = Math.Max(q.x, pw.x), qwMinY = Math.Min(q.y, pw.y), qwMaxY = Math.Max(q.y, pw.y);
                double x0 = Math.Min(uqMinX, qwMinX) - h, y0 = Math.Min(uqMinY, qwMinY) - h;
                double x1 = Math.Max(uqMaxX, qwMaxX) + h, y1 = Math.Max(uqMaxY, qwMaxY) + h;
                double uqPadMinX = uqMinX - h, uqPadMaxX = uqMaxX + h, uqPadMinY = uqMinY - h, uqPadMaxY = uqMaxY + h;
                double qwPadMinX = qwMinX - h, qwPadMaxX = qwMaxX + h, qwPadMinY = qwMinY - h, qwPadMaxY = qwMaxY + h;
                double qPadMinX = q.x - h, qPadMaxX = q.x + h, qPadMinY = q.y - h, qPadMaxY = q.y + h;
                var near = TrianglesNear(e / 3, x0, y0, x1, y1);
                if (validVertMark.Length < k.VertexCount) Array.Resize(ref validVertMark, Math.Max(k.VertexCount, Math.Max(16, 2 * validVertMark.Length)));
                int vGen = NextGeneration(ref validVertGen, validVertMark);
                int heTwin = k.H[e], segE = k.Seg[e];
                for (int ni = 0; ni < near.Count; ++ni) {
                    int tb = 3 * near[ni];
                    for (int j = 0; j < 3; ++j) {
                        int f = tb + j, v = k.V[f];
                        var pv = k.Point(v);
                        if (validVertMark[v] != vGen) {
                            validVertMark[v] = vGen;
                            if (pv != pu && pv != pw && pv != q) {
                                bool nearUq = pv.x >= uqPadMinX && pv.x <= uqPadMaxX && pv.y >= uqPadMinY && pv.y <= uqPadMaxY;
                                bool nearQw = pv.x >= qwPadMinX && pv.x <= qwPadMaxX && pv.y >= qwPadMinY && pv.y <= qwPadMaxY;
                                if (nearUq || nearQw) {
                                    var (vx, vy) = PixelOf(v);
                                    if ((nearUq && grid.CrossesInterior(pu, q, vx, vy)) || (nearQw && grid.CrossesInterior(q, pw, vx, vy))) return false;
                                }
                            }
                        }
                        int segF = k.Seg[f];
                        if (segF < 0 || f == e || f == heTwin) continue;
                        int vNext = k.V[Next(f)];
                        var a = pv; var c = k.Point(vNext);
                        double acMinX = Math.Min(a.x, c.x), acMaxX = Math.Max(a.x, c.x), acMinY = Math.Min(a.y, c.y), acMaxY = Math.Max(a.y, c.y);
                        // (a constraint ending at a vertex already at q leaves its pixel there: not a crossing)
                        if (a != q && c != q && acMaxX >= qPadMinX && acMinX <= qPadMaxX && acMaxY >= qPadMinY && acMinY <= qPadMaxY
                            && grid.CrossesInterior(a, c, qx, qy)) return false;
                        if (acMaxX >= uqMinX && acMinX <= uqMaxX && acMaxY >= uqMinY && acMinY <= uqMaxY && ProperCross(pu, q, a, c)) return false;
                        if (acMaxX >= qwMinX && acMinX <= qwMaxX && acMaxY >= qwMinY && acMinY <= qwMaxY && ProperCross(q, pw, a, c)) return false;
                        // a vertex of refinement already at q reroutes the piece through it: neither new piece may run along a
                        // constraint of another chain, or the two chains coincide there and the part between them collapses, which the
                        // rounding of the input keeps (owner decision 2026-11-03 on Q17; found with the zigzag of Q17 and a fuzz of star
                        // polygons: a spike's tip). Through a vertex of the snapped input (a hot pixel of an input point, a crossing or
                        // the restore step) the chains coincide in the rounding of the input itself: snap rounding routes both through it
                        if (keepChainsApart && ((a == q && v >= firstSteiner && (c == pu || c == pw)) || (c == q && vNext >= firstSteiner && (a == pu || a == pw)))) return false;
                        // nor may the piece pass through a vertex of refinement that another chain already runs through: the two chains
                        // would meet in that vertex (a pinch), where the rounding of the input keeps them apart (owner decision
                        // 2026-11-03 on Q17, strict). Every pinch measured came this way: one chain's split made the vertex, another
                        // chain's split later chose it (star polygon fuzz, Herne)
                        if (keepPinchFree && ((a == q && v >= firstSteiner) || (c == q && vNext >= firstSteiner)) && !SharesSource(segF, segE)) return false;
                    }
                }
                return true;
            }

            /// <summary> the constraints c and d share an input source (one chain, or chains that share the edge) </summary>
            bool SharesSource(int c, int d)
            {
                var sc = k.Sources[c];
                var sd = k.Sources[d];
                for (int i = 0; i < sc.Count; ++i) if (sd.Contains(sc[i])) return true;
                return false;
            }

            static bool ProperCross(Vector2d a, Vector2d b, Vector2d c, Vector2d d)
            {
                if (a == c || a == d || b == c || b == d) return false;
                int o1 = ExactPredicates.Orient2d(a, b, c), o2 = ExactPredicates.Orient2d(a, b, d);
                int o3 = ExactPredicates.Orient2d(c, d, a), o4 = ExactPredicates.Orient2d(c, d, b);
                return o1 * o2 < 0 && o3 * o4 < 0;
            }

            /// <summary> the sine squared of 60 degrees: two input segments at a smaller angle make a small pair, whatever the angle bound
            /// (owner decision 2026-11-09; refinement towards an apex at less than 60 degrees may not terminate, Shewchuk 2002, 6.2) </summary>
            internal const double SmallPairSin2 = 0.75;

            /// <summary> the slack below SmallPairSin2 under which an input angle counts as small: the oracle's 2^-30 plus 2^-40 for
            /// rounding </summary>
            internal const double SmallAngleSlack = 1.0 / (1L << 30) + 1.0 / (1L << 40);

            readonly List<int> sourcesBufA = new List<int>();
            // lazy per-vertex cache of incident constrained-edge sources:
            //   0  => uncomputed / invalidated
            //  -1  => no incident constrained edges
            // >=1  => single unique source (value - 1)
            //  -2  => multiple unique sources, stored in vertSrcLists[v]
            // Invalidated in SplitSegment whenever constrained edges change.
            int[] vertSrcState = new int[0];
            List<int>[] vertSrcLists = new List<int>[0];
            ConstrainedDelaunayMesh2.Source[] cachedOrigins = new ConstrainedDelaunayMesh2.Source[0];
            bool[] originKnown = new bool[0];

            ConstrainedDelaunayMesh2.Source CachedOriginOf(int si)
            {
                if (grid == null) return b.sources[si];
                if (si >= originKnown.Length) {
                    int cap = Math.Max(si + 1, Math.Max(16, 2 * originKnown.Length));
                    Array.Resize(ref originKnown, cap);
                    Array.Resize(ref cachedOrigins, cap);
                }
                if (!originKnown[si]) {
                    cachedOrigins[si] = OriginOf(b.sources[si]);
                    originKnown[si] = true;
                }
                return cachedOrigins[si];
            }

            /// <summary> tests only: on every vertex-source cache hit, recompute from k.Star(v) and throw on mismatch (modeled on CheckTagsForTests) </summary>
            [ThreadStatic] internal static bool CheckVertexSourcesForTests;

            void InvalidateVertexSources(int v)
            {
                if ((uint)v < (uint)vertSrcState.Length) vertSrcState[v] = 0;
            }

            void VerifyVertSrcCache(int v, int cachedState)
            {
                var actual = new List<int>();
                foreach (int e in k.Star(v)) {
                    int c = k.Seg[e];
                    if (c < 0) continue;
                    var cs = k.Sources[c];
                    for (int i = 0; i < cs.Count; ++i) {
                        int src = cs[i];
                        if (!actual.Contains(src)) actual.Add(src);
                    }
                }
                if (cachedState == -1) {
                    if (actual.Count != 0)
                        throw new InvalidOperationException("stale vertex-source cache for vertex " + v + ": cached empty (-1), actual count " + actual.Count);
                    return;
                }
                if (cachedState >= 1) {
                    int expected = cachedState - 1;
                    if (actual.Count != 1 || actual[0] != expected)
                        throw new InvalidOperationException("stale vertex-source cache for vertex " + v + ": cached single [" + expected + "], actual [" + string.Join(",", actual) + "]");
                    return;
                }
                var list = vertSrcLists[v];
                if (cachedState != -2 || actual.Count < 2 || list == null || list.Count != actual.Count)
                    throw new InvalidOperationException("stale vertex-source cache for vertex " + v + ": cached state " + cachedState + " count " + (list?.Count ?? -1) + ", actual [" + string.Join(",", actual) + "]");
                for (int i = 0; i < actual.Count; ++i) {
                    if (!list.Contains(actual[i]))
                        throw new InvalidOperationException("stale vertex-source cache for vertex " + v + ": cached [" + string.Join(",", list) + "], actual [" + string.Join(",", actual) + "]");
                }
            }

            int EnsureVertSrc(int v)
            {
                if (v >= vertSrcState.Length) {
                    int cap = Math.Max(v + 1, Math.Max(64, 2 * vertSrcState.Length));
                    Array.Resize(ref vertSrcState, cap);
                    Array.Resize(ref vertSrcLists, cap);
                }
                int state = vertSrcState[v];
                if (state != 0) {
                    if (checkVertexSources) VerifyVertSrcCache(v, state);
                    return state;
                }
                var tmp = sourcesBufA;
                tmp.Clear();
                foreach (int e in k.Star(v)) {
                    int c = k.Seg[e];
                    if (c < 0) continue;
                    // the hull edges of a hull domain count (D13: the hull is its boundary, so an input segment at a small angle to it makes a
                    // small input angle as two segments would; found with CDT's issue-211, a segment at 0.096 degrees to a hull edge)
                    var cs = k.Sources[c];
                    for (int i = 0; i < cs.Count; ++i) {
                        int src = cs[i];
                        if (!tmp.Contains(src)) tmp.Add(src);
                    }
                }
                if (tmp.Count == 0) {
                    vertSrcState[v] = -1;
                    return -1;
                }
                if (tmp.Count == 1) {
                    int s = tmp[0] + 1;
                    vertSrcState[v] = s;
                    return s;
                }
                var list = vertSrcLists[v];
                if (list == null) { list = new List<int>(tmp.Count); vertSrcLists[v] = list; }
                else list.Clear();
                list.AddRange(tmp);
                vertSrcState[v] = -2;
                return -2;
            }

            bool SpansSmallAngle(int p, int q)
            {
                int sp = EnsureVertSrc(p);
                if (sp == -1) return false;
                int sq = EnsureVertSrc(q);
                if (sq == -1) return false;
                if (sp >= 1 && sq >= 1) {
                    int a = sp - 1, c = sq - 1;
                    return a != c && NearSmallAngle(a, c, k.Point(p), k.Point(q));
                }
                var P = k.Point(p); var Qv = k.Point(q);
                if (sp >= 1) {
                    int a = sp - 1;
                    var lq = vertSrcLists[q];
                    for (int j = 0; j < lq.Count; ++j) {
                        int c = lq[j];
                        if (a != c && NearSmallAngle(a, c, P, Qv)) return true;
                    }
                    return false;
                }
                if (sq >= 1) {
                    int c = sq - 1;
                    var lp = vertSrcLists[p];
                    for (int i = 0; i < lp.Count; ++i) {
                        int a = lp[i];
                        if (a != c && NearSmallAngle(a, c, P, Qv)) return true;
                    }
                    return false;
                }
                var listP = vertSrcLists[p];
                var listQ = vertSrcLists[q];
                for (int i = 0; i < listP.Count; ++i) {
                    int a = listP[i];
                    for (int j = 0; j < listQ.Count; ++j) {
                        int c = listQ[j];
                        if (a != c && NearSmallAngle(a, c, P, Qv)) return true;
                    }
                }
                return false;
            }

            /// <summary> two sources that make an input angle below the bound: whether and where their input segments meet, in a common
            /// scale (Small: the strict test in doubles SpansSmallAngle uses; Meets: the exact test ApexExempt uses) </summary>
            struct SmallPair
            {
                internal bool Small;
                internal bool Meets;   // angle small, and the closed segments meet (exact)
                internal int Kind;     // 1 a shared endpoint, 2 a T-junction or a crossing
                internal int Scale;
                internal Vector2d From, Apex;   // s1's start (unscaled), the apex relative to it (scaled)
            }

            // per ordered pair of sources (they do not change during refinement): the angle test once, not on every query
            readonly Dictionary<long, SmallPair> smallPairs = new Dictionary<long, SmallPair>(PairKeys.Comparer);

            /// <summary> how the closed input segments s1 and s2 meet, exactly: 0 not at all (or collinear), 1 at a shared endpoint, 2 elsewhere
            /// (an end on the other's interior, or a proper crossing) </summary>
            static int MeetKind(ConstrainedDelaunayMesh2.Source s1, ConstrainedDelaunayMesh2.Source s2)
                => MeetKind(new Vector2d(s1.AX, s1.AY), new Vector2d(s1.BX, s1.BY), new Vector2d(s2.AX, s2.AY), new Vector2d(s2.BX, s2.BY));

            internal static int MeetKind(Vector2d a, Vector2d b, Vector2d c, Vector2d d)
            {
                int o1 = ExactPredicates.Orient2d(a, b, c), o2 = ExactPredicates.Orient2d(a, b, d);
                int o3 = ExactPredicates.Orient2d(c, d, a), o4 = ExactPredicates.Orient2d(c, d, b);
                if (o1 == 0 && o2 == 0) return 0;   // collinear: no apex
                if (o1 * o2 > 0 || o3 * o4 > 0) return 0;
                return a == c || a == d || b == c || b == d ? 1 : 2;
            }

            SmallPair PairOf(int a, int c)
            {
                // on the grid the input angles are those of the input segments, not of their snapped chains (the oracle judges the
                // input; a chain bends by up to half a pixel)
                var s1 = CachedOriginOf(a); var s2 = CachedOriginOf(c);
                if (grid != null && s1.AX == s2.AX && s1.AY == s2.AY && s1.BX == s2.BX && s1.BY == s2.BY)
                    return default(SmallPair);
                double d1x = s1.BX - s1.AX, d1y = s1.BY - s1.AY, d2x = s2.BX - s2.AX, d2y = s2.BY - s2.AY;
                // exact axis-aligned parallel (cross == 0) or exact 90 degrees (sin^2 == 1): never a small pair
                if ((d1x == 0 && d2x == 0) || (d1y == 0 && d2y == 0) || (d1x == 0 && d2y == 0) || (d1y == 0 && d2x == 0))
                    return default(SmallPair);
                // fast-reject angles clearly >= 60 deg (sin^2 > 0.76) in the safe normal double range without ScaleB, Sqrt, or dictionary lookup
                double l1sq = d1x * d1x + d1y * d1y, l2sq = d2x * d2x + d2y * d2y;
                if (l1sq > 1e-140 && l2sq > 1e-140 && l1sq < 1e140 && l2sq < 1e140) {
                    double cr = d1x * d2y - d1y * d2x;
                    if (cr * cr > 0.76 * (l1sq * l2sq)) return default(SmallPair);
                }
                long key = ((long)a << 32) | (uint)c;
                if (smallPairs.TryGetValue(key, out var pair)) return pair;
                pair = new SmallPair();
                // all in a common scale by a power of two (no underflow at small magnitudes, the same bits at any 2^k)
                double ox = s2.AX - s1.AX, oy = s2.AY - s1.AY;
                int ex = Math.Max(ScaleOf(d1x, d1y, d2x, d2y), ScaleOf(ox, oy, 0, 0));
                d1x = ExactPoint3.ScaleB(d1x, -ex); d1y = ExactPoint3.ScaleB(d1y, -ex); d2x = ExactPoint3.ScaleB(d2x, -ex); d2y = ExactPoint3.ScaleB(d2y, -ex);
                ox = ExactPoint3.ScaleB(ox, -ex); oy = ExactPoint3.ScaleB(oy, -ex);
                double cross = d1x * d2y - d1y * d2x, l1 = Math.Sqrt(d1x * d1x + d1y * d1y), l2 = Math.Sqrt(d2x * d2x + d2y * d2y);
                if (Math.Abs(cross) > 0 && l1 > 0 && l2 > 0) {
                    double sin = Math.Abs(cross) / (l1 * l2);
                    // small means strictly below 60 degrees (SmallPairSin2) by the oracle's slack 2^-30 on sin^2 (its AngleBound), and by 2^-40 more for
                    // the rounding of sin^2 here (about 20 units of 2^-53 by the error analysis; 200k random pairs: at most 2.75): never
                    // small where the oracle would not excuse the triangle. 2^-40 = 8192 units is a proven margin, which no mutation test
                    // can pin. Known limit: a segment about 2^1000 times shorter than the other has a subnormal scaled direction, and the
                    // bound no longer holds. A relative 1e-9 (2.5e-10 at 30 degrees) was more lenient than the oracle's 9.3e-10, and
                    // triangles at an input angle just below the bound were kept without the oracle's excuse (found by review of the
                    // small-angle design)
                    if (sin * sin < SmallPairSin2 - SmallAngleSlack) {
                        // where the lines meet
                        double t1 = (ox * d2y - oy * d2x) / cross;
                        double t2 = (ox * d1y - oy * d1x) / cross;
                        // for ApexExempt (which excuses no triangle): the closed segments meet, decided exactly (the oracle's t in
                        // [0, 1]); the test in doubles below misses a shared endpoint when t rounds to 1 + eps
                        int kind = MeetKind(s1, s2);
                        // off the grid an end within the tolerance of the other segment is a vertex of its chain (O11, InsertPiece and
                        // MergeNearPoints), so the chains meet there, at that end, although the input segments miss each other by a
                        // rounding: a T-junction rotated or scaled into doubles is one (#664: an end 4e-17 beside the other segment, no
                        // exemption, a cascade along the whole pair to the Steiner limit). The oracle's small-input-angle excuse takes
                        // the same end as the apex, within its tube (twice this tolerance)
                        bool nearMeet = false;
                        Vector2d nearEnd = default(Vector2d);
                        if (kind == 0 && grid == null && b.EndWithinTolerance(s1, s2, out nearEnd)) { kind = 2; nearMeet = true; }
                        var apex = nearMeet ? new Vector2d(ExactPoint3.ScaleB(nearEnd.x - s1.AX, -ex), ExactPoint3.ScaleB(nearEnd.y - s1.AY, -ex))
                            : new Vector2d(t1 * d1x, t1 * d1y);
                        if (kind > 0) {
                            pair.Meets = true; pair.Kind = kind; pair.Scale = ex;
                            pair.From = new Vector2d(s1.AX, s1.AY); pair.Apex = apex;
                        }
                        // for SpansSmallAngle: the apex is on both segments, an input angle, not two lines that would meet far away
                        // (slightly stricter than the oracle's exact test, so that rounding never exempts what it would not); or the
                        // chains meet at an end within the tolerance
                        if (nearMeet || !(t1 < 1e-12 && t1 != 0 || t1 > 1 || t2 < 1e-12 && t2 != 0 || t2 > 1 || t1 < 0 || t2 < 0)) {
                            pair.Small = true; pair.Scale = ex;
                            pair.From = new Vector2d(s1.AX, s1.AY); pair.Apex = apex;
                        }
                    }
                }
                smallPairs.Add(key, pair);
                return pair;
            }

            /// <summary>
            /// sources a and c make a small input angle (strict: Small, otherwise Meets), and p and q lie at distances from its apex within a
            /// factor of 1.5 of each other (2.24 on the squares; the oracle's SpansSmallInputAngle allows 1.5), on the same side of it
            /// </summary>
            bool NearSmallAngle(int a, int c, Vector2d P, Vector2d Qv, bool strict = true)
            {
                var pair = PairOf(a, c);
                if (!(strict ? pair.Small : pair.Meets)) return false;
                // p, q and the apex relative to s1's start, in the common scale
                var Pl = ScaleB(P - pair.From, -pair.Scale) - pair.Apex; var Ql = ScaleB(Qv - pair.From, -pair.Scale) - pair.Apex;
                double rp = Pl.LengthSquared, rq = Ql.LengthSquared;
                if (!(rp > 0) || !(rq > 0) || rp > 2.24 * rq || rq > 2.24 * rp) return false;
                // and p, q lie on the same side of the apex along their lines
                return Pl.Dot(Ql) > 0;
            }

            /// <summary> the input segment a snapped source comes from, as a source with its coordinates (itself if unknown) </summary>
            ConstrainedDelaunayMesh2.Source OriginOf(ConstrainedDelaunayMesh2.Source s)
            {
                if (!snap.TryOrigin(new Vector2d(s.AX, s.AY), new Vector2d(s.BX, s.BY), out var o)) return s;
                s.AX = o.a.x; s.AY = o.a.y; s.BX = o.b.x; s.BY = o.b.y;
                return s;
            }

            bool VertexHasSource(int v, int targetSrc)
            {
                int state = EnsureVertSrc(v);
                if (state == -1) return false;
                if (state >= 1) return state - 1 == targetSrc;
                return vertSrcLists[v].Contains(targetSrc);
            }

            long TriangleKey(int t)
            {
                int a = k.V[3 * t], c = k.V[3 * t + 1], d = k.V[3 * t + 2];
                // the triangle's vertex set, order-free, in 64 bits (collisions only make a triangle exempt that is not)
                ulong h = (ulong)Math.Min(a, Math.Min(c, d)) * 0x9E3779B97F4A7C15UL ^ (ulong)Math.Max(a, Math.Max(c, d)) * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(a + c + d);
                return (long)h;
            }

            // ------------------------------------------------------------ splitting

            /// <summary> the circumcentre of t, or false if it cannot be computed in doubles </summary>
            bool Circumcentre(int t, out Vector2d c)
            {
                var a = Local(t, out var p, out var q, out int ex);
                double bx = p.x, by = p.y, cx = q.x, cy = q.y;
                double d = 2 * (bx * cy - by * cx);
                double b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
                double ux = (cy * b2 - by * c2) / d, uy = (bx * c2 - cx * b2) / d;
                c = new Vector2d(a.x + ExactPoint3.ScaleB(ux, ex), a.y + ExactPoint3.ScaleB(uy, ex));
                return d != 0 && !double.IsNaN(c.x) && !double.IsNaN(c.y) && !double.IsInfinity(c.x) && !double.IsInfinity(c.y)
                    && Math.Abs(c.x) <= DelaunayMesh2.CoordinateLimit && Math.Abs(c.y) <= DelaunayMesh2.CoordinateLimit;
            }

            /// <summary> the off-centre of t (<see cref="OffCentre(Vector2d, Vector2d, Vector2d, double, out Vector2d)"/>), for a triangle
            /// bad by its angle only: one bad by size alone, or whose small angle is forced by the input (O3, a small input angle), takes
            /// its circumcentre, which halves it (review: such a needle under an area bound got off-centres, which only shave it) </summary>
            bool OffCentre(int t, out Vector2d c)
            {
                c = default(Vector2d);
                if (!offCentres || double.IsInfinity(halfCot) || !BadByAngle(t)) return false;
                return OffCentre(k.Point(k.V[3 * t]), k.Point(k.V[3 * t + 1]), k.Point(k.V[3 * t + 2]), halfCot, out c);
            }

            /// <summary> cot(theta / 2) of an angle theta given by sin^2 theta, from square roots only (no Tan: its last bit may differ by
            /// runtime): (1 + cos theta) / sin theta; infinite for 0 </summary>
            internal static double HalfCot(double sin2) => sin2 > 0 ? (1 + Math.Sqrt(1 - sin2)) / Math.Sqrt(sin2) : double.PositiveInfinity;

            /// <summary>
            /// The off-centre of triangle abc (Ungor 2004): on the perpendicular bisector of the shortest edge pq, on the side of the
            /// circumcentre, where the triangle of pq and the point has the angle bound theta at the point: |pq| cot(theta / 2) / 2 from the
            /// midpoint of pq. False if the circumcentre is not farther than that (it is then the point to insert) or nothing can be
            /// computed in doubles. Computed in the triangle's frame scaled by a power of two (<see cref="Local"/>): an input scaled by
            /// 2^k gives the point scaled by 2^k, bit for bit
            /// </summary>
            internal static bool OffCentre(Vector2d a, Vector2d b, Vector2d c, double halfCot, out Vector2d point)
            {
                point = default(Vector2d);
                var d1 = b - a; var d2 = c - a;
                int ex = ScaleOf(d1.x, d1.y, d2.x, d2.y);
                var p1 = ScaleB(d1, -ex); var p2 = ScaleB(d2, -ex);
                double d = 2 * (p1.x * p2.y - p1.y * p2.x);
                if (d == 0) return false;
                double b2 = p1.LengthSquared, c2 = p2.LengthSquared;
                var u = new Vector2d((p2.y * b2 - p1.y * c2) / d, (p1.x * c2 - p2.x * b2) / d);
                // the shortest edge, opposite corner j (ties go to the first)
                int j = 0; double best = double.MaxValue;
                for (int i = 0; i < 3; ++i) {
                    double l2 = (Corner(i + 2, p1, p2) - Corner(i + 1, p1, p2)).LengthSquared;
                    if (l2 < best) { best = l2; j = i; }
                }
                var m = (Corner(j + 1, p1, p2) + Corner(j + 2, p1, p2)) * 0.5;
                double off = Math.Sqrt(best) * 0.5 * halfCot, dist = (u - m).Length;
                if (!(dist > off) || double.IsInfinity(dist)) return false;
                var o = m + (u - m) * (off / dist);
                point = new Vector2d(a.x + ExactPoint3.ScaleB(o.x, ex), a.y + ExactPoint3.ScaleB(o.y, ex));
                return !double.IsNaN(point.x) && !double.IsNaN(point.y) && !double.IsInfinity(point.x) && !double.IsInfinity(point.y);
            }

            readonly Stack<ConstrainedDelaunayMesh2.Builder.Piece> pendingPieces = new Stack<ConstrainedDelaunayMesh2.Builder.Piece>();
            // (buffers of BestCandidate and Score, reused: one refiner runs on one thread)
            readonly List<Vector2d> candidateBuffer = new List<Vector2d>();
            readonly List<Vector2d> seenBuffer = new List<Vector2d>();
            readonly List<int> cavityBuffer = new List<int>();
            readonly Stack<int> stackBuffer = new Stack<int>();
            readonly List<int> boundaryBuffer = new List<int>();
            // marks by triangle slot with a generation instead of sets: a set grown by one large cavity zeroes all its buckets on every
            // clear (profiled: most of the choice's time). cavityMark[t] == cavityGen: t is in the cavity being built; badMark[t] ==
            // badGen: badValue[t] is t's BadByAngle in this choice (the candidates' cavities overlap, the mesh does not change meanwhile)
            int[] cavityMark = new int[0], badMark = new int[0];
            bool[] badValue = new bool[0];
            int cavityGen, badGen;

            static int NextGeneration(ref int gen, int[] marks)
            {
                if (gen == int.MaxValue) { Array.Clear(marks, 0, marks.Length); gen = 0; }
                return ++gen;
            }

            void EnsureMarks()
            {
                int n = k.TriangleSlots;
                if (cavityMark.Length >= n) return;
                int m = Math.Max(n, 2 * cavityMark.Length);
                Array.Resize(ref cavityMark, m); Array.Resize(ref badMark, m); Array.Resize(ref badValue, m);
            }

            // the circumcentre's pixel centre of the triangle being split, once per split (the choice needs it as its default point)
            bool ccPixelKnown, ccPixelOk;
            Vector2d ccPixel;

            bool CircumcentrePixel(int t, out Vector2d c)
            {
                if (!ccPixelKnown) {
                    ccPixelOk = grid.CircumcentrePixelCentre(k.Point(k.V[3 * t]), k.Point(k.V[3 * t + 1]), k.Point(k.V[3 * t + 2]), out ccPixel);
                    ccPixelKnown = true;
                }
                c = ccPixel;
                return ccPixelOk;
            }

            /// <summary> the number of candidates on the bisector besides the default point and the circumcentre </summary>
            const int BisectorCandidates = 6;

            /// <summary>
            /// The split point of a triangle t bad by its angle, chosen among candidates: the default point (the off-centre if there is
            /// one, else the circumcentre) and the candidates in the petal of t's shortest edge pq (<see cref="PetalCandidates"/>; grading
            /// step 2). With <see cref="PetalForBenchmarks"/> off, step 1's candidates on the perpendicular bisector of pq instead: the
            /// circumcentre and six points evenly from the nearer of the off-centre and the circumcentre to 1.3 times the circumcentre's
            /// distance from the midpoint of pq (from the circumcentre with off-centres switched off). On the grid the
            /// default point is the pixel centre refinement inserts without the choice, the others are rounded to their pixel centres. A candidate
            /// counts only where it would be inserted as it is: reached from t without crossing a constraint, encroaching on no
            /// subsegment, with t in its cavity, and on the grid with no constraint across its pixel. Of those the one wins that removes
            /// the most triangles bad by their angle (in its cavity) less those it makes (in the fan of new triangles), ties to the larger
            /// insertion radius (the distance to the nearest vertex of the fan), then to the earlier candidate. The fan's count takes the
            /// angle bound only (a new triangle at a small input angle counts as bad although refinement would leave it): it skews the
            /// score, not the mesh. When the default point wins, nothing is chosen.
            ///
            /// The floor: a candidate's insertion radius must be at least the default point's, so every point inserted is at least as far
            /// from the mesh as the point refinement would insert without the choice, and the insertion radius argument of termination
            /// (Ruppert 1995; Shewchuk 2002; Ungor 2004 for off-centres) holds as for the default point. When the default point itself
            /// does not count (it is blocked, encroaches or lies in a constraint's pixel), nothing is chosen: refinement goes on as without
            /// the choice (it splits the subsegment, or falls back to the circumcentre). Choosing among several points is the idea of
            /// Erten and Ungor 2007 (locally optimal Steiner points, SGP 2007), with step 1's score instead of their farthest point
            /// (MESHING2D_GRADING.md 4.3.1).
            /// </summary>
            bool BestCandidate(int t, Vector2d cc, bool off, Vector2d oc, out Vector2d picked, out int bestAt, out bool verified)
            {
                picked = default(Vector2d);
                bestAt = -1;
                verified = false;
                if (!BadByAngle(t)) return false;
                // the frame of Local: t's first vertex at the origin, scaled by a power of two to unit size, so the candidates and the scores
                // of an input scaled by 2^k are the same bit for bit
                var a0 = Local(t, out var q0, out var r0, out int ex);
                int j = 0; double shortest = double.MaxValue;
                for (int i = 0; i < 3; ++i) { double l = (Corner(i + 2, q0, r0) - Corner(i + 1, q0, r0)).LengthSquared; if (l < shortest) { shortest = l; j = i; } }
                Vector2d m = (Corner(j + 1, q0, r0) + Corner(j + 2, q0, r0)) * 0.5;
                Vector2d ccLocal = ScaleB(cc - a0, -ex);
                double dcc = (ccLocal - m).Length;
                if (!(dcc > 0) || double.IsInfinity(dcc)) return false;
                Vector2d dir = (ccLocal - m) / dcc;
                // (with off-centres switched off the candidates start at the circumcentre)
                double dOff = !offCentres || double.IsInfinity(halfCot) ? dcc : Math.Sqrt(shortest) * 0.5 * halfCot;
                double lo = Math.Min(dOff, dcc), hi = dcc * 1.3;
                // the default point exactly as refinement inserts it without the choice: on the grid the off-centre's pixel centre, or the
                // circumcentre's decided exactly (not the rounded double circumcentre: review)
                Vector2d dflt = off ? oc : cc;
                if (grid != null) {
                    if (off) dflt = grid.Round(oc);
                    else if (!CircumcentrePixel(t, out dflt)) return false;
                }
                var candidates = candidateBuffer; candidates.Clear();
                candidates.Add(dflt);
                if (petal) PetalCandidates(t, a0, ex, m, dir, Math.Sqrt(shortest), candidates);
                else {
                    candidates.Add(cc);
                    for (int i = 0; i < BisectorCandidates; ++i) {
                        var l = m + dir * (lo + (hi - lo) * i / (BisectorCandidates - 1));
                        candidates.Add(new Vector2d(a0.x + ExactPoint3.ScaleB(l.x, ex), a0.y + ExactPoint3.ScaleB(l.y, ex)));
                    }
                }
                double floor = -1, bestRadius = -1; int bestScore = int.MinValue, best = -1;
                var seen = seenBuffer; seen.Clear();
                EnsureMarks();
                NextGeneration(ref badGen, badMark);
                for (int i = 0; i < candidates.Count; ++i) {
                    var p = candidates[i];
                    // (finite and in range before rounding: a far candidate's pixel index does not fit the grid's integers; review)
                    if (!(i == 0 ? Usable(p) : RoundableOnGrid(grid, p))) {
                        if (i == 0) return false;
                        continue;
                    }
                    if (grid != null && i > 0) p = grid.Round(p);
                    if (seen.Contains(p)) continue;
                    seen.Add(p);
                    // (the checks that only refuse, the encroachment and the pixel, run only for a candidate that would win: the same
                    // winner, without their cost for the others)
                    if (!Score(t, p, ex, bestScore, out int at, out int score, out double radius)) {
                        if (i == 0) return false;
                        continue;
                    }
                    if (i == 0) floor = radius;
                    if (radius < floor) continue;
                    if (!(score > bestScore || (score == bestScore && radius > bestRadius))) continue;
                    if (!Insertable(at, p)) {
                        if (i == 0) return false;
                        continue;
                    }
                    // (a point other than the default exactly on a constrained edge is not chosen: EncroachedByPoint skips locked and
                    // unsplittable edges, so nothing else would refuse it there; review)
                    if (i > 0 && OnConstrainedEdge(at, p)) continue;
                    bestScore = score; bestRadius = radius; picked = p; best = i; bestAt = at;
                }
                if (PickedForTests != null) PickedForTests(floor, bestRadius, best > 0, picked);
                verified = best >= 0;
                // the default point winning is no choice: refinement goes on as without it (the same point, counted as before)
                return best > 0;
            }

            /// <summary> the arc points of the petal on each side of its far end (<see cref="PetalCandidates"/>) </summary>
            const int PetalArcPoints = 3;
            /// <summary> at most this many triangles near t are searched for circumcentres in the petal </summary>
            const int PetalSearch = 64;
            readonly Queue<int> petalQueue = new Queue<int>();
            int[] petalMark = new int[0];
            int petalGen;

            /// <summary>
            /// The candidates of the choice besides the default point (<see cref="BestCandidate"/>), in the petal of t's shortest edge pq
            /// (Erten and Ungor 2007): the disk through p and q from which pq is seen under the angle bound theta or more, on t's side of
            /// pq. It lies in t's circumdisk, and its far end on the bisector is the off-centre. Their point is the petal's point farthest
            /// from every vertex, at a Voronoi vertex inside the petal or on its boundary; here the candidates are where it can lie, and
            /// step 1's score decides among them (measured better than the farthest point: MESHING2D_GRADING.md 4.3.1):
            /// - the circumcentres (Voronoi vertices) of the triangles reached from t across unconstrained edges whose circumdisks meet the
            ///   petal, at most <see cref="PetalSearch"/> of them, that lie inside it;
            /// - seven points of its boundary arc: the far end and three on each side, by the half-angle parameter s = tan(psi / 2) of
            ///   the angle psi from the bisector at the petal's centre, s = cot(theta / 2) (i / 4) |i / 4| for i = -3 ... 3, spaced
            ///   quadratically: 0 at the far end, and cot(theta / 2) = <see cref="HalfCot"/> would be p and q. Rational in s: no trigonometric function (whose last bit
            ///   may differ by runtime); the quadratic spacing puts more points near the far end (measured better than linear).
            /// In t's frame of <see cref="Local"/> (an input scaled by 2^k gives the candidates scaled by 2^k, bit for bit), returned in
            /// the mesh's coordinates
            /// </summary>
            void PetalCandidates(int t, Vector2d a0, int ex, Vector2d m, Vector2d dir, double len, List<Vector2d> candidates)
            {
                double sinT = Math.Sqrt(sin2Min), cosT = Math.Sqrt(1 - sin2Min);
                if (!(sinT > 0) || double.IsInfinity(halfCot)) return;
                double radius = 0.5 * len / sinT;
                var centre = m + dir * (0.5 * len * cosT / sinT);
                var normal = new Vector2d(-dir.y, dir.x);
                Vector2d Out(Vector2d l) => new Vector2d(a0.x + ExactPoint3.ScaleB(l.x, ex), a0.y + ExactPoint3.ScaleB(l.y, ex));
                const int arc = PetalArcPoints + 1;
                for (int i = -arc + 1; i < arc; ++i) {
                    double f = (double)i / arc, s = halfCot * f * Math.Abs(f), d = 1 + s * s;
                    candidates.Add(Out(centre + (dir * ((1 - s * s) / d) + normal * (2 * s / d)) * radius));
                }
                // the Voronoi vertices near t: breadth first across unconstrained edges, through triangles whose circumdisks meet the petal
                if (petalMark.Length < k.TriangleSlots) Array.Resize(ref petalMark, Math.Max(k.TriangleSlots, 2 * petalMark.Length));
                int gen = NextGeneration(ref petalGen, petalMark);
                var queue = petalQueue; queue.Clear();
                queue.Enqueue(t); petalMark[t] = gen;
                int budget = PetalSearch;
                while (queue.Count > 0 && budget-- > 0) {
                    int u = queue.Dequeue();
                    if (!Circumcentre(u, out var cu)) continue;
                    var lu = ScaleB(cu - a0, -ex);
                    var corner = ScaleB(k.Point(k.V[3 * u]) - a0, -ex);
                    double ru = (corner - lu).Length, dc = (lu - centre).Length;
                    if (u != t && !(dc < radius + ru)) continue;
                    if (dc <= radius && (lu - m).Dot(dir) > 0) candidates.Add(Out(lu));
                    for (int e = 3 * u; e < 3 * u + 3; ++e) {
                        int w = k.H[e] / 3;
                        if (k.Seg[e] >= 0 || petalMark[w] == gen || k.IsGhost(w) || !InDomain(w)) continue;
                        petalMark[w] = gen;
                        queue.Enqueue(w);
                    }
                }
            }

            /// <summary>
            /// The score of inserting p for triangle t (<see cref="BestCandidate"/>): the triangles of the domain bad by their angle in p's
            /// cavity less the triangles of its fan below the angle bound, and p's insertion radius squared (in the frame scaled by 2^-ex).
            /// False if p cannot be reached from t without crossing a constraint, or t is not in its cavity, or it removes fewer bad
            /// triangles than toBeat (it cannot win: its score is at most that count); the other refusals are
            /// <see cref="Insertable"/>. at: the triangle that holds p
            /// </summary>
            bool Score(int t, Vector2d p, int ex, int toBeat, out int at, out int score, out double radius)
            {
                score = 0; radius = 0;
                at = Walk(t, p, out int blocked);
                if (blocked >= 0) return false;
                if (!InCircle(at, p)) return false;
                // the cavity: the triangles whose circumcircle holds p, connected across unconstrained edges (as the insertion finds it)
                int gen = NextGeneration(ref cavityGen, cavityMark);
                var cavity = cavityBuffer; cavity.Clear(); cavity.Add(at); cavityMark[at] = gen;
                var stack = stackBuffer; stack.Clear();
                stack.Push(at);
                var boundary = boundaryBuffer; boundary.Clear();
                while (stack.Count > 0) {
                    int u = stack.Pop();
                    for (int e = 3 * u; e < 3 * u + 3; ++e) {
                        int w = k.H[e] / 3;
                        if (cavityMark[w] == gen) continue;
                        if (k.Seg[e] < 0 && !k.IsGhost(w) && InCircle(w, p)) { cavity.Add(w); cavityMark[w] = gen; stack.Push(w); }
                        else boundary.Add(e);
                    }
                }
                if (cavityMark[t] != gen) return false;
                int destroyed = 0, created = 0;
                for (int ci = 0; ci < cavity.Count; ++ci) {
                    int u = cavity[ci];
                    if (!InDomain(u)) continue;
                    // (the candidates' cavities overlap: each triangle judged once per choice; the mesh does not change during it)
                    if (badMark[u] != badGen) { badValue[u] = BadByAnyAngle(u); badMark[u] = badGen; }
                    else if (CheckScoresForTests && badValue[u] != BadByAnyAngle(u)) throw new InvalidOperationException("stale angle test of triangle " + u + " in a choice");
                    if (badValue[u]) ++destroyed;
                }
                // (a bound: the score is at most the triangles removed, so a candidate that removes fewer than the best score so far
                // cannot win, whatever its fan; refused here without the fan's angles. The same winner: BestCandidate only takes a
                // score above the best, or equal with a larger radius. The default point, scored first, meets int.MinValue)
                if (destroyed < toBeat && !ScoreBoundOffForTests) return false;
                double nearest = double.MaxValue;
                for (int bi = 0; bi < boundary.Count; ++bi) {
                    int e = boundary[bi];
                    // the new triangle of p and the boundary edge, in the frame scaled by 2^-ex around p
                    var u = ScaleB(k.Point(k.V[e]) - p, -ex); var w = ScaleB(k.Point(k.V[Next(e)]) - p, -ex);
                    double lu = u.LengthSquared, lw = w.LengthSquared, luw = (w - u).LengthSquared;
                    double area2 = u.x * w.y - u.y * w.x, a2 = area2 * area2;
                    double s2 = Math.Min(a2 / (lu * lw), Math.Min(a2 / (lu * luw), a2 / (lw * luw)));
                    if (s2 < sin2Min && destroyed - ++created < toBeat && !ScoreBoundOffForTests) return false;
                    nearest = Math.Min(nearest, Math.Min(lu, lw));
                }
                score = destroyed - created;
                radius = nearest;
                return true;
            }

            /// <summary> p (in triangle at) encroaches on no subsegment, and on the grid no constraint crosses its pixel: refinement would
            /// insert it as it is (<see cref="SplitTriangle"/>) </summary>
            bool Insertable(int at, Vector2d p) => !HasEncroachedByPoint(at, p) && !(grid != null && ConstraintInPixel(at, p));

            static bool Usable(Vector2d p) => !double.IsNaN(p.x) && !double.IsNaN(p.y)
                && Math.Abs(p.x) <= DelaunayMesh2.CoordinateLimit && Math.Abs(p.y) <= DelaunayMesh2.CoordinateLimit;

            /// <summary> p is finite, within the coordinate limit and, on a grid, within 2^52 pixels (2^51 in decimal mode) of the origin in each coordinate
            /// (the bound <see cref="SnapGrid.CircumcentrePixelCentre"/> keeps: the pixel index fits the grid's integers and Pixel(Centre(k)) == k holds) </summary>
            internal static bool RoundableOnGrid(SnapGrid grid, Vector2d p)
            {
                if (!Usable(p)) return false;
                if (grid == null) return true;
                double limit = grid.DecimalScale > 0 ? 2251799813685248.0 : 4503599627370496.0;   // 2^51 decimal, 2^52 binary
                return Math.Abs(p.x) / grid.W < limit && Math.Abs(p.y) / grid.W < limit;
            }

            /// <summary> p lies on a constrained edge of triangle at (which holds it) </summary>
            bool OnConstrainedEdge(int at, Vector2d p)
            {
                for (int e = 3 * at; e < 3 * at + 3; ++e)
                    if (k.Seg[e] >= 0 && ExactPredicates.Orient2d(k.Point(k.V[e]), k.Point(k.V[Next(e)]), p) == 0) return true;
                return false;
            }

            /// <summary> a locked constrained edge of triangle at on whose open segment p lies, or -1 </summary>
            int LockedEdgeAt(int at, Vector2d p)
            {
                for (int e = 3 * at; e < 3 * at + 3; ++e) {
                    if (k.Seg[e] < 0 || !Locked(e)) continue;
                    var u = k.Point(k.V[e]); var w = k.Point(k.V[Next(e)]);
                    if (p != u && p != w && ExactPredicates.Orient2d(u, w, p) == 0) return e;
                }
                return -1;
            }

            bool InCircle(int t, Vector2d p) => ExactPredicates.InCircle(k.Point(k.V[3 * t]), k.Point(k.V[3 * t + 1]), k.Point(k.V[3 * t + 2]), p) > 0;

            /// <summary>
            /// Fallback split point for a bad triangle t whose default split point walked into or landed on a locked constrained edge (spec O8, O9):
            /// - Bad by area or size function: t's centroid in the scale-free Local frame (strictly inside t, reduces area by 1/3
            ///   without crossing constraints or splitting locked edges; F-25, F-31).
            /// - Bad by angle only: if blocked is one of t's own edges and t is strictly obtuse opposite it, no interior point
            ///   on t's side can improve the angle (inscribed angle theorem), so return false. Otherwise search valid petal candidates
            ///   and bisector pullback points strictly before blocked, requiring insertion radius at least 1.05 * |pq| (B > 1 packing
            ///   floor prevents creeping towards locked segments).
            /// </summary>
            bool TryLockedFallback(int t, int blocked, Vector2d cc, out Vector2d picked, out int at)
            {
                picked = default(Vector2d); at = -1;
                var a0 = Local(t, out var q0, out var r0, out int ex);
                if (BadBySize(t)) {
                    var gLocal = (q0 + r0) * (1.0 / 3.0);
                    var g = new Vector2d(a0.x + ExactPoint3.ScaleB(gLocal.x, ex), a0.y + ExactPoint3.ScaleB(gLocal.y, ex));
                    if (RoundableOnGrid(grid, g)) {
                        if (grid != null) g = grid.Round(g);
                        int gAt = Walk(t, g, out int blk);
                        if (blk < 0 && !OnConstrainedEdge(gAt, g)) {
                            picked = g; at = gAt;
                            return true;
                        }
                    }
                }
                if (!BadByAngle(t)) return false;
                if (blocked / 3 == t && DotSign(k.Point(k.V[blocked]), k.Point(k.V[Next(blocked)]), k.Point(k.V[Next(Next(blocked))])) < 0) return false;
                var corners = new[] { Vector2d.Zero, q0, r0 };
                int j = 0; double shortest = double.MaxValue;
                for (int i = 0; i < 3; ++i) { double l = (corners[(i + 2) % 3] - corners[(i + 1) % 3]).LengthSquared; if (l < shortest) { shortest = l; j = i; } }
                if (!(shortest > 0)) return false;
                Vector2d m = (corners[(j + 1) % 3] + corners[(j + 2) % 3]) * 0.5;
                Vector2d ccLocal = ScaleB(cc - a0, -ex);
                double dcc = (ccLocal - m).Length;
                if (!(dcc > 0) || double.IsInfinity(dcc)) return false;
                Vector2d dir = (ccLocal - m) / dcc;
                var candidates = candidateBuffer; candidates.Clear();
                var mWorld = new Vector2d(a0.x + ExactPoint3.ScaleB(m.x, ex), a0.y + ExactPoint3.ScaleB(m.y, ex));
                var buRaw = k.Point(k.V[blocked]) - mWorld;
                var edgeRaw = k.Point(k.V[Next(blocked)]) - k.Point(k.V[blocked]);
                int exBu = ScaleOf(buRaw.x, buRaw.y, 0, 0), exEdge = ScaleOf(edgeRaw.x, edgeRaw.y, 0, 0);
                Vector2d buUnit = ScaleB(buRaw, -exBu), edgeUnit = ScaleB(edgeRaw, -exEdge);
                double denom = dir.x * edgeUnit.y - dir.y * edgeUnit.x;
                if (Math.Abs(denom) > 0) {
                    double tHit = ExactPoint3.ScaleB((buUnit.x * edgeUnit.y - buUnit.y * edgeUnit.x) / denom, exBu - ex);
                    if (tHit > 0 && tHit <= dcc * (1 + 1e-12)) {
                        double tSpan = Math.Min(tHit, dcc);
                        foreach (double frac in new[] { 0.5, 0.75, 0.875 }) {
                            var l = m + dir * (tSpan * frac);
                            candidates.Add(new Vector2d(a0.x + ExactPoint3.ScaleB(l.x, ex), a0.y + ExactPoint3.ScaleB(l.y, ex)));
                        }
                    }
                }
                if (petal) PetalCandidates(t, a0, ex, m, dir, Math.Sqrt(shortest), candidates);
                double floor = shortest * (1.05 * 1.05), bestRadius = -1;
                int bestScore = int.MinValue;
                bool found = false;
                var seen = seenBuffer; seen.Clear();
                EnsureMarks();
                NextGeneration(ref badGen, badMark);
                for (int i = 0; i < candidates.Count; ++i) {
                    var p = candidates[i];
                    if (!RoundableOnGrid(grid, p)) continue;
                    if (grid != null) p = grid.Round(p);
                    if (seen.Contains(p)) continue;
                    seen.Add(p);
                    if (!Score(t, p, ex, bestScore, out int candAt, out int score, out double radius)) continue;
                    if (radius < floor) continue;
                    if (!(score > bestScore || (score == bestScore && radius > bestRadius))) continue;
                    if (!Insertable(candAt, p) || OnConstrainedEdge(candAt, p)) continue;
                    bestScore = score; bestRadius = radius; picked = p; at = candAt; found = true;
                }
                return found;
            }

            ConstrainedTriangulation2Result SplitTriangle(int t, bool tryOffCentre = true)
            {
                if (inserted >= limit) { b.SteinerLimitReached = true; return null; }
                if (!Circumcentre(t, out var cc)) { exempt.Add(TriangleKey(t)); Note(10); return null; }
                var c = cc;
                // on the grid the point is the centre of the circumcentre's pixel, decided exactly (rounded at insertion, never moved later)
                Vector2d oc = default(Vector2d);
                bool off = tryOffCentre && OffCentre(t, out oc);
                ccPixelKnown = false;
                // (a chosen point takes the path of an off-centre: rounded again, a no-op, and if the kernel refuses it after all, the
                // triangle is tried once more without the choice; counted apart)
                bool chosen = false;
                bool verified = false;
                int bestAt = -1;
                Vector2d picked = default(Vector2d);
                if (bestCandidate && tryOffCentre && (!hasMax || BadByAngle(t)) && BestCandidate(t, c, off, oc, out picked, out bestAt, out verified)) { off = true; oc = picked; chosen = true; }
                // a triangle bad by its largest angle only: a point on the Voronoi edges near it whose whole cavity meets both angle
                // bounds, if there is one (MaxAngleCandidate); refused later, the triangle is tried again with the circumcentre
                bool voronoi = false;
                // (!BadBySize: a triangle too big keeps its point, which the insertion-radius argument covers. Without a size function
                // the size refinement ends before the maximum angle counts and the relocation grows no triangle over the bounds; with
                // one, the fan triangles of a second-phase insertion can be too big and too obtuse at once (review of PR 2,
                // SizeFunction_SizeBadObtuseTriangles_KeepTheCircumcentre))
                if (!chosen && tryOffCentre && hasMax && grid == null && !BadByAngle(t) && !BadBySize(t) && BadByMaxAngle(t) && MaxAngleCandidate(t, cc, out var vx)) { c = vx; off = false; voronoi = true; }
                else if (chosen) c = picked;
                else if (off) c = grid != null ? grid.Round(oc) : oc;
                else if (grid != null && !CircumcentrePixel(t, out c)) { exempt.Add(TriangleKey(t)); Note(10); return null; }
                // walk from t towards c; a constrained edge on the way is split instead (it is encroached, or c is outside)
                // when BestCandidate verified the point, Score already ran Walk(t, c) with blocked < 0 returning bestAt,
                // and Insertable already verified !HasEncroachedByPoint(bestAt, c) and !ConstraintInPixel(bestAt, c).
                // For a non-chosen default winner (best == 0), BestCandidate skips OnConstrainedEdge, so still check LockedEdgeAt.
                int at, blocked;
                if (verified) {
                    at = bestAt;
                    blocked = !chosen && anyLocked ? LockedEdgeAt(at, c) : -1;
                } else {
                    at = Walk(t, c, out blocked);
                    if (blocked < 0 && anyLocked) blocked = LockedEdgeAt(at, c);
                }
                if (blocked >= 0) {
                    if (k.Seg[blocked] < 0) { exempt.Add(TriangleKey(t)); Note(11); return null; }   // (the domain is bounded by constraints: not expected)
                    if (Locked(blocked)) {
                        if (TryLockedFallback(t, blocked, cc, out var fb, out int fbAt)) {
                            c = fb; at = fbAt; off = false; chosen = false; verified = false;
                        } else {
                            exempt.Add(TriangleKey(t)); Note(11); return null;
                        }
                    } else if (unsplittable.Contains(Key(k.V[blocked], k.V[Next(blocked)]))) {
                        exempt.Add(TriangleKey(t)); Note(11); return null;
                    } else {
                        splitCause = 1;
                        // t may survive the split (the new vertex can lie outside its circumcircle): look at it again, as after an
                        // encroachment split (found by lenses on the earcut water corpus input)
                        triangles.Enqueue(t);
                        return SplitSegment(blocked);
                    }
                }
                if (!verified) {
                    // c would encroach a subsegment of its cavity: split those instead (Ruppert; Shewchuk 2002)
                    var encroached = EncroachedByPoint(at, c);
                    if (encroached.Count > 0) {
                        // split one now (the others go to the queue, to be split if still encroached), then try t again
                        int first = encroached[0];
                        for (int i = 1; i < encroached.Count; ++i) segments.Enqueue(Key(k.V[encroached[i]], k.V[Next(encroached[i])]));
                        long key = Key(k.V[first], k.V[Next(first)]), tKey = TriangleKey(t);
                        triangles.Enqueue(t);
                        splitCause = 2;
                        var failure = SplitSegment(first);
                        if (failure != null) return failure;
                        // a piece that cannot be split stays, and t is tried again (it is queued): the encroachment of an unsplittable
                        // subsegment no longer stops its point (EncroachedByPoint skips such pieces), on the grid and off it. Off the grid t was
                        // given up here until the near-contact fan of #542 left a triangle below a T-junction whose off-centre lay in the
                        // diametral circle of an O11-unsplittable piece, a case the oracle's O11 exemptions (a circumcentre behind such a
                        // piece) do not excuse
                        return null;
                    }
                    // (a refused off-centre falls back to the circumcentre's pixel once before t counts as grid-blocked; review)
                    if (grid != null && ConstraintInPixel(at, c)) { if (off) return SplitTriangle(t, false); exempt.Add(TriangleKey(t)); ++GridBlocked; return null; }
                }
                int before = k.VertexCount;
                if (CheckTagsForTests) lastOperation = "circumcentre of triangle " + t + " at (" + c.x.ToString("R") + ", " + c.y.ToString("R") + ")";
                // (the walk above found the triangle that holds c: the kernel's point location starts there instead of at the last
                // insertion, which the worst-first order puts anywhere in the mesh; profiled: 85 steps per location on Herne)
                k.LocateHint(at);
                long walked = k.WalkSteps;
                k.InsertPoint(c.x, c.y);
                WalkStepsForTests += k.WalkSteps - walked; ++LocationsForTests;
                // Stryker disable once Statement: a fit MaxAngleCandidate point is no existing vertex (its fan would have a degenerate
                // triangle, which the fit test refuses), so the kernel does not refuse it; the retry with the circumcentre is a guard only
                if (k.VertexCount == before && voronoi) { k.Dirty.Clear(); return SplitTriangle(t, false); }
                if (k.VertexCount == before) { k.Dirty.Clear(); if (off) return SplitTriangle(t, false); exempt.Add(TriangleKey(t)); if (grid != null) ++GridBlocked; else Note(12); return null; }
                ++inserted;
                if (CountsForBenchmarks != null) { int slot = chosen ? 7 : off ? 4 : 3; if (slot < CountsForBenchmarks.Length) ++CountsForBenchmarks[slot]; }
                if (b.heights != null) b.SetHeightOnReference(k.VertexCount - 1);
                Collect();
                return null;
            }

            /// <summary> at most this many triangles near t are searched for the Voronoi edges of <see cref="MaxAngleCandidate"/> </summary>
            const int MaxAngleSearch = 64;
            /// <summary> points on each Voronoi edge of <see cref="MaxAngleCandidate"/> besides its ends </summary>
            const int MaxAngleEdgeSamples = 7;
            int[] maxAngleMark = new int[0];
            int maxAngleGen;
            readonly List<int> maxAngleTriangles = new List<int>();
            readonly List<Vector2d> maxAngleCentres = new List<Vector2d>(), maxAngleCandidates = new List<Vector2d>();

            /// <summary>
            /// The split point of a triangle t bad by its largest angle only (<see cref="QualityMesh2.MaxAngle"/>; not by its smallest angle,
            /// not by its size: those keep their points, whose insertion radius the termination argument covers), after H. Erten, A.
            /// Ungor, <i>Computing triangulations without small and large angles</i>, ISVD 2009: a point on the Voronoi edges near t whose
            /// whole cavity is fit, instead of the circumcentre, whose cavity often makes new obtuse triangles that need splitting in turn.
            /// The candidates, in a fixed order: the circumcentres of the triangles reached from t across unconstrained edges (breadth first,
            /// at most <see cref="MaxAngleSearch"/>, through triangles whose circumcentres lie within twice t's circumradius of t's
            /// circumcentre) that lie inside t's circumcircle, then <see cref="MaxAngleEdgeSamples"/> evenly spaced points of each Voronoi
            /// edge between two of them (in the order the triangles were reached, each edge once) that lie inside it. A candidate is fit when
            /// it can be reached from t without crossing a constraint, t lies in its cavity, every new triangle of its cavity is positively
            /// oriented (exact), at least <see cref="QualityMesh2.MinAngle"/> (refinement's test, but stricter than refinement: without the
            /// exemptions for small angles the input forces) and at most <see cref="QualityMesh2.MaxAngle"/> (the exact predicate),
            /// and it encroaches no subsegment (<see cref="Insertable"/>). Of the fit candidates the one farthest from the vertices of its
            /// fan wins (Score's insertion radius, in t's frame scaled by a power of two), ties to the earlier. False if none is fit: the
            /// circumcentre then. Lists and mark arrays only (no hash iteration): deterministic; the distance tests in t's frame scaled by a
            /// power of two, so an input scaled by 2^k gives the same candidates scaled by 2^k. Not on the snap grid. Termination stays measured (Q3: the corollary bound only).
            /// </summary>
            bool MaxAngleCandidate(int t, Vector2d cc, out Vector2d best)
            {
                best = default(Vector2d);
                // the distance tests in t's frame of Local (scaled by 2^-ex around cc): squared world lengths would underflow on a
                // small input and change the result with the scale (review of #1999)
                Local(t, out _, out _, out int ex);
                double r2 = ScaleB(k.Point(k.V[3 * t]) - cc, -ex).LengthSquared;
                if (!(r2 > 0) || double.IsInfinity(r2)) return false;
                bool Within(Vector2d p, double bound) => ScaleB(p - cc, -ex).LengthSquared < bound;
                if (maxAngleMark.Length < k.TriangleSlots) Array.Resize(ref maxAngleMark, Math.Max(k.TriangleSlots, 2 * maxAngleMark.Length));
                // (the mark holds the generation; a triangle's index among the reached ones is found by a scan of at most 64)
                int gen = NextGeneration(ref maxAngleGen, maxAngleMark);
                var tris = maxAngleTriangles; var centres = maxAngleCentres; var cands = maxAngleCandidates;
                tris.Clear(); centres.Clear(); cands.Clear();
                tris.Add(t); centres.Add(cc); maxAngleMark[t] = gen;
                for (int qi = 0; qi < tris.Count && tris.Count < MaxAngleSearch; ++qi) {
                    int u = tris[qi];
                    for (int e = 3 * u; e < 3 * u + 3 && tris.Count < MaxAngleSearch; ++e) {
                        int w = k.H[e] / 3;
                        if (k.Seg[e] >= 0 || maxAngleMark[w] == gen || k.IsGhost(w) || !InDomain(w)) continue;
                        maxAngleMark[w] = gen;
                        if (!Circumcentre(w, out var cw) || !Within(cw, 4 * r2)) continue;
                        tris.Add(w); centres.Add(cw);
                    }
                }
                for (int i = 0; i < tris.Count; ++i) if (Within(centres[i], r2)) cands.Add(centres[i]);
                for (int i = 0; i < tris.Count; ++i) {
                    int u = tris[i];
                    for (int e = 3 * u; e < 3 * u + 3; ++e) {
                        if (k.Seg[e] >= 0) continue;
                        int w = k.H[e] / 3, j = tris.IndexOf(w);
                        if (j <= i) continue;   // (each Voronoi edge once, from the earlier reached of its two triangles)
                        var cu = centres[i]; var cw = centres[j];
                        for (int s = 1; s <= MaxAngleEdgeSamples; ++s) {
                            var x = cu + (cw - cu) * (s / (MaxAngleEdgeSamples + 1.0));
                            if (Within(x, r2)) cands.Add(x);
                        }
                    }
                }
                EnsureMarks();
                NextGeneration(ref badGen, badMark);
                double bestRadius = -1;
                for (int i = 0; i < cands.Count; ++i) {
                    var x = cands[i];
                    if (!Usable(x)) continue;
                    if (!Score(t, x, ex, int.MinValue, out int at, out _, out double radius) || !(radius > bestRadius)) continue;
                    bool fit = true;
                    for (int bi = 0; bi < boundaryBuffer.Count && fit; ++bi) {
                        int e = boundaryBuffer[bi];
                        var pu = k.Point(k.V[e]); var pw = k.Point(k.V[Next(e)]);
                        // (the orientation holds for every candidate Score reached: the cavity of a point is star-shaped from it; a guard,
                        // measured never to decide alone on 360 random inputs and the benchmark, 2026-12-01.) The suppression covers
                        // mutants of two kinds: Statement (the test removed) and Equality "<" for "<=": both equivalent, because x on a
                        // boundary edge (0) makes a triangle with a 180 degree corner, which the MaxAngle test refuses. Stryker cannot
                        // exclude one replacement only: Equality ">" is not equivalent, and the tests of QualityMesh2MaxAngleCandidateTests
                        // kill it (7 fail by hand, gate review of #1999), not this run
                        // Stryker disable once Equality,Statement: see above
                        if (ExactPredicates.Orient2d(pu, pw, x) <= 0) { fit = false; break; }
                        fit = !(options.MinAngle > 0 && TriMinSin2(pu, pw, x) < sin2Min) && !maxRefine.AnyCornerAbove(pu, pw, x);
                    }
                    if (!fit || !Insertable(at, x)) continue;
                    bestRadius = radius; best = x;
                }
                return bestRadius >= 0;
            }

            /// <summary> visibility walk from t to the triangle containing c; blocked is the first constrained edge crossed, or -1 </summary>
            int Walk(int t, Vector2d c, out int blocked)
            {
                blocked = -1;
                int entry = -1;
                long guard = 4L * k.TriangleSlots + 16;
                for (long step = 0; step < guard; ++step) {
                    int moved = -1;
                    for (int j = 0; j < 3; ++j) {
                        int e = 3 * t + (int)((step + j) % 3);
                        if (e == entry) continue;
                        if (ExactPredicates.Orient2d(k.Point(k.V[e]), k.Point(k.V[Next(e)]), c) < 0) { moved = e; break; }
                    }
                    if (moved < 0) return t;
                    if (k.Seg[moved] >= 0) { blocked = moved; return t; }
                    entry = k.H[moved];
                    t = entry / 3;
                    if (k.IsGhost(t) || !InDomain(t)) { blocked = moved; return t; }   // (not reached: the domain is bounded by constraints)
                }
                blocked = -1;
                return t;
            }

            readonly List<int> encResult = new List<int>();
            readonly Stack<int> encStack = new Stack<int>();
            int[] encMark = new int[0];
            int encGen;

            /// <summary> true if c's cavity has at least one unlocked, splittable constrained edge whose diametral circle contains c </summary>
            bool HasEncroachedByPoint(int t0, Vector2d c)
            {
                if (encMark.Length < k.TriangleSlots) Array.Resize(ref encMark, Math.Max(k.TriangleSlots, 2 * encMark.Length));
                int gen = NextGeneration(ref encGen, encMark);
                var stack = encStack; stack.Clear();
                encMark[t0] = gen;
                stack.Push(t0);
                while (stack.Count > 0) {
                    int t = stack.Pop();
                    for (int j = 0; j < 3; ++j) {
                        int e = 3 * t + j;
                        if (k.Seg[e] >= 0) {
                            if (!Locked(e) && !unsplittable.Contains(Key(k.V[e], k.V[Next(e)])) && EncroachesOn(k.Point(k.V[e]), k.Point(k.V[Next(e)]), c)) return true;
                            continue;
                        }
                        int t2 = k.H[e] / 3;
                        if (k.IsGhost(t2) || encMark[t2] == gen) continue;
                        var p = k.Point(k.V[3 * t2]); var q = k.Point(k.V[3 * t2 + 1]); var r = k.Point(k.V[3 * t2 + 2]);
                        if (ExactPredicates.InCircle(p, q, r, c) > 0) { encMark[t2] = gen; stack.Push(t2); }
                    }
                }
                return false;
            }

            /// <summary> the unlocked constrained edges on the boundary of c's cavity whose diametral circle contains c (reused buffer; consumed before next call) </summary>
            List<int> EncroachedByPoint(int t0, Vector2d c)
            {
                var result = encResult; result.Clear();
                if (encMark.Length < k.TriangleSlots) Array.Resize(ref encMark, Math.Max(k.TriangleSlots, 2 * encMark.Length));
                int gen = NextGeneration(ref encGen, encMark);
                var stack = encStack; stack.Clear();
                encMark[t0] = gen;
                stack.Push(t0);
                while (stack.Count > 0) {
                    int t = stack.Pop();
                    for (int j = 0; j < 3; ++j) {
                        int e = 3 * t + j;
                        if (k.Seg[e] >= 0) {
                            if (!Locked(e) && !unsplittable.Contains(Key(k.V[e], k.V[Next(e)])) && EncroachesOn(k.Point(k.V[e]), k.Point(k.V[Next(e)]), c)) result.Add(e);
                            continue;
                        }
                        int t2 = k.H[e] / 3;
                        if (k.IsGhost(t2) || encMark[t2] == gen) continue;
                        var p = k.Point(k.V[3 * t2]); var q = k.Point(k.V[3 * t2 + 1]); var r = k.Point(k.V[3 * t2 + 2]);
                        if (ExactPredicates.InCircle(p, q, r, c) > 0) { encMark[t2] = gen; stack.Push(t2); }
                    }
                }
                return result;
            }

            readonly List<int> liftedSourcesBuf = new List<int>();

            /// <summary>
            /// The exponent below which a piece's split point must lie exactly on its source: the piece's larger coordinate difference
            /// (<see cref="ScaleOf"/>) is below 2^-1026. The computed point A + dir * tt is off the line by its last two roundings, each at
            /// most half a unit in the last place of the result: relative to the coordinates in the normal range, but at least half the
            /// subnormal step 2^-1074 below it, whatever the coordinates. From 2^-1026 on that absolute part is at most 2^-49 of the piece,
            /// so the error is as small against the piece as a relative rounding; below, at 2^-1054 say, it is 2^-21 of it and the point
            /// lies visibly off the segment. (A piece below 2^-1026 between normal coordinates near 2^-1000, whose rounding is relative to
            /// the coordinates, is refused too: conservative, the mesh stays valid, only its refinement there is weaker.)
            /// </summary>
            internal const int MinRoundedSplitExponent = -1026;

            /// <summary> p lies exactly on segment ab (the piece's source), strictly between u and w (the piece's ends, on ab or rounded
            /// next to it at a crossing) along the coordinate in which they differ most; comparisons and exact predicates only, no products
            /// that could underflow </summary>
            internal static bool ExactlyWithin(Vector2d a, Vector2d b, Vector2d u, Vector2d w, Vector2d p)
            {
                if (ExactPredicates.Orient2d(a, b, p) != 0) return false;
                return Math.Abs(w.x - u.x) >= Math.Abs(w.y - u.y) ? p.x > Math.Min(u.x, w.x) && p.x < Math.Max(u.x, w.x)
                    : p.y > Math.Min(u.y, w.y) && p.y < Math.Max(u.y, w.y);
            }

            /// <summary>
            /// Splits the constrained edge e: at its midpoint, or, next to an input vertex, at the power of two from it closest to the
            /// middle (concentric shells). The point is computed on the first input segment of the piece, so repeated splits do not drift.
            /// </summary>
            ConstrainedTriangulation2Result SplitSegment(int e)
            {
                int u = k.V[e], w = k.V[Next(e)];
                var src = k.Sources[k.Seg[e]];
                var pu = k.Point(u); var pw = k.Point(w);
                // lengths and projections in a scale by a power of two (no underflow; the same bits at any 2^k)
                var duw = pw - pu;
                int ex = ScaleOf(duw.x, duw.y, 0, 0);
                double length = ScaleB(duw, -ex).Length;
                double fraction = 0.5;
                // concentric shells around the vertices that existed before refinement (input points and crossings): where segments
                // meet at a small angle, their splits then lie on common circles and do not encroach each other (Shewchuk 2002)
                bool uInput = ExistedBeforeRefinement(u), wInput = ExistedBeforeRefinement(w);
                if (uInput != wInput && length > 0) {
                    // the power of two nearest to half the length, from the bits (no Log or Pow: their last bit may differ by runtime)
                    ExactPoint3.Decompose(length / 2, out var mant, out int em);
                    double lower = ExactPoint3.ScaleB(1, (int)(em + ExactPoint3.BitLength(mant) - 1)), d = length / 2 - lower < 2 * lower - length / 2 ? lower : 2 * lower;
                    if (d > length / 3 && d < 2 * length / 3) fraction = uInput ? d / length : 1 - d / length;
                }
                Vector2d p;
                var s = b.sources[src[0]];
                if (grid != null) {
                    if (!GridSplitPoint(e, pu, pw, src, fraction, out p)) { unsplittable.Add(Key(u, w)); ++GridUnsplittable; return null; }
                }
                else {
                    var A = new Vector2d(s.AX, s.AY); var B = new Vector2d(s.BX, s.BY);
                    var dir = B - A;
                    int es = ScaleOf(dir.x, dir.y, 0, 0);
                    var dirs = ScaleB(dir, -es); double l2 = dirs.LengthSquared;
                    double tu = l2 > 0 ? ScaleB(pu - A, -es).Dot(dirs) / l2 : 0, tw = l2 > 0 ? ScaleB(pw - A, -es).Dot(dirs) / l2 : 0;
                    double tt = tu + (tw - tu) * fraction;
                    p = A + dir * tt;
                    // a piece whose larger coordinate difference is below 2^-1026 (MinRoundedSplitExponent): the rounding of its point
                    // includes up to half the subnormal step 2^-1074, which is no longer small against the piece (2^-21 of it at 2^-1054), so
                    // the point may lie off the segment by far more than a relative error: outside the domain on the hull, off its source on
                    // a constraint (found with the reference comparison: m1/subnormal-32 with an angle bound). Only a point exactly on the
                    // source, strictly between the piece's ends, is used; otherwise the piece is not split
                    if (ex < MinRoundedSplitExponent && !ExactlyWithin(A, B, pu, pw, p)) { unsplittable.Add(Key(u, w)); Note(13); return null; }
                }
                // (On the hull a point that rounds to the outside extends the triangulation's hull by a sliver, and Lawson's flips remove
                // the old hull edge; a point moved inwards instead would leave a sliver at an unconstrained hull edge.)
                if ((p.x == pu.x && p.y == pu.y) || (p.x == pw.x && p.y == pw.y) || double.IsNaN(p.x) || double.IsNaN(p.y)) {
                    unsplittable.Add(Key(u, w)); Note(14);
                    return null;
                }
                // a split point within the tolerance of another constraint would merge the two chains there (O11: nearly coincident
                // lines count as one), cutting off the region between them, eg the tip of a narrow wedge at a small input angle with its
                // input vertex (found with the corpus run, earcut's water): the piece stays as it is
                // (on the grid the exact checks of ValidGridSplit take its place: no other constraint in q's pixel, no crossing, and a
                // vertex already at q, possibly the end of another constraint, is a vertex the chains may share, as hot pixels are)
                if (grid == null && b.NearOtherSource(p.x, p.y, src)) { unsplittable.Add(Key(u, w)); Note(15); return null; }
                if (inserted >= limit) { b.SteinerLimitReached = true; return null; }
                // with lenses, Chew's deletion before the bisection (Shewchuk 2002, section 6.4): the free vertices in the diametral circle
                // that see its midpoint go; the piece itself is unchanged, its half-edge is found again (deletion renumbers triangles)
                if (lenses && deleteInCircle && DeleteFreeInCircle(e, pu, pw, p) > 0) {
                    e = k.FindEdge(u, w);
                    if (e < 0 || k.Seg[e] < 0) return b.Fail(Triangulation2FailureKind.RefinementLimit, p, "a subsegment was lost by the deletion before its split");
                }
                ++splits;
                if (CheckTagsForTests) lastOperation = "split of " + u + "=(" + pu.x.ToString("R") + ", " + pu.y.ToString("R") + ")-" + w + "=(" + pw.x.ToString("R") + ", " + pw.y.ToString("R") + ") (sources " + string.Join(",", src.Select(z => z + ":(" + b.sources[z].AX + "," + b.sources[z].AY + ")-(" + b.sources[z].BX + "," + b.sources[z].BY + ") ring " + b.sources[z].Ring)) + ") at (" + p.x.ToString("R") + ", " + p.y.ToString("R") + ") left " + TagOf(e / 3) + " right " + TagOf(k.H[e] / 3);
                liftedSourcesBuf.Clear();
                liftedSourcesBuf.AddRange(src);
                var lifted = new LiftedPiece { Sources = liftedSourcesBuf, U = pu, W = pw, Left = TagOf(e / 3), Right = TagOf(k.H[e] / 3) };
                var sources = k.Unconstrain(e);
                InvalidateVertexSources(u);
                InvalidateVertexSources(w);
                // without its constraint the edge may not be Delaunay: restore that first, Lawson's insertion assumes it (as at crossings)
                k.RestoreDelaunayEdge(e);
                int before = k.VertexCount;
                { int fe = k.FindEdge(u, w); k.LocateHint(fe >= 0 ? fe / 3 : e / 3); }
                long walked = k.WalkSteps;
                int q = k.InsertPoint(p.x, p.y);
                InvalidateVertexSources(q);
                SegmentWalkStepsForTests += k.WalkSteps - walked; ++SegmentLocationsForTests;
                bool reroute = k.VertexCount == before && q != u && q != w;
                if (k.VertexCount > before) {
                    ++inserted;
                    if (CountsForBenchmarks != null) ++CountsForBenchmarks[splitCause];
                    if (b.heights != null) b.SetHeight(q, u, w);
                } else if (grid == null || q == u || q == w) { unsplittable.Add(Key(u, w)); Note(14); }   // no new vertex: no progress from splitting this piece
                var pending = pendingPieces; pending.Clear();
                pending.Push(new ConstrainedDelaunayMesh2.Builder.Piece { U = q, W = w, Sources = sources });
                pending.Push(new ConstrainedDelaunayMesh2.Builder.Piece { U = u, W = q, Sources = new List<int>(sources) });
                long guard = 0;
                while (pending.Count > 0) {
                    if (++guard > 100000) return b.Fail(Triangulation2FailureKind.NodingLimit, p, "a segment split did not settle");
                    var piece = pending.Pop();
                    InvalidateVertexSources(piece.U);
                    InvalidateVertexSources(piece.W);
                    var failure = b.InsertPiece(piece, pending);
                    if (failure != null) return failure;
                }
                // a split point that is a vertex already (on the grid, the vertex of another constraint, as ValidGridSplit allows)
                // reroutes the piece through it without necessarily rewriting a triangle: the triangles between the old piece and the
                // new chain change sides, and Collect retags only what is dirty, so they are marked (found with the grid fuzz with
                // holes: a hole edge rerouted through a segment's vertex inside the hole kept a domain triangle tagged as hole)
                if (reroute) { ++ReroutesForTests; if (!MarkSwept(k, u, w, sources)) for (int t = 0; t < k.TriangleSlots; ++t) k.Dirty.Add(t); }
                foreach (int dt in k.Dirty) {
                    if (dt < 0 || dt >= k.TriangleSlots) continue;
                    int tb = 3 * dt;
                    InvalidateVertexSources(k.V[tb]);
                    InvalidateVertexSources(k.V[tb + 1]);
                    InvalidateVertexSources(k.V[tb + 2]);
                }
                Collect(lifted);
                return null;
            }

            /// <summary> tests only: point-location walk steps and locations of the refiner's insertions in triangles and on subsegments,
            /// summed over runs on this thread (counted in every run: two additions per insertion) </summary>
            [ThreadStatic] internal static long WalkStepsForTests, LocationsForTests, SegmentWalkStepsForTests, SegmentLocationsForTests;

            /// <summary> tests and benchmarks only: free vertices deleted before bisections (lenses), summed over runs on this thread
            /// (counted in every run: one addition per deletion) </summary>
            [ThreadStatic] internal static long DeletedForTests;
            /// <summary> tests only (per thread): after every deletion pass, check it against a brute force over all triangles (slow) </summary>
            [ThreadStatic] internal static bool CheckDeletionForTests;
            /// <summary> tests and benchmarks only (per thread): Chew's deletion with lenses on or off (null: the default, on) </summary>
            [ThreadStatic] internal static bool? DeleteInCircleForBenchmarks;
            readonly bool deleteInCircle;

            /// <summary>
            /// Chew's deletion with lenses (Chew 1993; Shewchuk 2002, section 6.4, "Terminator Chew": "all free vertices that are inside the
            /// diametral circle of s and visible from the midpoint of s are deleted before s is bisected"): deletes every vertex made by
            /// refinement (not one of the input, its crossings or snap rounding's hot pixels: those come before firstSteiner) that lies in
            /// the open diametral circle of the subsegment e = pu pw, sees its midpoint (no other constrained edge meets the segment
            /// between them, closed: a touch blocks too), and is not on a constraint (DeleteVertex refuses those, so a vertex a chain is
            /// routed through stays). The split point p itself, if a vertex is there already (a reroute on the grid), stays. Called once
            /// the split point is found and the Steiner limit allows the split: a split refused before that deletes nothing. The midpoint
            /// is (pu + pw) / 2 rounded in doubles. The circle is local: the triangles are searched from e across unconstrained edges that
            /// come within twice the radius of the midpoint, in a frame centred on it and scaled by a power of two (no underflow at small
            /// scales; the margin is far above the rounding of these distances, and searching more only costs time: what is deleted is
            /// decided exactly). Returns the number deleted.
            /// </summary>
            int[] delTriMark = new int[0], delVertMark = new int[0];
            int delTriGen, delVertGen;
            readonly Stack<int> delStack = new Stack<int>();
            readonly List<(Vector2d a, Vector2d c)> delBlockers = new List<(Vector2d a, Vector2d c)>();
            readonly List<int> delCandidates = new List<int>();
            readonly List<int> delDoomed = new List<int>();

            int DeleteFreeInCircle(int e, Vector2d pu, Vector2d pw, Vector2d p)
            {
                var m = (pu + pw) * 0.5;
                var duw = pw - pu;
                int ex = ScaleOf(duw.x, duw.y, 0, 0);
                // (twice the radius: (2 |uw| / 2)^2 in the scaled frame)
                double reach2 = ScaleB(duw, -ex).LengthSquared;
                bool MeetsCircle(Vector2d a, Vector2d c)
                {
                    var sa = ScaleB(a - m, -ex); var d = ScaleB(c - a, -ex); double l2 = d.LengthSquared;
                    double t = l2 > 0 ? Math.Max(0, Math.Min(1, -sa.Dot(d) / l2)) : 0;
                    return (sa + d * t).LengthSquared <= reach2;
                }
                if (delTriMark.Length < k.TriangleSlots) Array.Resize(ref delTriMark, Math.Max(k.TriangleSlots, Math.Max(16, 2 * delTriMark.Length)));
                int tGen = NextGeneration(ref delTriGen, delTriMark);
                if (delVertMark.Length < k.VertexCount) Array.Resize(ref delVertMark, Math.Max(k.VertexCount, Math.Max(16, 2 * delVertMark.Length)));
                int vGen = NextGeneration(ref delVertGen, delVertMark);
                var stack = delStack; stack.Clear();
                int tE = e / 3, tH = k.H[e] / 3;
                if (!k.IsGhost(tE)) { delTriMark[tE] = tGen; stack.Push(tE); }
                if (!k.IsGhost(tH) && delTriMark[tH] != tGen) { delTriMark[tH] = tGen; stack.Push(tH); }
                var blockers = delBlockers; blockers.Clear();
                var candidates = delCandidates; candidates.Clear();
                int heTwin = k.H[e];
                while (stack.Count > 0) {
                    int t = stack.Pop();
                    int tb = 3 * t;
                    for (int j = 0; j < 3; ++j) {
                        int f = tb + j, v = k.V[f];
                        if (v >= firstSteiner && v != k.Infinite && delVertMark[v] != vGen) {
                            delVertMark[v] = vGen;
                            candidates.Add(v);
                        }
                        var a = k.Point(v); var c = k.Point(k.V[Next(f)]);
                        if (k.Seg[f] >= 0) {
                            if (f != e && f != heTwin) blockers.Add((a, c));
                            continue;
                        }
                        int t2 = k.H[f] / 3;
                        if (k.IsGhost(t2) || delTriMark[t2] == tGen || !MeetsCircle(a, c)) continue;
                        delTriMark[t2] = tGen; stack.Push(t2);
                    }
                }
                if (candidates.Count > 1) candidates.Sort();
                var doomed = delDoomed; doomed.Clear();
                for (int ci = 0; ci < candidates.Count; ++ci) {
                    int v = candidates[ci];
                    if (k.Point(v) != p && InCircleAndVisible(pu, pw, k.Point(v), blockers)) doomed.Add(v);
                }
                if (CheckDeletionForTests) CheckDeletion(e, pu, pw, p, doomed, true);
                int deleted = 0;
                for (int di = 0; di < doomed.Count; ++di) if (k.DeleteVertex(doomed[di])) ++deleted;
                DeletedForTests += deleted;
                if (CheckTagsForTests && deleted > 0) lastOperation = "deletion of " + deleted + " free vertices before the split of " + k.V[e] + "-" + k.V[Next(e)];
                if (CheckDeletionForTests) CheckDeletion(-1, pu, pw, p, doomed, false);
                return deleted;
            }

            /// <summary>
            /// tests only: the deletion pass against a brute force over every triangle and every constrained edge. Before the deletion,
            /// each vertex to be deleted lies in the open diametral circle of pu pw, sees its midpoint and is a free vertex; after it, no
            /// free vertex (made by refinement, in triangles of one tag only, none of them a ghost, on no constrained edge) other than one at
            /// p is left in the circle that sees the midpoint
            /// </summary>
            void CheckDeletion(int e, Vector2d pu, Vector2d pw, Vector2d p, List<int> doomed, bool before)
            {
                var all = new List<(Vector2d a, Vector2d c)>();
                var free = new Dictionary<int, bool>();
                var tagOf = new Dictionary<int, int>();
                for (int t = 0; t < k.TriangleSlots; ++t) {
                    bool ghost = k.IsGhost(t);
                    for (int j = 0; j < 3; ++j) {
                        int f = 3 * t + j, v = k.V[f];
                        if (v == k.Infinite) continue;
                        if (k.V[Next(f)] != k.Infinite && k.Seg[f] >= 0) {
                            var a = k.Point(v); var c = k.Point(k.V[Next(f)]);
                            // (the piece being split is no obstacle to its own midpoint)
                            if (!((a == pu && c == pw) || (a == pw && c == pu))) all.Add((a, c));
                        }
                        bool ok = !ghost && k.Seg[f] < 0 && k.Seg[3 * t + (j + 2) % 3] < 0 && v >= firstSteiner;
                        if (!ghost) { if (!tagOf.TryGetValue(v, out int tag)) tagOf[v] = k.Tag[t]; else if (tag != k.Tag[t]) ok = false; }
                        free[v] = free.TryGetValue(v, out bool was) ? was && ok : ok;
                    }
                }
                if (before) {
                    foreach (int v in doomed)
                        if (!InCircleAndVisible(pu, pw, k.Point(v), all) || !free.TryGetValue(v, out bool f) || !f)
                            throw new InvalidOperationException("deletion: vertex " + v + " at " + k.Point(v) + " is not a free vertex in the circle that sees the midpoint");
                    return;
                }
                foreach (var pair in free)
                    if (pair.Value && k.Point(pair.Key) != p && InCircleAndVisible(pu, pw, k.Point(pair.Key), all))
                        throw new InvalidOperationException("deletion: free vertex " + pair.Key + " at " + k.Point(pair.Key) + " is left in the circle of " + pu + " " + pw + " and sees its midpoint");
            }

            /// <summary> v lies in the open diametral circle of pu pw (exact) and sees its midpoint: the segment between them meets none of
            /// the blocking constrained edges, closed (exact orientations; the midpoint is (pu + pw) / 2 rounded in doubles, as the search's) </summary>
            internal static bool InCircleAndVisible(Vector2d pu, Vector2d pw, Vector2d v, List<(Vector2d a, Vector2d c)> blockers)
            {
                if (DotSign(pu, pw, v) >= 0) return false;
                var m = (pu + pw) * 0.5;
                foreach (var (a, c) in blockers) if (SegmentsMeet(m, v, a, c)) return false;
                return true;
            }

            /// <summary> the closed segments ab and cd share a point (exact orientations) </summary>
            internal static bool SegmentsMeet(Vector2d a, Vector2d b, Vector2d c, Vector2d d)
            {
                int o1 = Math.Sign(ExactPredicates.Orient2d(a, b, c)), o2 = Math.Sign(ExactPredicates.Orient2d(a, b, d));
                int o3 = Math.Sign(ExactPredicates.Orient2d(c, d, a)), o4 = Math.Sign(ExactPredicates.Orient2d(c, d, b));
                if (o1 * o2 > 0 || o3 * o4 > 0) return false;
                if (o1 != 0 || o2 != 0 || o3 != 0 || o4 != 0) return true;
                // collinear: the boxes overlap
                return Math.Max(Math.Min(a.x, b.x), Math.Min(c.x, d.x)) <= Math.Min(Math.Max(a.x, b.x), Math.Max(c.x, d.x))
                    && Math.Max(Math.Min(a.y, b.y), Math.Min(c.y, d.y)) <= Math.Min(Math.Max(a.y, b.y), Math.Max(c.y, d.y));
            }

            /// <summary>
            /// marks dirty the triangles between a lifted piece u w and the chain from u to w that replaced it: every triangle inside
            /// the convex hull of the chain that is connected, inside it, to a triangle at a chain edge. The region between the piece
            /// and the chain lies inside that hull; each part of it is bounded by chain edges and by triangles across the line u w,
            /// which the flips that removed the edge u w rewrote (they are dirty already), so each part touches a chain edge and is
            /// reached. Marking more than the region is harmless: Collect retags a dirty triangle from the pieces and its unchanged
            /// neighbours. False when the chain is not found (not seen; the caller then marks everything).
            /// </summary>
            internal static bool MarkSwept(DelaunayKernel2 k, int u, int w, List<int> sources)
            {
                var pu = k.Point(u); var pw = k.Point(w);
                // the chain: constrained edges carrying the piece's sources, each step to a vertex between u and w along u w (exact)
                var chain = new List<int> { u };
                int prev = -1, c = u;
                while (c != w) {
                    int next = -1;
                    foreach (int h in k.Star(c)) {
                        if (k.Seg[h] < 0) continue;
                        int x = k.V[Next(h)];
                        if (x == prev || !sources.All(k.Sources[k.Seg[h]].Contains)) continue;
                        if (x == w) { next = w; break; }
                        var px = k.Point(x);
                        if (next < 0 && DotSign(px, pw, pu) > 0 && DotSign(px, pu, pw) > 0) next = x;
                    }
                    if (next < 0 || chain.Count > k.VertexCount) return false;
                    chain.Add(next); prev = c; c = next;
                }
                // its convex hull, counter-clockwise (Andrew's monotone chain, exact orientations)
                var pts = chain.Select(k.Point).Distinct().OrderBy(p => p.x).ThenBy(p => p.y).ToList();
                var hull = new List<Vector2d>();
                foreach (var pass in new[] { pts, Enumerable.Reverse(pts).ToList() }) {
                    int start = hull.Count;
                    foreach (var p in pass) {
                        while (hull.Count >= start + 2 && ExactPredicates.Orient2d(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                        hull.Add(p);
                    }
                    hull.RemoveAt(hull.Count - 1);
                }
                if (hull.Count < 3) return true;   // the chain lies on the line u w: no region between the two
                bool Inside(int v)
                {
                    var x = k.Point(v);
                    for (int i = 0; i < hull.Count; ++i) if (ExactPredicates.Orient2d(hull[i], hull[(i + 1) % hull.Count], x) < 0) return false;
                    return true;
                }
                bool InRegion(int t) => !k.IsGhost(t) && Inside(k.V[3 * t]) && Inside(k.V[3 * t + 1]) && Inside(k.V[3 * t + 2]);
                var seen = new HashSet<int>();
                var stack = new Stack<int>();
                for (int i = 0; i + 1 < chain.Count; ++i) {
                    int h = k.FindEdge(chain[i], chain[i + 1]);
                    foreach (int t in new[] { h / 3, k.H[h] / 3 }) if (InRegion(t) && seen.Add(t)) stack.Push(t);
                }
                while (stack.Count > 0) {
                    int t = stack.Pop();
                    k.Dirty.Add(t);
                    for (int j = 0; j < 3; ++j) { int t2 = k.H[3 * t + j] / 3; if (InRegion(t2) && seen.Add(t2)) stack.Push(t2); }
                }
                return true;
            }
        }
    }
}
