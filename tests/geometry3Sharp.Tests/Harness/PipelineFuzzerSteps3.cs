using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using g3;
using gs;

namespace geometry3Sharp.Tests
{
    // the third set of steps of the pipeline fuzzer (Brief B step 1): the remaining high-use solid-preserving operations
    // (MeshMiteredOffset, MeshAlphaWrap, CertifiedRemesher, a solid-feeding STL-binary/OBJ/OFF/PLY round trip, and a similarity transform).
    // Parameters are fractions of the input's extent drawn from the step's seed, so every geometry step stays 2^k scale invariant.

    internal static class PipelineStepUtil
    {
        internal static double MaxAbsCoord(DMesh3 m)
        {
            double max = 0;
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                double a = Math.Max(Math.Abs(p.x), Math.Max(Math.Abs(p.y), Math.Abs(p.z)));
                if (a > max) max = a;
            }
            return max;
        }

        // Matches MeshAlphaWrap.outside_range (#2097): no subnormal coordinate (< 2^-1022), largest magnitude in [2^-128, 2^128],
        // and extent zero or at least 2^-40 of largest magnitude.
        internal static bool HasOutOfAlphaWrapRange(DMesh3 m)
        {
            const double minNormal = 2.2250738585072014e-308; // 2^-1022
            const double minCoord = 2.9387358770557188e-39;   // 2^-128
            const double maxCoord = 3.4028236692093846e38;    // 2^128
            const double minRelExtent = 9.0949470177292824e-13; // 2^-40
            double maxAbs = 0;
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                double ax = Math.Abs(p.x), ay = Math.Abs(p.y), az = Math.Abs(p.z);
                if ((ax > 0 && ax < minNormal) || (ay > 0 && ay < minNormal) || (az > 0 && az < minNormal))
                    return true;
                double a = Math.Max(ax, Math.Max(ay, az));
                if (a > maxAbs) maxAbs = a;
            }
            if (maxAbs > 0 && (maxAbs < minCoord || maxAbs > maxCoord)) return true;
            double ext = m.GetBounds().MaxDim;
            return ext > 0 && maxAbs > 0 && ext < minRelExtent * maxAbs;
        }

        // True if any two distinct vertices used by triangles cast to the same float32 position (subsumes intra-triangle collapses,
        // touching contacts where two manifold vertices share a position, and thin walls narrower than float32 spacing).
        internal static bool AnyDistinctVerticesCollideInFloat32(DMesh3 m)
        {
            var used = new HashSet<int>();
            foreach (int t in m.TriangleIndices()) {
                Index3i tri = m.GetTriangle(t);
                used.Add(tri.a); used.Add(tri.b); used.Add(tri.c);
            }
            var seen = new HashSet<Vector3f>();
            foreach (int v in used) {
                if (!seen.Add((Vector3f)m.GetVertex(v)))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// MeshMiteredOffset by 1% to 6% of the extent: Outward or Inward on a clean closed solid, DoubleSided on an open mesh (producing a closed
    /// solid). Documented refusals (Inward Empty, BudgetExceeded, ThinBladeRefusal #2062, uncancelled slivers/degenerates, distance below world
    /// fp resolution) are no-ops; any other failure or non-closed Success is a finding.
    /// </summary>
    public sealed class MiteredOffsetStep : PipelineStep
    {
        public override string Name => "MiteredOffset";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            bool outward = rng.Next(2) == 0;
            double frac = 0.01 + 0.05 * rng.NextDouble();
            double miterLimit = 2.0 + 3.0 * rng.NextDouble();
            if (m.TriangleCount > 1500) return FuzzStepResult.Skip();
            bool closed = IsClosedMesh(m);
            bool clean = closed && MeshRobustRepair.NotCleanReason(m) == "";
            if (closed && !clean) return FuzzStepResult.Skip();

            MeshMiteredOffset.OffsetModes mode = closed
                ? (outward ? MeshMiteredOffset.OffsetModes.Outward : MeshMiteredOffset.OffsetModes.Inward)
                : MeshMiteredOffset.OffsetModes.DoubleSided;

            var o = new MeshMiteredOffset {
                Mesh = m,
                Mode = mode,
                Distance = Extent(m) * frac,
                MiterLimit = miterLimit,
                SafeRounding = true,
                MaxPieces = 150000
            };
            bool ok = o.Compute();
            switch (o.Status) {
                case MeshMiteredOffset.OffsetStatus.Success:
                    if (!ok) return FuzzStepResult.Fail(mode + ": Success but Compute() returned false");
                    if (!o.RoundingClean) return FuzzStepResult.Fail(mode + ": Success with SafeRounding = true but RoundingClean = false");
                    if (o.Result == null || o.Result.TriangleCount == 0) return FuzzStepResult.Fail(mode + ": Success with empty result");
                    if (!o.Result.IsClosed()) return FuzzStepResult.Fail(mode + ": Success result is not closed");
                    return new FuzzStepResult { Mesh = o.Result, Keeps = true, Solid = o.Contacts == 0 };
                case MeshMiteredOffset.OffsetStatus.Empty:
                    if (!ok) return FuzzStepResult.Fail(mode + ": Empty but Compute() returned false");
                    if (mode == MeshMiteredOffset.OffsetModes.Inward) return FuzzStepResult.Skip();
                    return FuzzStepResult.Fail("Empty for " + mode);
                case MeshMiteredOffset.OffsetStatus.BudgetExceeded:
                    return FuzzStepResult.Skip();
                case MeshMiteredOffset.OffsetStatus.Failed:
                    if (o.Error == MeshMiteredOffset.ThinBladeRefusal) return FuzzStepResult.Skip();
                    return FuzzStepResult.Fail(mode + ": Failed: " + o.Error);
                case MeshMiteredOffset.OffsetStatus.InvalidInput:
                    if (o.Error != null && (o.Error.Contains("sliver") || (!closed && o.Error.Contains("degenerate"))))
                        return FuzzStepResult.Skip();
                    return FuzzStepResult.Fail(mode + ": InvalidInput: " + o.Error);
                case MeshMiteredOffset.OffsetStatus.InvalidParameters:
                    if (o.Error != null && o.Error.Contains("resolution")) return FuzzStepResult.Skip();
                    return FuzzStepResult.Fail(mode + ": InvalidParameters: " + o.Error);
                default:
                    return FuzzStepResult.Fail(mode + ": status " + o.Status + " " + o.Error);
            }
        }
    }

    /// <summary>
    /// MeshAlphaWrap with relative alpha in [8, 20] and alpha/offset in [10, 30] (capped at MaxEstimatedTriangles = 8000): accepts any finite
    /// mesh in the supported coordinate range and always produces a clean closed solid. Uses 2 carving threads when not serial so the harness
    /// exercises parallel-vs-serial determinism even on thread-pool runners.
    /// </summary>
    public sealed class AlphaWrapStep : PipelineStep
    {
        public override string Name => "AlphaWrap";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            double relAlpha = 8 + 12 * rng.NextDouble();
            double ratio = 10 + 20 * rng.NextDouble();
            bool refine = rng.Next(4) != 0;
            var w = new MeshAlphaWrap(m) {
                RelativeAlpha = relAlpha,
                RelativeOffset = relAlpha * ratio,
                MaxEstimatedTriangles = 8000,
                RefineNonManifold = refine,
                MaxThreads = gParallel.SerialOnThisThread ? 1 : 2
            };
            bool ok = w.Compute();
            switch (w.Status) {
                case MeshAlphaWrap.WrapStatus.Success:
                    if (!ok) return FuzzStepResult.Fail("Success but Compute() returned false");
                    if (w.Result == null || w.Result.TriangleCount == 0) return FuzzStepResult.Fail("Success with empty result");
                    return new FuzzStepResult { Mesh = w.Result, Keeps = true, Solid = true };
                case MeshAlphaWrap.WrapStatus.PointLimitReached:
                    if (w.Result == null || w.Result.TriangleCount == 0) return FuzzStepResult.Fail("PointLimitReached with empty result");
                    return new FuzzStepResult { Mesh = w.Result, Keeps = true, Solid = true };
                case MeshAlphaWrap.WrapStatus.InvalidInput:
                    if (PipelineStepUtil.HasOutOfAlphaWrapRange(m)) return FuzzStepResult.Skip();
                    return FuzzStepResult.Fail("InvalidInput on in-range mesh: " + w.Error);
                default:
                    return FuzzStepResult.Fail("status " + w.Status + " " + w.Error);
            }
        }
    }

    /// <summary>
    /// CertifiedRemesher on a clean closed solid (MaxBallRadius 6% to 20% of extent, MaxSamples = 12000): Certified guarantees zero violations
    /// and a clean closed solid; Uncertified (sharp creases below ~45 deg) and LimitReached are documented refusals (no-ops).
    /// </summary>
    public sealed class CertifiedRemeshStep : PipelineStep
    {
        public override string Name => "CertifiedRemesh";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            double frac = 0.06 + 0.14 * rng.NextDouble();
            double rho = 1.0 + 0.5 * rng.NextDouble();
            if (m.TriangleCount > 6000 || !IsClosedMesh(m) || MeshRobustRepair.NotCleanReason(m) != "") return FuzzStepResult.Skip();
            double rmax = Extent(m) * frac;
            var cr = new CertifiedRemesher {
                MaxBallRadius = rmax,
                RadiusEdgeBound = rho,
                MaxSamples = 12000
            };
            cr.Compute(m);
            switch (cr.Status) {
                case CertifiedRemesher.ResultStatus.Certified:
                    if (cr.Violations.Total != 0) return FuzzStepResult.Fail("Certified with " + cr.Violations.Total + " violations");
                    if (cr.Result == null || cr.Result.TriangleCount == 0) return FuzzStepResult.Fail("Certified with empty result");
                    return new FuzzStepResult { Mesh = cr.Result, Keeps = true, Solid = true };
                case CertifiedRemesher.ResultStatus.Uncertified:
                case CertifiedRemesher.ResultStatus.LimitReached:
                    return FuzzStepResult.Skip();
                case CertifiedRemesher.ResultStatus.InvalidInput: {
                    double maxAbs = PipelineStepUtil.MaxAbsCoord(m);
                    // MinSeparation defaults to MaxBallRadius / 16; documented refusal when below 2^-100 of largest coordinate or coords >= 2^1020
                    if (rmax / 16 <= maxAbs * 1e-29 || maxAbs >= 1e300) return FuzzStepResult.Skip();
                    return FuzzStepResult.Fail("InvalidInput on clean closed solid: " + cr.Error);
                }
                default:
                    return FuzzStepResult.Fail("status " + cr.Status + " " + cr.Error);
            }
        }
    }

    /// <summary>
    /// Write/read round trip over binary STL, OBJ, OFF, and PLY (ASCII and binary double) that feeds the deserialized mesh into the next step.
    /// RunsInFrames is false because binary STL stores float32 coordinates.
    /// </summary>
    public sealed class SolidIoRoundTripStep : PipelineStep
    {
        public override string Name => "SolidIoRoundTrip";
        public override bool RunsInFrames => false;
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            int fmt = rng.Next(4);
            bool binaryPly = rng.Next(2) == 0;
            string ext;
            WriteOptions wopt = WriteOptions.Defaults;
            bool isBinaryStl = false;
            switch (fmt) {
                case 0: ext = "stl"; wopt.bWriteBinary = true; isBinaryStl = true; break;
                case 1: ext = "obj"; break;
                case 2: ext = "off"; break;
                default: ext = "ply"; wopt.bWriteBinary = binaryPly; wopt.RealPrecisionDigits = 15; break;
            }
            AxisAlignedBox3d a = MeshRepairMetrics.TriangleBounds(m);
            double maxDim = a.MaxDim;
            double maxAbs = Math.Max(a.Min.Abs.MaxAbs, a.Max.Abs.MaxAbs);
            if (isBinaryStl) {
                // float32 has 24 bits of mantissa: skip meshes far from origin, outside float range, or where any two distinct used vertices collide in float32
                if (maxDim <= 0 || maxAbs > 1e3 * maxDim || maxAbs > 1e30 || maxDim < 1e-30 || PipelineStepUtil.AnyDistinctVerticesCollideInFloat32(m))
                    return FuzzStepResult.Skip();
            } else if (ext == "off") {
                // OFFWriter formats coordinates with fixed 15 decimal places (F15, error up to ~8.7e-16): skip tiny meshes below 1e-5 extent
                if (maxDim < 1e-5) return FuzzStepResult.Skip();
            }

            string label = isBinaryStl ? "stl-bin" : (ext == "ply" && binaryPly ? "ply-bin" : ext);
            string dir = Path.Combine(Path.GetTempPath(), "g3-fuzz-solid-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            DMesh3 back;
            try {
                string f = Path.Combine(dir, "m." + ext);
                IOWriteResult w = StandardMeshWriter.WriteMesh(f, m, wopt);
                if (w.code != IOCode.Ok) return FuzzStepResult.Fail("write " + label + ": " + w.code + " " + w.message);
                var builder = new DMesh3Builder();
                ReadOptions ropt = ReadOptions.Defaults;
                if (isBinaryStl) {
                    // Use IdenticalVertexWeld so BuildMesh_Auto's absolute 1e-6f crack weld is not triggered on small open meshes
                    ropt = new ReadOptions();
                    ropt.CustomFlags.Integers[STLReader.StrategyFlag] = (int)STLReader.Strategy.IdenticalVertexWeld;
                }
                IOReadResult r = StandardMeshReader.ReadFile(f, ropt, builder);
                if (r.code != IOCode.Ok) return FuzzStepResult.Fail("read " + label + ": " + r.code + " " + r.message);
                if (builder.Meshes.Count != 1) return FuzzStepResult.Fail(label + ": " + builder.Meshes.Count + " meshes read");
                back = builder.Meshes[0];
            } finally {
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }

            if (back.TriangleCount != m.TriangleCount)
                return FuzzStepResult.Fail(label + ": " + back.TriangleCount + " triangles read, " + m.TriangleCount + " written");
            AxisAlignedBox3d b = MeshRepairMetrics.TriangleBounds(back);
            double relTol = isBinaryStl ? 1e-5 : 1e-9;
            double tol = relTol * Math.Max(a.MaxDim, Math.Max(Math.Abs(a.Center.x) + Math.Abs(a.Center.y) + Math.Abs(a.Center.z), 1e-300));
            if (ext == "off") tol = Math.Max(tol, 2e-15);
            if (a.Min.Distance(b.Min) > tol || a.Max.Distance(b.Max) > tol)
                return FuzzStepResult.Fail(label + ": bounds changed by " + Math.Max(a.Min.Distance(b.Min), a.Max.Distance(b.Max)) + " (tol " + tol + ")");
            return new FuzzStepResult { Mesh = new DMesh3(back, true), Keeps = true };
        }
    }

    /// <summary>
    /// Applies a seeded similarity transform (rotation, uniform scale, and/or translation including UTM-scale shifts) and passes the transformed
    /// solid on to subsequent steps. RunsInFrames is false because the step itself changes the coordinate frame.
    /// </summary>
    public sealed class SimilarityTransformStep : PipelineStep
    {
        public override string Name => "SimilarityTransform";
        public override bool RunsInFrames => false;

        static (int mode, double ax, double ay, double az, double angle, int powScaleIdx, int decScaleIdx, bool withRot, bool farShift, double sx, double sy, double sz) DrawParams(Random rng)
        {
            int mode = rng.Next(5);
            double ax = rng.NextDouble() * 2 - 1, ay = rng.NextDouble() * 2 - 1, az = rng.NextDouble() * 2 - 1;
            double angle = 5 + 350 * rng.NextDouble();
            int powScaleIdx = rng.Next(4);
            int decScaleIdx = rng.Next(4);
            bool withRot = rng.Next(2) == 0;
            bool farShift = rng.Next(2) == 0;
            double sx = rng.NextDouble() * 2 - 1, sy = rng.NextDouble() * 2 - 1, sz = rng.NextDouble() * 2 - 1;
            return (mode, ax, ay, az, angle, powScaleIdx, decScaleIdx, withRot, farShift, sx, sy, sz);
        }

        /// <summary> Classifies whether a step seed rotates the mesh and/or applies the UTM far translation (exact match to Run). </summary>
        internal static void ClassifySeed(int seed, out bool rotates, out bool farTranslation)
        {
            var p = DrawParams(new Random(seed));
            rotates = p.mode == 0 || p.mode == 4 || ((p.mode == 2 || p.mode == 3) && p.withRot);
            farTranslation = (p.mode == 3 || p.mode == 4) && p.farShift;
        }

        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            var (mode, ax, ay, az, angle, powScaleIdx, decScaleIdx, withRot, farShift, sx, sy, sz) = DrawParams(rng);

            Vector3d axis = new Vector3d(ax, ay, az);
            if (axis.LengthSquared < 1e-12) axis = Vector3d.AxisZ;
            axis.Normalize();
            Matrix3d rot = Matrix3d.AxisAngleD(axis, angle);

            double ext = Extent(m);
            if (!(ext > 0)) return FuzzStepResult.Skip();

            double scale = 1.0;
            Matrix3d R = Matrix3d.Identity;
            Vector3d T = Vector3d.Zero;

            double PickSafeScale(double[] candidates, int idx)
            {
                double s = candidates[idx];
                double next = ext * s;
                if (next < 1e-4 || next > 1e4) {
                    // pick the opposite direction to keep extent within [1e-4, 1e4]
                    s = 1.0 / s;
                    if (ext * s < 1e-4 || ext * s > 1e4) return 1.0;
                }
                return s;
            }

            switch (mode) {
                case 0:
                    R = rot;
                    break;
                case 1:
                    scale = PickSafeScale(new[] { 0.0625, 0.25, 4.0, 16.0 }, powScaleIdx);
                    break;
                case 2:
                    scale = PickSafeScale(new[] { 1e-3, 1e-2, 1e2, 1e3 }, decScaleIdx);
                    if (withRot) R = rot;
                    break;
                case 3:
                    if (withRot) R = rot;
                    if (farShift && ext >= 1e-3)
                        T = new Vector3d(632117.25, 5712043.5, 113.75);
                    else
                        T = new Vector3d(sx, sy, sz) * (50.0 * ext);
                    break;
                default:
                    R = rot;
                    scale = PickSafeScale(new[] { 1e-2, 0.25, 4.0, 1e2 }, decScaleIdx);
                    if (farShift && ext * scale >= 1e-3)
                        T = new Vector3d(632117.25, 5712043.5, 113.75);
                    else
                        T = new Vector3d(sx, sy, sz) * (20.0 * ext * scale);
                    break;
            }

            var sim = new Similarity("step", scale, R, T);
            DMesh3 moved = Invariance.Transformed(m, sim);
            // Guard against catastrophic precision collapse in double (extent < 2^-35 of max coordinate)
            double newExt = Extent(moved), newMax = PipelineStepUtil.MaxAbsCoord(moved);
            if (newMax > 0 && newExt < newMax * 3e-11) return FuzzStepResult.Skip();

            bool solid = sim.IsExact && IsClosedMesh(m) && MeshRobustRepair.NotCleanReason(m) == "";
            return new FuzzStepResult { Mesh = moved, Keeps = true, Solid = solid };
        }
    }
}
