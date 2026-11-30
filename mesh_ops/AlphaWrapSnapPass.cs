// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using g3;

namespace gs
{
    /// <summary>
    /// Snap back onto the input (MeshAlphaWrap.SnapToInput, issue #1478; the "safe snap" of the accuracy spikes,
    /// docs/research/ALPHA_WRAP_ACCURACY_2026-11.md, option A1): every vertex of a wrap moves to its nearest point on the
    /// input triangles. A move is kept only if the moved one ring
    ///   - has no degenerate triangle (area at least 1e-12 of the squared diagonal of the wrap's triangles, the threshold of
    ///     MeshRobustRepair.NotCleanReason, and not collinear by ExactTriangleIntersection.IsDegenerate),
    ///   - has no flipped triangle (each new normal at less than 90 degrees from the old one),
    ///   - keeps the angle floors of the wrap's feature pass (AlphaWrapFeaturePass): each new triangle's smallest angle is at
    ///     least min(old, MinAngleFloorDegrees) and its largest at most max(old, MaxAngleCeilingDegrees), against the triangle
    ///     before the move,
    ///   - intersects neither itself nor the rest of the mesh beyond shared vertices and edges (exact,
    ///     TriangleTriangleFilter.IntersectsBeyondShared against a TriangleHashGrid of the current mesh; a degenerate rest
    ///     triangle in the box refuses the move).
    /// A refused move is tried at 1/2, 1/4 and 1/8 of the way; up to Rounds rounds over the vertices that have not reached
    /// their target, in vertex id order, serial: deterministic. Every kept move keeps the mesh closed, 2-manifold (vertex
    /// positions only), oriented and free of self-intersections, by induction over the moves. The angle floors hold per
    /// triangle against the wrap: the smallest angle of a result triangle is at least min(its wrap angle, MinAngleFloorDegrees),
    /// its largest at most max(its wrap angle, MaxAngleCeilingDegrees) (each move keeps min(old, floor), so the minimum over
    /// the moves is kept). Relative thresholds only: scaling by 2^k gives the scaled result bit for bit.
    /// What it gives up: the input is no longer strictly inside (the result touches it at every moved vertex), the offset band
    /// and the "no contact with the input" property of the wrap; nothing checks the input here.
    /// </summary>
    internal sealed class AlphaWrapSnapPass
    {
        internal DMesh3 Mesh;
        readonly DMesh3 input;
        internal Func<bool> CancelF = () => false;

        internal double MinAngleFloorDegrees = 10, MaxAngleCeilingDegrees = 150;
        internal int Rounds = 4;
        static readonly double[] Fractions = { 1.0, 0.5, 0.25, 0.125 };
        /// <summary> (tests) switch off a check, to show that a test needs it </summary>
        internal bool CheckFlip = true, CheckDegenerate = true, CheckAngles = true, CheckIntersections = true;

        // outputs
        internal int Vertices, MovedFully, MovedPartly, NotMoved, RoundsRun;
        /// <summary> refused trial moves by the first check that refused them </summary>
        internal int RefusedDegenerate, RefusedFlip, RefusedAngle, RefusedIntersection;

        DMeshAABBTree3 inputTree;
        TriangleHashGrid grid;
        double minArea;

        /// <summary> mesh: the wrap (changed in place); input: the wrap's input triangles </summary>
        internal AlphaWrapSnapPass(DMesh3 mesh, DMesh3 input)
        {
            Mesh = mesh; this.input = input;
        }

        /// <summary> (optional) a built tree of the input, read only </summary>
        internal DMeshAABBTree3 InputTree { set { inputTree = value; } }

        /// <summary> runs the pass on Mesh; false if cancelled (Mesh is then partly moved, every move checked) </summary>
        internal bool Compute()
        {
            Vertices = MovedFully = MovedPartly = NotMoved = RoundsRun = 0;
            RefusedDegenerate = RefusedFlip = RefusedAngle = RefusedIntersection = 0;
            Vertices = Mesh.VertexCount;
            if (Mesh.TriangleCount == 0 || input == null || input.TriangleCount == 0) {
                NotMoved = Vertices;
                return true;
            }
            if (inputTree == null || !inputTree.IsValid) {
                inputTree = new DMeshAABBTree3(input, true);
            }
            double diag = MeshRepairMetrics.TriangleBounds(Mesh).DiagonalLength;
            minArea = 1e-12 * diag * diag;
            grid = AlphaWrapFeaturePass.BuildGrid(Mesh);

            int nv = Mesh.MaxVertexID;
            var start = new Vector3d[nv];
            var target = new Vector3d[nv];
            var done = new bool[nv];
            foreach (int vid in Mesh.VertexIndices()) {
                Vector3d p = Mesh.GetVertex(vid);
                start[vid] = p;
                target[vid] = nearest(p);
            }
            int count = 0;
            for (int round = 0; round < Rounds; ++round) {
                int moved = 0;
                foreach (int vid in Mesh.VertexIndices()) {
                    if (done[vid]) continue;
                    if ((++count & 255) == 0 && CancelF()) return false;
                    Vector3d v = Mesh.GetVertex(vid), goal = target[vid];
                    if (!goal.IsFinite) { done[vid] = true; continue; }
                    if (v == goal) { done[vid] = true; continue; }
                    foreach (double s in Fractions) {
                        Vector3d x = s == 1.0 ? goal : v + s * (goal - v);
                        if (x == v) break;
                        if (try_move(vid, x)) {
                            ++moved;
                            if (s == 1.0) done[vid] = true;
                            break;
                        }
                    }
                }
                RoundsRun = round + 1;
                if (moved == 0) break;
            }
            foreach (int vid in Mesh.VertexIndices()) {
                if (Mesh.GetVertex(vid) == target[vid] && target[vid].IsFinite) MovedFully++;
                else if (Mesh.GetVertex(vid) != start[vid]) MovedPartly++;
                else NotMoved++;
            }
            return true;
        }

        // the nearest point of the input triangles (NaN if the input has none in reach)
        Vector3d nearest(Vector3d p)
        {
            int tid = inputTree.FindNearestTriangle(p);
            if (tid < 0) return new Vector3d(double.NaN, double.NaN, double.NaN);
            DistPoint3Triangle3 d = MeshQueries.TriangleDistance(input, tid, p);
            return d.TriangleClosest;
        }

        readonly List<int> ring = new List<int>();
        readonly List<Index3i> ids = new List<Index3i>();
        readonly List<Triangle3d> tris = new List<Triangle3d>();
        readonly HashSet<int> removed = new HashSet<int>();

        // moves vid to x if the moved one ring passes the checks (each ring triangle against its own old shape)
        bool try_move(int vid, Vector3d x)
        {
            if (!x.IsFinite) return false;
            ring.Clear(); ids.Clear(); tris.Clear(); removed.Clear();
            foreach (int t in Mesh.VtxTrianglesItr(vid)) ring.Add(t);
            foreach (int t in ring) {
                Index3i tv = Mesh.GetTriangle(t);
                Triangle3d o = new Triangle3d(Mesh.GetVertex(tv.a), Mesh.GetVertex(tv.b), Mesh.GetVertex(tv.c));
                Triangle3d nt = new Triangle3d(tv.a == vid ? x : o.V0, tv.b == vid ? x : o.V1, tv.c == vid ? x : o.V2);
                Vector3d no, nn;
                if (CheckDegenerate && (!(MathUtil.Area(nt.V0, nt.V1, nt.V2) >= minArea) || !AlphaWrapFeaturePass.NotDegenerate(nt, out nn))) {
                    RefusedDegenerate++; return false;
                }
                if (CheckFlip && (!AlphaWrapFeaturePass.UnitNormal(o, out no) || !AlphaWrapFeaturePass.UnitNormal(nt, out nn) || !(nn.Dot(no) > 0))) {
                    RefusedFlip++; return false;
                }
                if (CheckAngles && (AlphaWrapFeaturePass.MinAngle(nt) < Math.Min(AlphaWrapFeaturePass.MinAngle(o), MinAngleFloorDegrees) - 1e-9
                    || AlphaWrapFeaturePass.MaxAngle(nt) > Math.Max(AlphaWrapFeaturePass.MaxAngle(o), MaxAngleCeilingDegrees) + 1e-9)) {
                    RefusedAngle++; return false;
                }
                ids.Add(tv); tris.Add(nt); removed.Add(t);
            }
            if (CheckIntersections && !clear()) {
                RefusedIntersection++; return false;
            }
            foreach (int t in ring) grid.Remove(t);
            Mesh.SetVertex(vid, x);
            for (int i = 0; i < ring.Count; ++i) grid.Insert(ring[i], box(tris[i]));
            return true;
        }

        // the new triangles intersect neither each other nor the rest of the mesh beyond shared vertices and edges (exact)
        bool clear()
        {
            for (int i = 0; i < tris.Count; ++i) {
                Triangle3d A = tris[i];
                Index3i ia = ids[i];
                for (int j = i + 1; j < tris.Count; ++j) {
                    Triangle3d B = tris[j];
                    if (TriangleTriangleFilter.IntersectsBeyondShared(ia, ref A, ids[j], ref B)) return false;
                }
                bool hit = false;
                grid.Query(box(A), (tc) => {
                    if (hit || removed.Contains(tc) || !Mesh.IsTriangle(tc)) return;
                    Index3i ic = Mesh.GetTriangle(tc);
                    Triangle3d C = new Triangle3d(Mesh.GetVertex(ic.a), Mesh.GetVertex(ic.b), Mesh.GetVertex(ic.c));
                    // (the test beyond shared vertices is not defined for a degenerate triangle: refuse instead of leaving the pair untested)
                    if (ExactTriangleIntersection.IsDegenerate(ref C)) { hit = true; return; }
                    if (TriangleTriangleFilter.IntersectsBeyondShared(ia, ref A, ic, ref C)) hit = true;
                });
                if (hit) return false;
            }
            return true;
        }

        static AxisAlignedBox3d box(Triangle3d t)
        {
            var b = new AxisAlignedBox3d(t.V0); b.Contain(t.V1); b.Contain(t.V2);
            return b;
        }
    }
}
