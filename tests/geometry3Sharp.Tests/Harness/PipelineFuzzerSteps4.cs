using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;

namespace geometry3Sharp.Tests
{
    // the fourth set of steps of the pipeline fuzzer (Brief B items 3 & 4):
    //   - BooleanVolumeCheck: volume plausibility for all Boolean steps (ExactBoolean, SolidBoolean, NearDegenerate*),
    //   - NearDegenerateTool / NearDegenerateExactBooleanStep / NearDegenerateSolidBooleanStep:
    //       0 = touching at 2^-k (k = 10..40), 1 = coplanar overlapping faces, 2 = copy rotated by a tiny angle,
    //       3 = slivers, 4 = input Booleaned with itself,
    //   - FarOffsetStep: parks the solid at the UTM far offset (632117.25, 5712043.5, 113.75) for subsequent steps.

    /// <summary>
    /// Scale-relative volume plausibility checks for Booleans on clean, positively oriented closed solids A and B:
    ///   - Union:        max(vol A, vol B) - tol <= vol(A u B) <= vol A + vol B + tol (never EmptyExact on positive solids)
    ///   - Intersection: -tol <= vol(A n B) <= min(vol A, vol B) + tol (for A == B, equals vol A within tol; never EmptyExact)
    ///   - Difference:   max(0, vol A - vol B) - tol <= vol(A \ B) <= vol A + tol (empty only when vol A <= vol B + emptyTol; for A == B, must be empty)
    /// </summary>
    public static class BooleanVolumeCheck
    {
        public static double Tolerance(DMesh3 a, DMesh3 b, double volA, double volB)
        {
            AxisAlignedBox3d box = MeshRepairMetrics.TriangleBounds(a);
            box.Contain(MeshRepairMetrics.TriangleBounds(b));
            double diag = box.DiagonalLength;
            double maxAbs = Math.Max(box.Min.Abs.MaxAbs, box.Max.Abs.MaxAbs);
            double ulp = Math.Max(maxAbs, diag) * MathUtil.Epsilon;
            double areas = Invariance.Area(a) + Invariance.Area(b);
            return 4.0 * (1e-5 * diag + 64.0 * ulp) * areas + 1e-9 * (Math.Abs(volA) + Math.Abs(volB));
        }

        // Pure floating-point divergence-theorem volume noise (without SafeRounding's 1e-5 * diag displacement term),
        // used when the pipeline reports EmptyExact so a thin sliver cannot be silently dropped as exact-empty.
        public static double ExactVolumeNoise(DMesh3 a, DMesh3 b, double volA, double volB)
        {
            AxisAlignedBox3d box = MeshRepairMetrics.TriangleBounds(a);
            box.Contain(MeshRepairMetrics.TriangleBounds(b));
            double diag = box.DiagonalLength;
            double maxAbs = Math.Max(box.Min.Abs.MaxAbs, box.Max.Abs.MaxAbs);
            double ulp = Math.Max(maxAbs, diag) * MathUtil.Epsilon;
            double areas = Invariance.Area(a) + Invariance.Area(b);
            return 256.0 * ulp * areas + 1e-9 * (Math.Abs(volA) + Math.Abs(volB));
        }

        /// <summary>
        /// null when plausible, otherwise an error message describing the violated inequality.
        /// Set allowRoundingCollapse to false when the caller reports EmptyExact (the exact result itself is claimed empty, not collapsed by SafeRounding).
        /// </summary>
        public static string Check(DMesh3 a, DMesh3 b, ExactMeshBoolean.Operations op, DMesh3 result, bool isSelf = false, bool allowRoundingCollapse = true)
        {
            double volA = Invariance.Volume(a), volB = Invariance.Volume(b);
            if (!(volA > 0) || !(volB > 0) || double.IsInfinity(volA) || double.IsInfinity(volB))
                return null;
            double tol = Tolerance(a, b, volA, volB);
            bool empty = result == null || result.TriangleCount == 0;

            if (empty) {
                double emptyTol = allowRoundingCollapse ? tol : ExactVolumeNoise(a, b, volA, volB);
                switch (op) {
                    case ExactMeshBoolean.Operations.Union:
                        if (!allowRoundingCollapse || Math.Max(volA, volB) > emptyTol)
                            return FormattableString.Invariant($"Union returned empty on positive solids (volA={volA:G6}, volB={volB:G6}, emptyTol={emptyTol:G3}, allowRoundingCollapse={allowRoundingCollapse})");
                        return null;
                    case ExactMeshBoolean.Operations.Difference:
                        if (!isSelf && volA > volB + emptyTol)
                            return FormattableString.Invariant($"Difference returned empty although volA={volA:G6} > volB={volB:G6} + emptyTol {emptyTol:G3} (allowRoundingCollapse={allowRoundingCollapse})");
                        return null;
                    case ExactMeshBoolean.Operations.Intersection:
                        if (isSelf && (!allowRoundingCollapse || volA > emptyTol))
                            return FormattableString.Invariant($"Self-intersection returned empty (volA={volA:G6}, emptyTol={emptyTol:G3}, allowRoundingCollapse={allowRoundingCollapse})");
                        return null;
                    default:
                        return null;
                }
            }

            double volR = Invariance.Volume(result);
            if (double.IsNaN(volR) || double.IsInfinity(volR))
                return op + ": non-finite result volume";

            switch (op) {
                case ExactMeshBoolean.Operations.Union: {
                    double lo = Math.Max(volA, volB) - tol;
                    double hi = volA + volB + tol;
                    if (volR < lo || volR > hi)
                        return FormattableString.Invariant($"Union volume {volR:G6} outside [{lo:G6}, {hi:G6}] (volA={volA:G6}, volB={volB:G6}, tol={tol:G3})");
                    if (isSelf && Math.Abs(volR - volA) > tol)
                        return FormattableString.Invariant($"Self-union volume {volR:G6} differs from volA={volA:G6} (tol={tol:G3})");
                    return null;
                }
                case ExactMeshBoolean.Operations.Intersection: {
                    double hi = Math.Min(volA, volB) + tol;
                    if (volR < -tol || volR > hi)
                        return FormattableString.Invariant($"Intersection volume {volR:G6} outside [0, {hi:G6}] (volA={volA:G6}, volB={volB:G6}, tol={tol:G3})");
                    if (isSelf && Math.Abs(volR - volA) > tol)
                        return FormattableString.Invariant($"Self-intersection volume {volR:G6} differs from volA={volA:G6} (tol={tol:G3})");
                    return null;
                }
                case ExactMeshBoolean.Operations.Difference: {
                    if (isSelf)
                        return FormattableString.Invariant($"Self-difference returned non-empty mesh ({result.TriangleCount} triangles, volR={volR:G6}, volA={volA:G6})");
                    double lo = Math.Max(0.0, volA - volB) - tol;
                    double hi = volA + tol;
                    if (volR < lo || volR > hi)
                        return FormattableString.Invariant($"Difference volume {volR:G6} outside [{lo:G6}, {hi:G6}] (volA={volA:G6}, volB={volB:G6}, tol={tol:G3})");
                    return null;
                }
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// Procedural near-degenerate second operands for Booleans (Brief B item 3), all scale-relative so 2^k invariance holds:
    ///   0: touching / grazing at 2^-k (k = 10..40) of extent (both +gap and -gap)
    ///   1: coplanar overlapping faces (axis-aligned shared bounding face or exact prism on a triangle of m)
    ///   2: copy of m rotated by a tiny angle (2^-10 .. 2^-29 degrees) about its center
    ///   3: clean closed sliver wedge / thin slab crossing m (thickness 2^-10 .. 2^-22 of extent)
    ///   4: exact copy of m (input Booleaned with itself)
    /// </summary>
    internal static class NearDegenerateTool
    {
        internal const int ModeCount = 5;

        internal static DMesh3 Make(DMesh3 m, Random rng, out bool isSelf, out string kind)
        {
            isSelf = false;
            int mode = rng.Next(ModeCount);
            AxisAlignedBox3d a = MeshRepairMetrics.TriangleBounds(m);
            double e = a.MaxDim;
            if (!(e > 0)) { kind = "empty"; return null; }

            switch (mode) {
                case 0: {
                    int k = 10 + rng.Next(31); // k in [10, 40]
                    int axis = rng.Next(3);
                    bool hiSide = rng.Next(2) == 0;
                    bool penetrate = rng.Next(2) == 0;
                    double gap = Math.Pow(2.0, -k) * e;
                    double depth = 0.4 * e;
                    Vector3d lo = a.Center - 0.3 * new Vector3d(a.Width, a.Height, a.Depth);
                    Vector3d hi = a.Center + 0.3 * new Vector3d(a.Width, a.Height, a.Depth);
                    // ensure non-zero size on all axes even if a is thin along one axis
                    for (int c = 0; c < 3; ++c) {
                        if (hi[c] - lo[c] < 0.1 * e) {
                            lo[c] = a.Center[c] - 0.2 * e;
                            hi[c] = a.Center[c] + 0.2 * e;
                        }
                    }
                    if (hiSide) {
                        double face = a.Max[axis] + (penetrate ? -gap : gap);
                        lo[axis] = face;
                        hi[axis] = face + depth;
                    } else {
                        double face = a.Min[axis] + (penetrate ? gap : -gap);
                        hi[axis] = face;
                        lo[axis] = face - depth;
                    }
                    kind = "touching-2^-" + k + (penetrate ? "-in" : "-out");
                    return BooleanFuzzShapes.Box(lo, hi);
                }
                case 1: {
                    bool useTriPrism = rng.Next(2) == 0;
                    if (useTriPrism) {
                        DMesh3 prism = MakeCoplanarTrianglePrism(m, rng, e);
                        if (prism != null) {
                            kind = "coplanar-tri-prism";
                            return prism;
                        }
                    }
                    int axis = rng.Next(3);
                    bool hiSide = rng.Next(2) == 0;
                    bool inward = rng.Next(2) == 0;
                    double depth = 0.4 * e;
                    Vector3d lo = a.Center - 0.35 * new Vector3d(a.Width, a.Height, a.Depth);
                    Vector3d hi = a.Center + 0.35 * new Vector3d(a.Width, a.Height, a.Depth);
                    for (int c = 0; c < 3; ++c) {
                        if (hi[c] - lo[c] < 0.1 * e) {
                            lo[c] = a.Center[c] - 0.2 * e;
                            hi[c] = a.Center[c] + 0.2 * e;
                        }
                    }
                    if (hiSide) {
                        if (inward) { lo[axis] = a.Max[axis] - depth; hi[axis] = a.Max[axis]; }
                        else { lo[axis] = a.Max[axis]; hi[axis] = a.Max[axis] + depth; }
                    } else {
                        if (inward) { lo[axis] = a.Min[axis]; hi[axis] = a.Min[axis] + depth; }
                        else { lo[axis] = a.Min[axis] - depth; hi[axis] = a.Min[axis]; }
                    }
                    kind = "coplanar-box";
                    return BooleanFuzzShapes.Box(lo, hi);
                }
                case 2: {
                    int k = 10 + rng.Next(20); // 2^-10 .. 2^-29 degrees
                    double deg = Math.Pow(2.0, -k);
                    Vector3d axis = new Vector3d(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1);
                    if (axis.LengthSquared < 1e-12) axis = Vector3d.AxisZ;
                    kind = "tiny-rot-2^-" + k + "deg";
                    if (m.TriangleCount > 2000) return null;
                    return ScenarioParts.Rotated(m, a.Center, axis, deg);
                }
                case 3: {
                    int k = 10 + rng.Next(13); // thickness 2^-10 .. 2^-22 of extent
                    double thin = Math.Pow(2.0, -k) * e;
                    int axis = rng.Next(3);
                    double sx = 0.35 * e, sy = 0.35 * e, sz = 0.35 * e;
                    double shiftX = (rng.NextDouble() - 0.5) * 0.3 * a.Width;
                    double shiftY = (rng.NextDouble() - 0.5) * 0.3 * a.Height;
                    double shiftZ = (rng.NextDouble() - 0.5) * 0.3 * a.Depth;
                    Vector3d c = a.Center + new Vector3d(shiftX, shiftY, shiftZ);
                    kind = "sliver-2^-" + k;
                    return MakeSliverWedge(c, axis, sx, sy, sz, thin);
                }
                default: {
                    isSelf = true;
                    kind = "self";
                    if (m.TriangleCount > 2000) return null;
                    return new DMesh3(m);
                }
            }
        }

        // Clean closed triangular prism sharing exact base vertices (p0, p1, p2) with a seeded triangle of m
        static DMesh3 MakeCoplanarTrianglePrism(DMesh3 m, Random rng, double extent)
        {
            int[] tids = m.TriangleIndices().ToArray();
            if (tids.Length == 0) return null;
            int start = rng.Next(tids.Length);
            bool outward = rng.Next(2) == 0;
            double h = 0.25 * extent;
            for (int i = 0; i < Math.Min(tids.Length, 16); ++i) {
                int tid = tids[(start + i) % tids.Length];
                Vector3d p0 = Vector3d.Zero, p1 = Vector3d.Zero, p2 = Vector3d.Zero;
                m.GetTriVertices(tid, ref p0, ref p1, ref p2);
                // rescale edge differences by max abs before Cross/Normalize so extreme scales stay accurate and 2^k-invariant
                double s = Math.Max((p1 - p0).MaxAbs, (p2 - p0).MaxAbs);
                if (!(s > 0)) continue;
                Vector3d n = ((p1 - p0) / s).Cross((p2 - p0) / s);
                double len = n.Length;
                if (!(len > 1e-6)) continue;
                n /= len;
                Vector3d shift = (outward ? h : -h) * n;
                var prism = new DMesh3();
                int b0 = prism.AppendVertex(p0), b1 = prism.AppendVertex(p1), b2 = prism.AppendVertex(p2);
                int t0 = prism.AppendVertex(p0 + shift), t1 = prism.AppendVertex(p1 + shift), t2 = prism.AppendVertex(p2 + shift);
                if (outward) {
                    // base faces -n (touches m's triangle which faces +n), top faces +n
                    prism.AppendTriangle(b0, b2, b1);
                    prism.AppendTriangle(t0, t1, t2);
                    prism.AppendTriangle(b0, b1, t1); prism.AppendTriangle(b0, t1, t0);
                    prism.AppendTriangle(b1, b2, t2); prism.AppendTriangle(b1, t2, t1);
                    prism.AppendTriangle(b2, b0, t0); prism.AppendTriangle(b2, t0, t2);
                } else {
                    // base faces +n (coplanar and same orientation as m's triangle), top faces -n inside m
                    prism.AppendTriangle(b0, b1, b2);
                    prism.AppendTriangle(t0, t2, t1);
                    prism.AppendTriangle(b0, t1, b1); prism.AppendTriangle(b0, t0, t1);
                    prism.AppendTriangle(b1, t2, b2); prism.AppendTriangle(b1, t1, t2);
                    prism.AppendTriangle(b2, t0, b0); prism.AppendTriangle(b2, t2, t0);
                }
                return prism;
            }
            return null;
        }

        // Clean closed triangular prism / wedge whose thin axis has thickness `thin`, creating high-aspect-ratio sliver side triangles
        static DMesh3 MakeSliverWedge(Vector3d c, int thinAxis, double sx, double sy, double sz, double thin)
        {
            Vector3d u, v, w;
            double lu, lv;
            if (thinAxis == 0) { u = Vector3d.AxisY; v = Vector3d.AxisZ; w = Vector3d.AxisX; lu = sy; lv = sz; }
            else if (thinAxis == 1) { u = Vector3d.AxisZ; v = Vector3d.AxisX; w = Vector3d.AxisY; lu = sz; lv = sx; }
            else { u = Vector3d.AxisX; v = Vector3d.AxisY; w = Vector3d.AxisZ; lu = sx; lv = sy; }

            // right-handed (u x v == w): base at -0.5*thin*w, top at +0.5*thin*w
            Vector3d a0 = c - lu * u - lv * v - 0.5 * thin * w;
            Vector3d a1 = c + lu * u - 0.2 * lv * v - 0.5 * thin * w;
            Vector3d a2 = c - 0.1 * lu * u + lv * v - 0.5 * thin * w;
            Vector3d b0 = a0 + thin * w;
            Vector3d b1 = a1 + thin * w;
            Vector3d b2 = a2 + thin * w;
            var m = new DMesh3();
            int i0 = m.AppendVertex(a0), i1 = m.AppendVertex(a1), i2 = m.AppendVertex(a2);
            int j0 = m.AppendVertex(b0), j1 = m.AppendVertex(b1), j2 = m.AppendVertex(b2);
            m.AppendTriangle(i0, i2, i1);
            m.AppendTriangle(j0, j1, j2);
            m.AppendTriangle(i0, i1, j1); m.AppendTriangle(i0, j1, j0);
            m.AppendTriangle(i1, i2, j2); m.AppendTriangle(i1, j2, j1);
            m.AppendTriangle(i2, i0, j0); m.AppendTriangle(i2, j0, j2);
            return m;
        }
    }

    /// <summary>
    /// ExactMeshBoolean against a near-degenerate second operand (NearDegenerateTool: touching at 2^-k, coplanar overlapping faces,
    /// tiny-angle rotated copy, slivers, self-Boolean) with BooleanVolumeCheck. Runs in Similarity.All() frames as well.
    /// </summary>
    public sealed class NearDegenerateExactBooleanStep : PipelineStep
    {
        public override string Name => "NearDegenerateExactBoolean";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            if (!BooleanTool.Applies(m)) return FuzzStepResult.Skip();
            DMesh3 tool = NearDegenerateTool.Make(m, rng, out bool isSelf, out string kind);
            ExactMeshBoolean.Operations op = BooleanTool.Operation(rng);
            if (tool == null || !BooleanTool.Applies(tool)) return FuzzStepResult.Skip();
            var b = new ExactMeshBoolean(m, tool, op) { MaxPieces = 150000 };
            bool ok = b.Compute();
            if (!ok) {
                if (b.Status == ExactMeshBoolean.BooleanStatus.BudgetExceeded) return FuzzStepResult.Skip();
                return FuzzStepResult.Fail(kind + " " + op + ": status " + b.Status + " " + b.Error);
            }
            string volErr = BooleanVolumeCheck.Check(m, tool, op, b.Result, isSelf);
            if (volErr != null) return FuzzStepResult.Fail(kind + " " + volErr);
            if (b.Result == null || b.Result.TriangleCount == 0) return FuzzStepResult.Skip();
            bool solid = b.RoundingClean && b.Contacts == 0 && MeshRobustRepair.NotCleanReason(b.Result, false) != "inside-out components";
            return new FuzzStepResult { Mesh = b.Result, Keeps = true, Solid = solid };
        }
    }

    /// <summary>
    /// SolidBooleanPipeline against a near-degenerate second operand (NearDegenerateTool) with BooleanVolumeCheck and documented refusal checks.
    /// Runs in Similarity.All() frames as well.
    /// </summary>
    public sealed class NearDegenerateSolidBooleanStep : PipelineStep
    {
        public override string Name => "NearDegenerateSolidBoolean";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            if (!BooleanTool.Applies(m)) return FuzzStepResult.Skip();
            DMesh3 tool = NearDegenerateTool.Make(m, rng, out bool isSelf, out string kind);
            ExactMeshBoolean.Operations op = BooleanTool.Operation(rng);
            if (tool == null || !BooleanTool.Applies(tool)) return FuzzStepResult.Skip();
            var p = new SolidBooleanPipeline(m, tool, op) { ConfigureBoolean = b => b.MaxPieces = 150000 };
            if (!p.Compute()) {
                if (p.Status == SolidBooleanPipeline.PipelineStatus.BooleanFailed
                    && (p.BooleanStatus == ExactMeshBoolean.BooleanStatus.BudgetExceeded
                        || p.BooleanStatus == ExactMeshBoolean.BooleanStatus.RoundingNotClean))
                    return FuzzStepResult.Skip();
                return FuzzStepResult.Fail(kind + " " + op + ": status " + p.Status + " (" + p.BooleanStatus + ") " + p.Error);
            }
            switch (p.Report.ResultKind) {
                case SolidBooleanResultKind.Solid: {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, p.Result, isSelf);
                    if (volErr != null) return FuzzStepResult.Fail(kind + " " + volErr);
                    return new FuzzStepResult { Mesh = p.Result, Keeps = true, Solid = true };
                }
                case SolidBooleanResultKind.SolidWithContacts: {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, p.Result, isSelf);
                    if (volErr != null) return FuzzStepResult.Fail(kind + " " + volErr);
                    return new FuzzStepResult { Mesh = p.Result, Keeps = true };
                }
                case SolidBooleanResultKind.SolidNotClean when MeshRobustRepair.NotCleanReasons(p.Result) == "inside-out components": {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, p.Result, isSelf);
                    if (volErr != null) return FuzzStepResult.Fail(kind + " " + volErr);
                    return new FuzzStepResult { Mesh = p.Result, Keeps = true };
                }
                case SolidBooleanResultKind.EmptyExact: {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, null, isSelf, allowRoundingCollapse: false);
                    if (volErr != null) return FuzzStepResult.Fail(kind + " " + volErr);
                    return FuzzStepResult.Skip();
                }
                case SolidBooleanResultKind.EmptyAfterRounding: {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, null, isSelf, allowRoundingCollapse: true);
                    if (volErr != null) return FuzzStepResult.Fail(kind + " " + volErr);
                    return FuzzStepResult.Skip();
                }
                default:
                    return FuzzStepResult.Fail(kind + " " + op + ": " + p.Report.ResultKind + " (" + p.Report.NotCleanReason + ")");
            }
        }
    }

    /// <summary>
    /// Translates the solid to the UTM far offset (632117.25, 5712043.5, 113.75) (Brief B item 3: far offset 5712043.5) so all subsequent
    /// operations in the chain run at large coordinates. RunsInFrames is false because the step itself sets an absolute coordinate frame.
    /// </summary>
    public sealed class FarOffsetStep : PipelineStep
    {
        public static readonly Vector3d UtmOffset = new Vector3d(632117.25, 5712043.5, 113.75);
        public override string Name => "FarOffset";
        public override bool RunsInFrames => false;
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            double jx = (rng.NextDouble() - 0.5) * 2.0;
            double jy = (rng.NextDouble() - 0.5) * 2.0;
            double jz = (rng.NextDouble() - 0.5) * 2.0;
            AxisAlignedBox3d a = MeshRepairMetrics.TriangleBounds(m);
            double ext = a.MaxDim;
            if (!(ext >= 1e-3)) return FuzzStepResult.Skip();
            // place center near UtmOffset (idempotent if already far, so repeated FarOffset steps do not drift toward overflow)
            Vector3d target = UtmOffset + new Vector3d(jx, jy, jz) * ext;
            Vector3d shift = target - a.Center;
            var moved = new DMesh3(m);
            MeshTransforms.Translate(moved, shift);
            AxisAlignedBox3d tb = MeshRepairMetrics.TriangleBounds(moved);
            double newExt = tb.MaxDim;
            double newMax = Math.Max(tb.Min.Abs.MaxAbs, tb.Max.Abs.MaxAbs);
            if (newMax > 0 && newExt < newMax * 3e-11) return FuzzStepResult.Skip();
            return new FuzzStepResult { Mesh = moved, Keeps = true };
        }
    }
}
