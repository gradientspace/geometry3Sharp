using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;

namespace geometry3Sharp.Tests
{
    // the second set of steps of the pipeline fuzzer (#1786, part 2): the operations of part 1 that the first set does not cover. As the
    // first set, the parameters are fractions of the extent of the input, drawn from the step's seed. These classes depend on the library and
    // on the harness (ScenarioParts) only, not on the scenario test files (S3, S4), so the PRs of those do not touch them

    /// <summary> the tool of a Boolean step: a box or a cylinder of 0.3 to 0.7 of the input's extent, placed so that it overlaps the input's box </summary>
    internal static class BooleanTool
    {
        internal static DMesh3 Make(DMesh3 m, Random rng)
        {
            AxisAlignedBox3d b = m.GetBounds();
            double e = b.MaxDim;
            var c = new Vector3d(b.Center.x + (rng.NextDouble() - 0.5) * 0.8 * b.Width, b.Center.y + (rng.NextDouble() - 0.5) * 0.8 * b.Height,
                b.Center.z + (rng.NextDouble() - 0.5) * 0.8 * b.Depth);
            double sx = e * (0.15 + 0.2 * rng.NextDouble()), sy = e * (0.15 + 0.2 * rng.NextDouble()), sz = e * (0.15 + 0.2 * rng.NextDouble());
            if (rng.Next(2) == 0)
                return ScenarioParts.Box(new Vector3d(c.x - sx, c.y - sy, c.z - sz), new Vector3d(c.x + sx, c.y + sy, c.z + sz));
            return ScenarioParts.Cylinder(c.x, c.y, c.z - sz, c.z + sz, Math.Min(sx, sy), 12 + rng.Next(12));
        }

        internal static ExactMeshBoolean.Operations Operation(Random rng) =>
            new[] { ExactMeshBoolean.Operations.Union, ExactMeshBoolean.Operations.Difference, ExactMeshBoolean.Operations.Intersection }[rng.Next(3)];

        // a Boolean step applies to a clean closed solid (the Booleans' documented input; an open patch or a remeshed sheet is not one)
        internal static bool Applies(DMesh3 m) => m.TriangleCount > 0 && m.IsClosed() && MeshRobustRepair.NotCleanReason(m) == "";
    }

    /// <summary>
    /// ExactMeshBoolean with a procedural tool (BooleanTool), union, difference or intersection. Success is closed; with RoundingClean and no
    /// Contacts it is a clean solid, except for the documented rounding residue of RoundingClean (an inside-out sliver at coarse coordinates, eg
    /// the UTM frame: then no solid is claimed). An empty result (eg the intersection of solids that only touch) and BudgetExceeded are a no-op;
    /// any other status on a clean closed solid is a finding (in the exact code: an issue only, #1786)
    /// </summary>
    public sealed class ExactBooleanStep : PipelineStep
    {
        public override string Name => "ExactBoolean";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            DMesh3 tool = BooleanTool.Make(m, rng);
            ExactMeshBoolean.Operations op = BooleanTool.Operation(rng);
            if (!BooleanTool.Applies(m)) return FuzzStepResult.Skip();
            var b = new ExactMeshBoolean(m, tool, op);
            bool ok = b.Compute();
            if (!ok) {
                if (b.Status == ExactMeshBoolean.BooleanStatus.BudgetExceeded) return FuzzStepResult.Skip();
                return FuzzStepResult.Fail(op + ": status " + b.Status + " " + b.Error);
            }
            string volErr = BooleanVolumeCheck.Check(m, tool, op, b.Result);
            if (volErr != null) return FuzzStepResult.Fail(volErr);
            if (b.Result == null || b.Result.TriangleCount == 0) return FuzzStepResult.Skip();
            // (RoundingClean: the rounded result has no intersection, degenerate triangle or false contact; it exempts the contacts where solids
            // touch, which NotCleanReason counts as self-intersections, and says nothing about the orientation: see its doc)
            bool solid = b.RoundingClean && b.Contacts == 0 && MeshRobustRepair.NotCleanReason(b.Result, false) != "inside-out components";
            return new FuzzStepResult { Mesh = b.Result, Keeps = true, Solid = solid };
        }
    }

    /// <summary>
    /// SolidBooleanPipeline with a procedural tool (BooleanTool). ResultKind Solid is a clean solid, SolidWithContacts a valid solid with contacts
    /// (no clean one promised); the empty kinds are a no-op. Documented refusals are a no-op too: BooleanFailed with BudgetExceeded or
    /// RoundingNotClean (the pipeline rounds strictly), and SolidNotClean whose only defect is the inside-out rounding residue of
    /// ExactMeshBoolean.RoundingClean (kept, closed, no solid claimed). Any other failed status or SolidNotClean on clean closed solids is a
    /// finding (an issue only, #1786)
    /// </summary>
    public sealed class SolidBooleanStep : PipelineStep
    {
        public override string Name => "SolidBoolean";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            DMesh3 tool = BooleanTool.Make(m, rng);
            ExactMeshBoolean.Operations op = BooleanTool.Operation(rng);
            if (!BooleanTool.Applies(m)) return FuzzStepResult.Skip();
            var p = new SolidBooleanPipeline(m, tool, op);
            if (!p.Compute()) {
                if (p.Status == SolidBooleanPipeline.PipelineStatus.BooleanFailed && (p.BooleanStatus == ExactMeshBoolean.BooleanStatus.BudgetExceeded
                    || p.BooleanStatus == ExactMeshBoolean.BooleanStatus.RoundingNotClean)) return FuzzStepResult.Skip();
                return FuzzStepResult.Fail(op + ": status " + p.Status + " (" + p.BooleanStatus + ") " + p.Error);
            }
            switch (p.Report.ResultKind) {
                case SolidBooleanResultKind.Solid: {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, p.Result);
                    if (volErr != null) return FuzzStepResult.Fail(volErr);
                    return new FuzzStepResult { Mesh = p.Result, Keeps = true, Solid = true };
                }
                case SolidBooleanResultKind.SolidWithContacts: {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, p.Result);
                    if (volErr != null) return FuzzStepResult.Fail(volErr);
                    return new FuzzStepResult { Mesh = p.Result, Keeps = true };
                }
                case SolidBooleanResultKind.SolidNotClean when MeshRobustRepair.NotCleanReasons(p.Result) == "inside-out components": {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, p.Result);
                    if (volErr != null) return FuzzStepResult.Fail(volErr);
                    return new FuzzStepResult { Mesh = p.Result, Keeps = true };
                }
                case SolidBooleanResultKind.EmptyExact: {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, null, allowRoundingCollapse: false);
                    if (volErr != null) return FuzzStepResult.Fail(volErr);
                    return FuzzStepResult.Skip();
                }
                case SolidBooleanResultKind.EmptyAfterRounding: {
                    string volErr = BooleanVolumeCheck.Check(m, tool, op, null, allowRoundingCollapse: true);
                    if (volErr != null) return FuzzStepResult.Fail(volErr);
                    return FuzzStepResult.Skip();
                }
                default:
                    return FuzzStepResult.Fail(op + ": " + p.Report.ResultKind + " (" + p.Report.NotCleanReason + ")");
            }
        }
    }

    /// <summary>
    /// MeshRobustRepair of a copy: Apply() true is a clean solid (closed) unless ResultReason names a defect (an unclean solidify result,
    /// documented: then nothing is claimed); false with a ResultReason is a documented refusal (a no-op), false without one is a finding
    /// </summary>
    public sealed class RobustRepairStep : PipelineStep
    {
        public override string Name => "RobustRepair";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            var r = new MeshRobustRepair(new DMesh3(m));
            bool ok = r.Apply();
            if (!ok) return string.IsNullOrEmpty(r.ResultReason) ? FuzzStepResult.Fail("Apply() false without a ResultReason") : FuzzStepResult.Skip();
            if (r.Mesh == null || r.Mesh.TriangleCount == 0) return FuzzStepResult.Fail("Apply() true with an empty result");
            return new FuzzStepResult { Mesh = new DMesh3(r.Mesh, true), Keeps = r.ResultReason == "", Solid = r.ResultReason == "" };
        }
    }

    /// <summary>
    /// QuadRemesher (its own CrossField) at a target edge of 0.06 to 0.14 of the extent, the quads triangulated (DPolyMesh.ToDMesh3). Success on a
    /// closed input is closed (NoFaces is the documented status where the faces do not close up), and covers the input: at least half of its
    /// area (the quads cut the curved parts: 0.93 to 0.99 of it on the fuzzer's inputs). NoFaces is a no-op, except on an open input whose
    /// faces (kept in Result) cover 0.9 of it or more (#2063: NoFaces there means a low coverage), and so are the field's failures
    /// (FieldFailed, PositionFieldFailed) on an input that is not a clean closed solid (a degenerate or non-manifold mesh, an open sheet the
    /// earlier steps left); on a clean closed solid they are findings. Inputs above 6000 triangles are skipped (the step's time)
    /// </summary>
    public sealed class QuadRemeshStep : PipelineStep
    {
        static double AreaOf(DMesh3 m) { double a = 0; foreach (int t in m.TriangleIndices()) a += m.GetTriArea(t); return a; }
        /// <summary>
        /// #2063: on a coarse open mesh with a target below its edges, Success covered 0.4 % of it (an open input was not refined and run
        /// again). Fixed: Success on an open input covers at least QuadRemesher.MinOpenCoverage of each component, so the coverage of an open
        /// input is judged too (true); false skips that check (the step as it ran before the fix)
        /// </summary>
        public bool JudgeOpenCoverage = true;
        public override string Name => "QuadRemesh";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            double edge = Extent(m) * (0.06 + 0.08 * rng.NextDouble());
            if (m.TriangleCount > 6000) return FuzzStepResult.Skip();
            var q = new QuadRemesher(new DMesh3(m)) { TargetEdgeLength = edge };
            QuadRemeshStatus s = q.Compute();
            switch (s) {
                case QuadRemeshStatus.Success:
                    DMesh3 t = q.Result.ToDMesh3(out int[] _);
                    double cover = AreaOf(t) / AreaOf(m);
                    if (!(cover >= 0.5) && (IsClosedMesh(m) || JudgeOpenCoverage))
                        return FuzzStepResult.Fail("Success covers " + cover.ToString("F3") + " of the input's area (" + q.Result.FaceCount + " faces)");
                    return new FuzzStepResult { Mesh = new DMesh3(t, true), Keeps = true };
                case QuadRemeshStatus.FieldFailed:
                case QuadRemeshStatus.PositionFieldFailed:
                    if (IsClosedMesh(m) && MeshRobustRepair.NotCleanReason(m) == "")
                        return FuzzStepResult.Fail("status " + s + " (field " + q.FieldStatus + ") on a clean closed solid: " + q.Error);
                    return FuzzStepResult.Skip();
                case QuadRemeshStatus.NoFaces:
                    // (on an open input, NoFaces with faces is the fail-closed status of a low coverage, #2063: faces over most of the input
                    // contradict it)
                    if (JudgeOpenCoverage && !IsClosedMesh(m) && q.Result != null && q.Result.FaceCount > 0) {
                        double faces = AreaOf(q.Result.ToDMesh3(out int[] _)) / AreaOf(m);
                        if (faces >= 0.9) return FuzzStepResult.Fail("NoFaces on an open input whose faces cover " + faces.ToString("F3") + " of it: " + q.Error);
                    }
                    return FuzzStepResult.Skip();
                default:
                    return FuzzStepResult.Fail("status " + s + " " + q.Error);
            }
        }
    }

    /// <summary>
    /// RemeshQualityPass against the input (MaxDeviation 0.002 to 0.01 of the extent): Improved or Unchanged; its guards keep a closed mesh closed
    /// and a clean solid clean (PreventSelfIntersections is on by default)
    /// </summary>
    public sealed class RemeshQualityStep : PipelineStep
    {
        public override string Name => "RemeshQuality";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            double dev = Extent(m) * (0.002 + 0.008 * rng.NextDouble());
            bool clean = IsClosedMesh(m) && MeshRobustRepair.NotCleanReason(m) == "";
            var work = new DMesh3(m);
            RemeshQualityResult r = new RemeshQualityPass(work, m) { MaxDeviation = dev }.Compute();
            if (r.Status == RemeshQualityStatus.Unchanged) return new FuzzStepResult { Mesh = work, Keeps = true, Solid = clean };
            if (r.Status != RemeshQualityStatus.Improved) return FuzzStepResult.Fail("status " + r.Status + " " + r.Error);
            return new FuzzStepResult { Mesh = new DMesh3(work, true), Keeps = true, Solid = clean };
        }
    }

    /// <summary>
    /// the "profile" input of the pipeline fuzzer: a 2D outline with a hole (QualityMesh2, MinAngle 25), extruded along z (MeshExtrudeMesh): a
    /// closed prism with straight walls and flat caps. Size: the outline's vertex count (6 to 24); Variant: the outline's waviness and the hole
    /// </summary>
    public static class ProfileInput
    {
        public static DMesh3 Build(int size, int variant)
        {
            var input = new ConstrainedMesh2Input();
            int n = size;
            double wave = 0.1 + 0.05 * (variant % 4);
            for (int i = 0; i < n; ++i) {
                double a = 2 * Math.PI * i / n, rad = 1 + wave * Math.Cos(3 * a + variant);
                input.Points.Add(new Vector2d(rad * Math.Cos(a), 0.7 * rad * Math.Sin(a)));
            }
            input.Rings.Add(new Mesh2Ring(Enumerable.Range(0, n).ToArray()));
            int h = 5 + variant % 4;
            double hr = 0.25 + 0.05 * (variant % 3), hx = 0.1 * ((variant % 5) - 2);
            for (int i = 0; i < h; ++i) {
                double a = 2 * Math.PI * i / h;
                input.Points.Add(new Vector2d(hx + hr * Math.Cos(a), 0.7 * hr * Math.Sin(a)));
            }
            input.Rings.Add(new Mesh2Ring(Enumerable.Range(n, h).ToArray(), true));
            ConstrainedTriangulation2Result r = new QualityMesh2 { MinAngle = 25, MaxArea = 0.05 }.Compute(input);
            if (r.Status != Triangulation2Status.Success) throw new InvalidOperationException("profile " + size + " " + variant + ": " + r.Status);
            DMesh3 flat = r.Mesh.ToDMesh3(false);
            // (the caps' normals: the extrusion goes up, along +z, from the side the normals point to)
            bool up = flat.GetTriNormal(flat.TriangleIndices().First()).z > 0;
            double height = 0.3 + 0.1 * (variant % 3);
            var extrude = new MeshExtrudeMesh(flat) { ExtrudedPositionF = (p, nrm, id) => p + new Vector3d(0, 0, height), IsPositiveOffset = up };
            if (!extrude.Extrude()) throw new InvalidOperationException("profile " + size + " " + variant + ": the extrusion failed");
            return extrude.Mesh;
        }
    }
}
