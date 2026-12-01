using System;
using System.Collections.Generic;
using System.Linq;

namespace Meshing2Acceptance
{
    public sealed class SegmentInput
    {
        public int A, B, Marker;
        public bool Locked;
        public SegmentInput(int a, int b, int marker = 0, bool locked = false) { A = a; B = b; Marker = marker; Locked = locked; }
    }

    public sealed class RingInput
    {
        public int[] Vertices; // a closing vertex equal to the first is allowed (GIS convention), either orientation
        public bool Hole;
        public int Marker;
        public bool Locked;
        public RingInput(int[] vertices, bool hole, int marker = 0) { Vertices = vertices; Hole = hole; Marker = marker; }
        public RingInput(int[] vertices, bool hole, int marker, bool locked) { Vertices = vertices; Hole = hole; Marker = marker; Locked = locked; }
    }

    public sealed class RegionInput
    {
        public int[] Ring;    // the region by ring, or
        public double[] Seed; // by a seed point {x, y}
        public int Label;
        public double? MaxArea;
    }

    /// <summary> Per-triangle area limit on an existing triangulation (spec I8, F-33): the triangle of input points (A, B, C) must be refined to at most MaxArea. </summary>
    public sealed class TriangleAreaInput
    {
        public int A, B, C;
        public double MaxArea;
        public TriangleAreaInput(int a, int b, int c, double maxArea) { A = a; B = b; C = c; MaxArea = maxArea; }
    }

    /// <summary>What goes into a mesher: plain data, one type for all milestones.</summary>
    public sealed class Mesh2Input
    {
        public double[] X = new double[0], Y = new double[0];
        public List<SegmentInput> Segments = new List<SegmentInput>();
        public List<RingInput> Rings = new List<RingInput>();
        public List<double[]> HoleSeeds = new List<double[]>();
        public List<RegionInput> Regions = new List<RegionInput>();
        public List<TriangleAreaInput> TriangleAreas = new List<TriangleAreaInput>();
        public double? MinAngleDeg, MaxArea;
        /// <summary> the maximum angle in degrees, in (60, 180] (spec Q3); null: none. Written to the text only when set, so the input_sha256 of every other input is unchanged </summary>
        public double? MaxAngleDeg;
        public int? SteinerLimit;
        public double SnapTolerance;     // 0 = automatic
        public double WedgeTolerance;    // O13: 0 = off; written to text format only when positive
        public bool ResolveCrossings = true;
        public bool Conforming;          // O2: empty circumcircles against all vertices, also across segments
        /// <summary>
        /// The "constrained quality" mode (owner decision 2026-11-02): quality without O2, the result judged as constrained Delaunay
        /// (no empty circumcircle demanded across segments). The mesher then uses diametral lenses up to 25.65 degrees. Written to
        /// the text only when set, as the line "mode constrained", so the input_sha256 of every other input is unchanged.
        /// </summary>
        public bool ConstrainedQuality;
        /// <summary>Longest edge bound at the centroid; the meaning of the size function is decision D9 of MESHING2D_DECISIONS.md.</summary>
        public Func<Q, Q, Q> SizeFunction;
        /// <summary>The size function in the text format, which has only constants so far; a function without it cannot be written.</summary>
        public double? SizeConstant;
        /// <summary>O14: post-refinement Steiner-point reduction; written to the text format only when true.</summary>
        public bool ReduceSteiner;
        /// <summary>O15: post-refinement Steiner-point smoothing passes; written to the text format only when positive.</summary>
        public int SmoothingPasses;

        public int Count => X.Length;
    }

    public enum Mesh2Status { Success, Empty, Failed }

    public sealed class SubsegmentOutput
    {
        public int A, B, Marker;
        public SubsegmentOutput(int a, int b, int marker = 0) { A = a; B = b; Marker = marker; }
    }

    /// <summary>What comes out of a mesher (ours or a foreign one). Null lists mean "the producer does not report this".</summary>
    public sealed class Mesh2Output
    {
        public Mesh2Status Status;
        public string FailureKind;
        /// <summary> the mesher's own text for a Failed status (a report, no rule) </summary>
        public string FailureDetail;
        public double[] VX = new double[0], VY = new double[0];
        /// <summary>Optional exact vertices: when a producer has them, the oracle judges these, not the doubles.</summary>
        public Pt[] ExactVertices;
        public int[][] Triangles = new int[0][];
        public int[][] Neighbours;
        public int[] InputToVertex;
        public List<SubsegmentOutput> Subsegments;
        public int[] TriangleLabels;
        public int[] BadTriangles;
        public bool SteinerLimitReached;
        /// <summary>
        /// Optional, per subsegment (same order as <see cref="Subsegments"/>): the input constraints the producer holds the piece for, in
        /// its order (the first is the one its split points are computed on). A constraint's id is its index in the input's Segments,
        /// then the edges of its Rings, then those of its Regions' rings, each in input order; -1 for a hull edge the producer
        /// constrained. Null if the producer does not report it (#870: the O11 excuse then takes every possibility).
        /// </summary>
        public int[][] SubsegmentSources;
        /// <summary> Optional, per vertex: it existed before quality refinement (an input point or a crossing of constraints). Null if
        /// the producer does not report it (#870) </summary>
        public bool[] ExistedBeforeRefinement;
        /// <summary>Point location of the result, -1 if outside; null if the producer has none.</summary>
        public Func<double, double, int> Locate;
        /// <summary>
        /// False for a foreign producer that numbers vertices its own way: the identity rules (Q8: input i is vertex i, new
        /// ids at or above the input count) are then not judged and the input mapping is derived from the coordinates.
        /// </summary>
        public bool IdentityRules = true;
        /// <summary> False if the producer's format carries no neighbours (the text format): R5 is then not judged. </summary>
        public bool NeighboursReported = true;

        public int VertexCount => VX.Length;
    }

    /// <summary>A mesher under judgement, ours or a reference. The oracle's project knows only this interface.</summary>
    public interface IMeshing2Candidate
    {
        string Name { get; }
        Mesh2Output Run(Mesh2Input input);
    }

    public enum Violation
    {
        StatusInconsistent, EmptyOnArea, TrianglesOnDegenerate, NonFinite, BadIndex, NotPositive, EdgeRepeated, NeighbourWrong,
        VertexInTriangle, EdgesCross, InputMoved, MappingWrong, AliasUsed, VertexUnused, SteinerNotAllowed,
        HullBoundary, AreaMismatch, NotDelaunayLocal, NotDelaunayGlobal, SegmentMissing, SubsegmentNotEdge, SubsegmentUnsourced,
        SubsegmentMarker, LockedSplit, BoundaryNotConstrained, TriangleOutsideDomain, RemovedPointCovered, KeptPointMissing,
        RegionLabelWrong, AngleBelowBound, BadListWrong, AreaAboveBound, SizeAboveBound, SteinerLimitExceeded, SteinerFlagWrong,
        LocateWrong, SnapTooFar, MissingReport, InputInvalid, CountOutOfRange, DoublesNotRounded, CannotJudge, OffGrid,
        ChainPassesHotPixel, ChainSkipsHotPixel, RefinementCoincidence, RefinementPinch, BoundaryOutsideTube, WedgeNotOnHost, MaxAngleAboveBound
    }

    public sealed class ViolationRecord
    {
        public Violation Kind; public string Detail;
        public override string ToString() => Kind + ": " + Detail;
    }

    /// <summary>What the caller of the oracle knows about a case beyond the input.</summary>
    public sealed class OracleExpect
    {
        /// <summary>Area stated by the specification, compared with the mesh area on top of the area the oracle computes itself.</summary>
        public Q? StatedArea;
        public Q StatedAreaTolerance = Q.Zero;
        /// <summary>Radius of the tube around an input segment in which its chain may run; null = automatic (Oracle.AutoTolerance), 0 = exactly on it.</summary>
        public Q? Tube;
        public bool MayMoveVertices;
        /// <summary>Points that must lie in no triangle (hole interiors, removed seeds) and points that must lie in one.</summary>
        public List<double[]> Removed = new List<double[]>(), Kept = new List<double[]>();
        /// <summary>Upper limit of triangles times vertices for the global empty-circumcircle pass; beyond it the local check decides alone.</summary>
        public long GlobalDelaunayLimit = 3000000;
        /// <summary>A Failed status is required (F-9: crossings with noding off); otherwise it is a violation.</summary>
        public bool ExpectFailure;
        /// <summary>A valid mesh is all that is promised near precision limits (F-26) and above about 38 degrees (O3): the list of bad triangles is still checked.</summary>
        public bool AngleGuaranteed = true;
        /// <summary>The minimum angle of the input is invalid on purpose (F-30): it must not disable the other constraints, and is not itself judged.</summary>
        public bool InvalidAngle;
        /// <summary>Counts the specification states for a case (F-16, F-20, F-24, F-25).</summary>
        public int? MinTriangles, MaxVertices;
        /// <summary>Which milestone's rules apply: M1 forbids Steiner points and judges the plain Delaunay property.</summary>
        public Milestone Milestone = Milestone.M1;
        /// <summary>
        /// The reference path for audits: every test exact, no floating-point filter and no spatial index (and the global
        /// empty-circumcircle pass only up to <see cref="GlobalDelaunayLimit"/>). The default path must give the same verdicts.
        /// </summary>
        public bool Reference;

        /// <summary>
        /// With snap rounding, report the mesh area against the snapped domain with all hot pixels
        /// (<see cref="OracleReport.MeshMinusSnappedArea"/>). Off by default: it builds both snapped images and their exact area on every
        /// run, which the oracle otherwise does only where O-H5 has something to excuse (Herne: 2.3 to 3.6 times the oracle's time)
        /// </summary>
        public bool ReportSnappedArea;

        /// <summary> the same expectations with the snapped area reported </summary>
        public OracleExpect WithSnappedArea()
        {
            var copy = (OracleExpect)MemberwiseClone();
            copy.ReportSnappedArea = true;
            return copy;
        }

        /// <summary> the same expectations on the reference path </summary>
        public OracleExpect WithReference()
        {
            var copy = (OracleExpect)MemberwiseClone();
            copy.Reference = true;
            return copy;
        }

        /// <summary> a copy whose global empty-circumcircle pass runs only up to this many triangle-vertex pairs (0: never) </summary>
        public OracleExpect WithGlobalDelaunayLimit(long limit)
        {
            var copy = (OracleExpect)MemberwiseClone();
            copy.GlobalDelaunayLimit = limit;
            return copy;
        }
    }

    public enum Milestone { M1, M2, M3 }

    /// <summary>The verdict and the exact facts of a result, which also feed the golden rows.</summary>
    public sealed class OracleReport
    {
        public readonly List<ViolationRecord> Violations = new List<ViolationRecord>();
        public bool Ok => Violations.Count == 0;
        /// <summary>
        /// Known violations, counted and listed but not failing (the verdict is <see cref="Ok"/> without them). None at present:
        /// RefinementPinch was one until the mesher's pinch rule and is a failing violation since
        /// </summary>
        public readonly List<ViolationRecord> KnownViolations = new List<ViolationRecord>();
        /// <summary>No free interior edge has four cocircular points: the (constrained) Delaunay triangulation is unique.</summary>
        public bool Unique = true;
        public int TieEdges;
        public Q Area2 = Q.Zero;
        public Q? MinSin2;
        public int ConstructedVertices;
        /// <summary> how many tests "within the tube of a segment" ran, and how many of them in exact arithmetic (the double filter decided
        /// the others): a measure of the cost, not part of the verdict (#947) </summary>
        public int TubeTests, TubeTestsExact;
        public bool GlobalDelaunayChecked;
        public int BelowAngle;
        /// <summary> triangles above the maximum angle (beyond the 2^-30 band of its squared cosine), and those of them excused (locked, grid, limit, ...) </summary>
        public int AboveMaxAngle, MaxAngleExcused;
        /// <summary>
        /// Excused by the merge zone of a small input angle (O11): triangles below the angle, and in-circle cases of the conforming
        /// check. Not violations, but findings to look at: they stay visible in every report.
        /// </summary>
        public int MergeZoneExcused;
        /// <summary>
        /// Excused at an O11-unsplittable piece (a subsegment within the tube of another input constraint, without an explicit tolerance):
        /// the local Delaunay test on the piece, vertices hidden behind it in the global test, triangles below the angle whose
        /// circumcentre lies behind it. Findings to look at, as the merge zone's.
        /// </summary>
        public int O11LocalExcused, O11GlobalExcused, O11AngleExcused;
        /// <summary>
        /// Triangles below the angle excused as spanning a small input angle whose two constraints do not meet exactly but an end of one
        /// lies in the tube of the other (O11 makes it a vertex of both chains; #664). Findings to look at, as the merge zone's.
        /// </summary>
        public int NearMeetAngleExcused;
        /// <summary>
        /// A report, no rule (HP 6 option 1): of the triangles below the angle excused as spanning a small input angle (both kinds, the
        /// exactly meeting constraints and NearMeetAngleExcused's), those whose smallest angle is below the floor arctan(sin phi / (2 - cos phi)) of
        /// Miller, Pav and Walkington 2005 for the angle phi of the two constraints that excused them (the first pair that does).
        /// phi is acute there (the excuse requires the apex angle of the triangle to be acute), so cos phi is the positive root of 1 - sin^2 phi.
        /// Exact: with S = sin^2 phi and s = the triangle's sin^2 of its smallest angle, theta below the floor is s (5 - 4 cos phi) &lt; S, which is
        /// 4 s cos phi &gt; 5 s - S: true where 5 s &lt; S, else 16 s^2 (1 - S) &gt; (5 s - S)^2.
        /// </summary>
        public int BelowMpwFloorExcused;
        /// <summary> the squared tolerance the O11 rule gives the mesher (a quarter of the squared tube without the subnormal floor of
        /// Oracle.AutoTolerance: the mesher's own tolerance has none); 0 at M1 </summary>
        public Q O11Tolerance2;
        /// <summary>
        /// Q17 (O-H5): pieces of input segments and boundary edges whose chain is missing, and unused input points, on a part of the
        /// domain that snap rounding collapsed (no area left between the images of its boundary). Findings to look at, as the merge zone's.
        /// </summary>
        public int CollapsedSegments, CollapsedPoints;
        /// <summary>
        /// Q17 (O-H5): of those, the excuses on a stretch where output vertices beyond the input's points and crossings rerouted the
        /// image (rule (ii'): only inside parts the input's own rounding collapses). For a segment piece, a stretch between pixels both
        /// images share that differs; for a point, a different set of links at its pixel
        /// </summary>
        public int CollapsedViaRefinement;
        /// <summary>
        /// Q17 (O-H5): the hot pixels SRR's restore step adds to the input's rounding, as the oracle computes it (pixel indices: the
        /// centre is the index times the snap tolerance); null without snap rounding. For comparison with the mesher's (tests)
        /// </summary>
        public List<(System.Numerics.BigInteger x, System.Numerics.BigInteger y)> RestorePixels;
        /// <summary>
        /// With snap rounding: the mesh area minus the area of the snapped domain with all hot pixels (the full image), in pixels squared,
        /// exact; a report, no rule. It need not be 0: the full image routes a boundary edge through every hot pixel its input edge
        /// contacts, refinement's too, while the mesher does not reroute a chain through a vertex of refinement it only passes (#360)
        /// </summary>
        public Q? MeshMinusSnappedArea;
        /// <summary> with a snap tolerance: the largest distance, in pixels, of a node of an input edge's iterated image from the exact edge (rule O-G; guard 2.5) </summary>
        public double? MaxImageDriftPixels;
        /// <summary> stretches of a chain (LobeChainExcuses) and unused points (LobePointExcuses) excused because the input's rounding collapses them although the full image (with output vertices as hot pixels) does not: the reference is the rounded input (rule (ii'), owner decision B, 2026-11-10) </summary>
        public int LobeChainExcuses, LobePointExcuses;
        /// <summary>
        /// unused input points and missing segment pieces inside a part of the domain that may vanish (its area at most tube times its perimeter,
        /// the bound for a domain with no triangles at all): the mesher may drop a sub-tolerance sliver beside real parts
        /// </summary>
        public int VanishedPoints, VanishedSegments;
        /// <summary> the input points (indices) and the sources (segment indices first, then ring edges, as the oracle numbers them) that
        /// VanishedPoints and VanishedSegments counted </summary>
        public readonly HashSet<int> VanishedPointIds = new HashSet<int>(), VanishedSourceIds = new HashSet<int>();
        /// <summary>
        /// Triangles below the angle whose circumcentre lies behind a locked subsegment (spec O8, O9): the locked segment may not be
        /// split to refine them.
        /// </summary>
        public int LockedAngleExcused;
        public string ExcusedSummary()
        {
            var parts = new List<string>();
            if (CollapsedSegments + CollapsedPoints > 0) parts.Add("on collapsed parts: " + CollapsedSegments + " segment pieces, " + CollapsedPoints + " input points"
                + (CollapsedViaRefinement > 0 ? " (" + CollapsedViaRefinement + " of them rerouted by output vertices)" : ""));
            if (VanishedPoints + VanishedSegments > 0) parts.Add("on parts that may vanish: " + VanishedSegments + " segment pieces, " + VanishedPoints + " input points");
            if (KnownViolations.Count > 0) parts.Add(KnownViolations.Count + " known violations (" + string.Join(", ", KnownViolations.GroupBy(k => k.Kind).Select(g => g.Count() + " " + g.Key)) + ")");
            if (MeshMinusSnappedArea != null) parts.Add("mesh area - snapped area " + MeshMinusSnappedArea.Value.ToDecimal(3) + " px2");
            if (MergeZoneExcused > 0) parts.Add(MergeZoneExcused + " excused in merge zones");
            if (O11LocalExcused + O11GlobalExcused + O11AngleExcused > 0)
                parts.Add("excused at O11-unsplittable pieces: " + O11LocalExcused + " local, " + O11GlobalExcused + " global, " + O11AngleExcused + " angle");
            if (LockedAngleExcused > 0) parts.Add(LockedAngleExcused + " excused behind locked subsegments");
            if (NearMeetAngleExcused > 0) parts.Add(NearMeetAngleExcused + " excused at a small angle of constraints that meet in the tube");
            if (BelowMpwFloorExcused > 0) parts.Add(BelowMpwFloorExcused + " of the small-angle excuses are below the floor of Miller, Pav and Walkington");
            return string.Join(", ", parts);
        }
        public bool Has(Violation v) { foreach (var r in Violations) if (r.Kind == v) return true; return false; }
        public void Add(Violation v, string detail) { if (Violations.Count < 200) Violations.Add(new ViolationRecord { Kind = v, Detail = detail }); }
        public override string ToString() => Ok ? "ok" : string.Join("; ", Violations);
    }
}
