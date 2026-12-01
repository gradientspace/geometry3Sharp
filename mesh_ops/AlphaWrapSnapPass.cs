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
    ///   - intersects neither itself nor the rest of the mesh beyond shared vertices and edges (exact,
    ///     TriangleTriangleFilter.IntersectsBeyondShared against a TriangleHashGrid of the current mesh; a degenerate rest
    ///     triangle in the box refuses the move).
    /// A refused move is tried at 1/2, 1/4 and 1/8 of the way; up to Rounds rounds over the vertices that have not reached
    /// their target, in deterministic independent-set sub-rounds of pairwise box-disjoint vertices evaluated via WorkerTeam
    /// (bit-identical across MaxThreads; RoundWindow = 0 selects the serial vertex-id loop). Every kept move keeps the mesh
    /// closed, 2-manifold (vertex positions only), oriented and free of self-intersections, by induction over the moves.
    /// Relative thresholds only: scaling by 2^k gives the scaled result bit for bit.
    /// No angle floors (owner decision on #1478, 2026-11-30): the wrap rounds a sharp convex edge with a strip about one offset
    /// wide, and snapping flattens that strip onto the edge, so its triangles must become slivers; a floor stops those vertices
    /// short (per-triangle floors of the feature pass: a median of 86 % of the vertices moved fully on 66 procedural configurations,
    /// against 98 % without). The angle quality is measured and reported instead (MeshAlphaWrap.SnapToInputReport).
    /// What it gives up: the input is no longer strictly inside (the result touches it at every moved vertex), the offset band
    /// and the "no contact with the input" property of the wrap; nothing checks the input here.
    /// </summary>
    internal sealed class AlphaWrapSnapPass
    {
        internal DMesh3 Mesh;
        readonly DMesh3 input;
        internal Func<bool> CancelF = () => false;

        internal int Rounds = 4;
        /// <summary>
        /// Maximum vertices per independent-set sub-round (0 = the serial vid-order loop, bit-identical to before).
        /// For RoundWindow > 0, sub-rounds pre-select pairwise box-disjoint vertices in ascending vid order and
        /// evaluate them concurrently via WorkerTeam; the result is identical for every MaxThreads.
        /// </summary>
        internal int RoundWindow = AlphaWrapVertexRounds.DefaultRoundWindow;
        /// <summary> threads of the snap pass (0 = all cores, or 1 on a thread-pool thread; 1 = one thread) </summary>
        internal int MaxThreads = 0;
        /// <summary> optional caller-owned WorkerTeam (not disposed by this pass) </summary>
        internal WorkerTeam Team;

        static readonly double[] Fractions = { 1.0, 0.5, 0.25, 0.125 };
        /// <summary> (tests) switch off a check, to show that a test needs it </summary>
        internal bool CheckFlip = true, CheckDegenerate = true, CheckIntersections = true;

        /// <summary> (tests) optional list that records every evaluated vertex id in exact sub-round order </summary>
        internal List<int> RecordMoveOrder;

        // outputs
        internal int Vertices, MovedFully, MovedPartly, NotMoved, RoundsRun, SubRoundsRun;
        internal long ConflictProbes;
        /// <summary> refused trial moves by the first check that refused them </summary>
        internal int RefusedDegenerate, RefusedFlip, RefusedIntersection;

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

        struct SnapResult
        {
            public int Vid;
            public Vector3d BestX;
            public bool Accepted, IsFull;
            public int RefDeg, RefFlip, RefInt;
        }

        sealed class SnapScratch
        {
            public readonly List<int> Ring = new List<int>(12);
            public readonly List<Index3i> Ids = new List<Index3i>(12);
            public readonly List<Triangle3d> OldTris = new List<Triangle3d>(12);
            public readonly List<Vector3d> OldNormals = new List<Vector3d>(12);
            public readonly List<bool> HasOldNormal = new List<bool>(12);
            public readonly List<Triangle3d> NewTris = new List<Triangle3d>(12);
            public readonly List<AxisAlignedBox3d> TriBoxes = new List<AxisAlignedBox3d>(12);
            public readonly TriangleHashGrid.QueryBuffer GridBuf = new TriangleHashGrid.QueryBuffer();
        }

        /// <summary> runs the pass on Mesh; false if cancelled (Mesh is then partly moved, every move checked) </summary>
        internal bool Compute()
        {
            Vertices = MovedFully = MovedPartly = NotMoved = RoundsRun = SubRoundsRun = 0;
            ConflictProbes = 0;
            RefusedDegenerate = RefusedFlip = RefusedIntersection = 0;
            Vertices = Mesh.VertexCount;
            if (Mesh.TriangleCount == 0 || input == null || input.TriangleCount == 0) {
                NotMoved = Vertices;
                return true;
            }
            if (CancelF()) return false;
            if (inputTree == null || !inputTree.IsValid) {
                inputTree = new DMeshAABBTree3(input, true);
            }
            Prepare();
            if (CancelF()) return false;

            int nv = Mesh.MaxVertexID;
            var start = new Vector3d[nv];
            var target = new Vector3d[nv];
            var done = new bool[nv];

            if (RoundWindow <= 0) {
                return compute_serial(start, target, done);
            }

            int threads = AlphaWrapVertexRounds.ResolveThreads(MaxThreads);
            WorkerTeam ownTeam = null;
            WorkerTeam team = null;
            if (threads > 1) {
                if (Team != null && Team.Threads == threads)
                    team = Team;
                else
                    ownTeam = team = new WorkerTeam(threads);
            }
            try {
                return compute_rounds(team, start, target, done);
            } finally {
                ownTeam?.Dispose();
            }
        }

        bool compute_serial(Vector3d[] start, Vector3d[] target, bool[] done)
        {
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
            finish_counts(start, target);
            return true;
        }

        bool compute_rounds(WorkerTeam team, Vector3d[] start, Vector3d[] target, bool[] done)
        {
            var allVerts = new List<int>(Vertices);
            foreach (int vid in Mesh.VertexIndices())
                allVerts.Add(vid);

            // nearest input target per vertex, in parallel chunks (each vertex writes its own slot; bit-identical to serial)
            const int NearestChunk = 4096;
            for (int off = 0; off < allVerts.Count; off += NearestChunk) {
                if (CancelF()) return false;
                int chunk = Math.Min(NearestChunk, allVerts.Count - off);
                int baseOff = off;
                AlphaWrapVertexRounds.Run(team, chunk, i => {
                    int vid = allVerts[baseOff + i];
                    Vector3d p = Mesh.GetVertex(vid);
                    start[vid] = p;
                    target[vid] = nearest(p);
                });
            }
            if (Rounds <= 0) {
                finish_counts(start, target);
                return true;
            }
            for (int i = 0; i < allVerts.Count; ++i) {
                int vid = allVerts[i];
                Vector3d g = target[vid];
                if (!g.IsFinite || g == start[vid])
                    done[vid] = true;
            }

            int window = Math.Max(1, RoundWindow);
            int workers = team != null ? team.Threads : 1;
            var scratches = new SnapScratch[workers];
            for (int w = 0; w < workers; ++w)
                scratches[w] = new SnapScratch();
            var results = new SnapResult[window];
            var conflicts = new AlphaWrapVertexRounds.BoxConflictSet(grid.Origin, grid.CellSize);
            var active = new List<int>(allVerts.Count);
            var nextActive = new List<int>(allVerts.Count);
            var batch = new List<int>(window);
            List<int> commitRing = scratches[0].Ring;
            Action<int, int> evalBody = (idx, wid) => evaluate_slot(scratches[wid], ref results[idx], batch[idx], target[batch[idx]]);

            for (int round = 0; round < Rounds; ++round) {
                active.Clear();
                for (int i = 0; i < allVerts.Count; ++i) {
                    int vid = allVerts[i];
                    if (!done[vid]) active.Add(vid);
                }
                if (active.Count == 0) {
                    RoundsRun = round + 1;
                    break;
                }
                int moved = 0;
                while (active.Count > 0) {
                    int pos = 0;
                    nextActive.Clear();
                    while (pos < active.Count) {
                        if (CancelF()) return false;
                        conflicts.BeginRound();
                        batch.Clear();
                        int consecConflicts = 0;
                        while (pos < active.Count && batch.Count < window && !conflicts.HasWide) {
                            int vid = active[pos++];
                            AxisAlignedBox3d bx = move_box_with_fractions(vid, target[vid]);
                            ConflictProbes++;
                            if (conflicts.TryReserve(ref bx)) {
                                batch.Add(vid);
                                consecConflicts = 0;
                            } else {
                                nextActive.Add(vid);
                                if (++consecConflicts >= AlphaWrapVertexRounds.MaxConsecutiveConflicts)
                                    break;
                            }
                        }
                        if (batch.Count == 0) continue;
                        if (RecordMoveOrder != null) RecordMoveOrder.AddRange(batch);
                        SubRoundsRun++;
                        AlphaWrapVertexRounds.Run(team, batch.Count, evalBody);
                        for (int idx = 0; idx < batch.Count; ++idx) {
                            ref SnapResult res = ref results[idx];
                            RefusedDegenerate += res.RefDeg;
                            RefusedFlip += res.RefFlip;
                            RefusedIntersection += res.RefInt;
                            if (!res.Accepted) continue;
                            commitRing.Clear();
                            Mesh.GetVtxTrianglesFast(res.Vid, commitRing);
                            Mesh.SetVertex(res.Vid, res.BestX);
                            for (int r = 0; r < commitRing.Count; ++r) {
                                int t = commitRing[r];
                                Index3i tv = Mesh.GetTriangle(t);
                                grid.Update(t, AlphaWrapVertexRounds.TriBox(Mesh.GetVertex(tv.a), Mesh.GetVertex(tv.b), Mesh.GetVertex(tv.c)));
                            }
                            moved++;
                            if (res.IsFull) done[res.Vid] = true;
                        }
                    }
                    var tmp = active; active = nextActive; nextActive = tmp;
                }
                RoundsRun = round + 1;
                if (moved == 0) break;
            }
            finish_counts(start, target);
            return true;
        }

        void finish_counts(Vector3d[] start, Vector3d[] target)
        {
            foreach (int vid in Mesh.VertexIndices()) {
                if (Mesh.GetVertex(vid) == target[vid] && target[vid].IsFinite) MovedFully++;
                else if (Mesh.GetVertex(vid) != start[vid]) MovedPartly++;
                else NotMoved++;
            }
        }

        // Closed bounding box containing all old 1-ring vertices of vid and all four trial positions (1, 1/2, 1/4, 1/8)
        // so that no tested triangle can ever lie outside it even after floating-point rounding of v + s * (goal - v).
        AxisAlignedBox3d move_box_with_fractions(int vid, Vector3d goal)
        {
            AxisAlignedBox3d bx = Mesh.GetVtxOneRingBounds(vid);
            Vector3d v = Mesh.GetVertex(vid);
            bx.Contain(goal);
            Vector3d d = goal - v;
            bx.Contain(v + 0.5 * d);
            bx.Contain(v + 0.25 * d);
            bx.Contain(v + 0.125 * d);
            return bx;
        }

        // Read-only evaluation of one vertex move (all four fractions in order) against the sub-round-start state.
        void evaluate_slot(SnapScratch sc, ref SnapResult res, int vid, Vector3d goal)
        {
            res.Vid = vid;
            res.Accepted = false;
            res.IsFull = false;
            res.RefDeg = res.RefFlip = res.RefInt = 0;

            Vector3d v = Mesh.GetVertex(vid);
            if (!goal.IsFinite || v == goal) return;

            sc.Ring.Clear();
            Mesh.GetVtxTrianglesFast(vid, sc.Ring);
            sc.Ids.Clear();
            sc.OldTris.Clear();
            sc.OldNormals.Clear();
            sc.HasOldNormal.Clear();
            int rn = sc.Ring.Count;
            for (int r = 0; r < rn; ++r) {
                Index3i tv = Mesh.GetTriangle(sc.Ring[r]);
                sc.Ids.Add(tv);
                Triangle3d o = new Triangle3d(Mesh.GetVertex(tv.a), Mesh.GetVertex(tv.b), Mesh.GetVertex(tv.c));
                sc.OldTris.Add(o);
                if (CheckFlip) {
                    bool okN = AlphaWrapFeaturePass.UnitNormal(o, out Vector3d no);
                    sc.HasOldNormal.Add(okN);
                    sc.OldNormals.Add(no);
                }
            }

            for (int fi = 0; fi < Fractions.Length; ++fi) {
                double s = Fractions[fi];
                Vector3d x = s == 1.0 ? goal : v + s * (goal - v);
                if (x == v) break;
                if (!x.IsFinite) continue;

                sc.NewTris.Clear();
                bool ok = true;
                for (int r = 0; r < rn; ++r) {
                    Index3i tv = sc.Ids[r];
                    Triangle3d o = sc.OldTris[r];
                    Triangle3d nt = new Triangle3d(tv.a == vid ? x : o.V0, tv.b == vid ? x : o.V1, tv.c == vid ? x : o.V2);
                    Vector3d nn = default(Vector3d);
                    bool hasNN = false;
                    if (CheckDegenerate) {
                        if (!(MathUtil.Area(nt.V0, nt.V1, nt.V2) >= minArea) || !AlphaWrapFeaturePass.NotDegenerate(nt, out nn)) {
                            res.RefDeg++; ok = false; break;
                        }
                        hasNN = true;
                    }
                    if (CheckFlip && (!sc.HasOldNormal[r] || (!hasNN && !AlphaWrapFeaturePass.UnitNormal(nt, out nn)) || !(nn.Dot(sc.OldNormals[r]) > 0))) {
                        res.RefFlip++; ok = false; break;
                    }
                    sc.NewTris.Add(nt);
                }
                if (!ok) continue;
                if (CheckIntersections && !AlphaWrapVertexRounds.ClearReadOnly(Mesh, grid, sc.GridBuf, sc.Ids, sc.NewTris, sc.TriBoxes, sc.Ring)) {
                    res.RefInt++; continue;
                }
                res.Accepted = true;
                res.BestX = x;
                res.IsFull = (s == 1.0);
                return;
            }
        }

        // the degenerate area and the grid of the current mesh
        void Prepare()
        {
            double diag = MeshRepairMetrics.TriangleBounds(Mesh).DiagonalLength;
            minArea = 1e-12 * diag * diag;
            grid = AlphaWrapFeaturePass.BuildGrid(Mesh);
        }

        /// <summary> (tests) the checked move of vertex vid to x on Mesh (true: moved); the grid is built on the first call and kept up to date by the moves </summary>
        internal bool TestMove(int vid, Vector3d x)
        {
            if (grid == null)
                Prepare();
            return try_move(vid, x);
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
        readonly List<AxisAlignedBox3d> triBoxes = new List<AxisAlignedBox3d>();
        readonly TriangleHashGrid.QueryBuffer serialBuf = new TriangleHashGrid.QueryBuffer();

        // moves vid to x if the moved one ring passes the checks (each ring triangle against its own old shape)
        bool try_move(int vid, Vector3d x)
        {
            if (!x.IsFinite) return false;
            ring.Clear(); ids.Clear(); tris.Clear();
            Mesh.GetVtxTrianglesFast(vid, ring);
            foreach (int t in ring) {
                Index3i tv = Mesh.GetTriangle(t);
                Triangle3d o = new Triangle3d(Mesh.GetVertex(tv.a), Mesh.GetVertex(tv.b), Mesh.GetVertex(tv.c));
                Triangle3d nt = new Triangle3d(tv.a == vid ? x : o.V0, tv.b == vid ? x : o.V1, tv.c == vid ? x : o.V2);
                Vector3d no, nn = default(Vector3d);
                bool hasNN = false;
                if (CheckDegenerate) {
                    if (!(MathUtil.Area(nt.V0, nt.V1, nt.V2) >= minArea) || !AlphaWrapFeaturePass.NotDegenerate(nt, out nn)) {
                        RefusedDegenerate++; return false;
                    }
                    hasNN = true;
                }
                if (CheckFlip && (!AlphaWrapFeaturePass.UnitNormal(o, out no) || (!hasNN && !AlphaWrapFeaturePass.UnitNormal(nt, out nn)) || !(nn.Dot(no) > 0))) {
                    RefusedFlip++; return false;
                }
                ids.Add(tv); tris.Add(nt);
            }
            if (CheckIntersections && !AlphaWrapVertexRounds.ClearReadOnly(Mesh, grid, serialBuf, ids, tris, triBoxes, ring)) {
                RefusedIntersection++; return false;
            }
            Mesh.SetVertex(vid, x);
            for (int i = 0; i < ring.Count; ++i)
                grid.Update(ring[i], CheckIntersections ? triBoxes[i] : AlphaWrapVertexRounds.TriBox(tris[i].V0, tris[i].V1, tris[i].V2));
            return true;
        }
    }
}
