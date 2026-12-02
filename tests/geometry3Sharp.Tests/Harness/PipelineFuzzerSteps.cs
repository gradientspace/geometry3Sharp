using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using g3;
using gs;

namespace geometry3Sharp.Tests
{
    // the first set of steps of the pipeline fuzzer (see PipelineFuzzer): the parameters are fractions of the extent of the input, drawn from the step's seed

    /// <summary> Remesher with ApplySafePreset, projected onto the input, boundary edges fixed on an open mesh </summary>
    public sealed class RemeshStep : PipelineStep
    {
        public override string Name => "Remesh";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            double edge = Extent(m) * (0.05 + 0.1 * rng.NextDouble());
            bool closed = IsClosedMesh(m);
            var work = new DMesh3(m);
            var r = new Remesher(work);
            r.ApplySafePreset();
            r.SetTargetEdgeLength(edge);
            r.SetProjectionTarget(MeshProjectionTarget.Auto(m));
            if (!closed) MeshConstraintUtil.FixAllBoundaryEdges(r);
            int passes = 2 + rng.Next(2);
            for (int k = 0; k < passes; ++k) r.BasicRemeshPass();
            return new FuzzStepResult { Mesh = new DMesh3(work, true), Keeps = true };
        }
    }

    /// <summary> Reducer to a fraction of the triangles, without self-intersections, boundary fixed on an open mesh </summary>
    public sealed class ReduceStep : PipelineStep
    {
        public override string Name => "Reduce";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            int target = Math.Max(8, (int)(m.TriangleCount * (0.3 + 0.5 * rng.NextDouble())));
            if (target >= m.TriangleCount) return FuzzStepResult.Skip();
            return new FuzzStepResult { Mesh = ScenarioInputs.Reduce(m, target, !IsClosedMesh(m)), Keeps = true };
        }
    }

    /// <summary> MeshOffset by a fraction of the extent, inwards or outwards; applies to a clean solid (closed, no self-intersection) </summary>
    public sealed class OffsetStep : PipelineStep
    {
        public override string Name => "Offset";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            double sign = rng.Next(2) == 0 ? 1 : -1, d = sign * Extent(m) * (0.02 + 0.06 * rng.NextDouble());
            if (!IsClosedMesh(m) || MeshRobustRepair.NotCleanReason(m) != "") return FuzzStepResult.Skip();
            var o = new MeshOffset(m, d) { RelativeCellSize = 0.5 };
            o.Compute();
            switch (o.ResultStatus) {
                case MeshOffset.Status.Success:
                    // Success promises a closed, manifold mesh; a clean solid only where it says so (SelfIntersectionFree: false in some frames, eg
                    // a far translation, with the same mesh otherwise), and then NotCleanReason must agree with the flag
                    return new FuzzStepResult { Mesh = o.Result, Keeps = true, Solid = o.SelfIntersectionFree, UnorderedIds = true };
                case MeshOffset.Status.Empty:
                    if (d < 0) return FuzzStepResult.Skip();        // the inset is beyond the thickness: documented
                    return FuzzStepResult.Fail("Empty for an outset");
                case MeshOffset.Status.NotResolved:
                    if (d < 0) return FuzzStepResult.Skip();        // an inset that may have left a part thinner than the grid: documented (try SuggestedCellSize)
                    return FuzzStepResult.Fail("NotResolved for an outset");
                case MeshOffset.Status.GridTooLarge:
                    return FuzzStepResult.Skip();
                default:
                    // (Failed, InvalidInput and the others are documented statuses of inputs the class cannot handle; on a clean closed solid they are findings)
                    return FuzzStepResult.Fail("status " + o.ResultStatus + " on a clean closed solid");
            }
        }
    }

    /// <summary> MeshAutoRepair of a copy; true is expected (false is a cancel), a closed input stays closed </summary>
    public sealed class AutoRepairStep : PipelineStep
    {
        public override string Name => "AutoRepair";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            var work = new DMesh3(m);
            var repair = new MeshAutoRepair(work);
            if (!repair.Apply()) return FuzzStepResult.Fail("Apply() returned false without a cancel");
            if (work.TriangleCount == 0) return FuzzStepResult.Skip();
            return new FuzzStepResult { Mesh = new DMesh3(work, true), Keeps = true };
        }
    }

    /// <summary> MeshIterativeSmooth of all vertices (the same topology) </summary>
    public sealed class SmoothStep : PipelineStep
    {
        public override string Name => "Smooth";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            var work = new DMesh3(m);
            var smooth = new MeshIterativeSmooth(work, work.VertexIndices().ToArray(), true) {
                Alpha = 0.1 + 0.3 * rng.NextDouble(), Rounds = 1 + rng.Next(5),
                SmoothType = (MeshIterativeSmooth.SmoothTypes)rng.Next(3) };
            if (!smooth.Smooth()) return FuzzStepResult.Fail("Smooth() returned false");
            if (work.TriangleCount != m.TriangleCount) return FuzzStepResult.Fail("the triangle count changed");
            return new FuzzStepResult { Mesh = work, Keeps = true };
        }
    }

    /// <summary> OBJ, STL or PLY write and read of the mesh (a temp file): read-only, the read mesh has the triangle count and the extent of the input </summary>
    public sealed class IoRoundTripStep : PipelineStep
    {
        public override string Name => "IoRoundTrip";
        public override bool RunsInFrames => false;
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            string ext = new[] { "obj", "stl", "ply" }[rng.Next(3)];
            string dir = Path.Combine(Path.GetTempPath(), "g3-fuzz-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            DMesh3 back;
            try {
                string f = Path.Combine(dir, "m." + ext);
                IOWriteResult w = StandardMeshWriter.WriteMesh(f, m, WriteOptions.Defaults);
                if (w.code != IOCode.Ok) return FuzzStepResult.Fail("write " + ext + ": " + w.code + " " + w.message);
                var builder = new DMesh3Builder();
                IOReadResult r = StandardMeshReader.ReadFile(f, ReadOptions.Defaults, builder);
                if (r.code != IOCode.Ok) return FuzzStepResult.Fail("read " + ext + ": " + r.code + " " + r.message);
                if (builder.Meshes.Count != 1) return FuzzStepResult.Fail(ext + ": " + builder.Meshes.Count + " meshes read");
                back = builder.Meshes[0];
            } finally {
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            if (back.TriangleCount != m.TriangleCount) return FuzzStepResult.Fail(ext + ": " + back.TriangleCount + " triangles read, " + m.TriangleCount + " written");
            // (STL only writes triangle vertices, so compare triangle bounds; STL and PLY store floats by default, so allow relative rounding)
            AxisAlignedBox3d a = MeshRepairMetrics.TriangleBounds(m), b = MeshRepairMetrics.TriangleBounds(back);
            double tol = 1e-5 * Math.Max(a.MaxDim, Math.Max(Math.Abs(a.Center.x) + Math.Abs(a.Center.y) + Math.Abs(a.Center.z), 1e-300));
            if (a.Min.Distance(b.Min) > tol || a.Max.Distance(b.Max) > tol) return FuzzStepResult.Fail(ext + ": the bounds changed by " + Math.Max(a.Min.Distance(b.Min), a.Max.Distance(b.Max)) + " (tolerance " + tol + ")");
            return new FuzzStepResult();
        }
    }

    /// <summary> PolyhedralGeodesicDistance from one vertex, a read-only check: never below the straight distance, zero at the source </summary>
    public sealed class GeodesicStep : PipelineStep
    {
        public override string Name => "Geodesic";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            int[] ids = m.VertexIndices().ToArray();
            int src = ids[rng.Next(ids.Length)];
            var g = new PolyhedralGeodesicDistance(m);
            PolyhedralGeodesicStatus st = g.Compute(new[] { src });
            // documented refusals (slivers, a budget, a part that stays unreached) make the step a no-op; any other status is a failure
            if (st == PolyhedralGeodesicStatus.DegenerateTriangles || st == PolyhedralGeodesicStatus.WindowLimit || st == PolyhedralGeodesicStatus.PartiallyReached) return FuzzStepResult.Skip();
            if (st != PolyhedralGeodesicStatus.Ok) return FuzzStepResult.Fail("status " + st + " on a closed or open manifold mesh");
            Vector3d ps = m.GetVertex(src);
            double ext = Extent(m);
            if (g.Distance[src] != 0) return FuzzStepResult.Fail("the distance at the source is " + g.Distance[src]);
            // Ok guarantees a distance for every vertex of the source's connected component (over the edges); the others are NaN
            var inComponent = new HashSet<int> { src };
            var queue = new Queue<int>(); queue.Enqueue(src);
            while (queue.Count > 0)
                foreach (int nb in m.VtxVerticesItr(queue.Dequeue()))
                    if (inComponent.Add(nb)) queue.Enqueue(nb);
            foreach (int v in ids) {
                double d = g.Distance[v], straight = m.GetVertex(v).Distance(ps);
                if (!inComponent.Contains(v)) {
                    if (!double.IsNaN(d)) return FuzzStepResult.Fail("vertex " + v + " is in another component, distance " + d);
                    continue;
                }
                if (double.IsNaN(d) || double.IsInfinity(d) || d < 0) return FuzzStepResult.Fail("Ok, but vertex " + v + " of the source's component has distance " + d);
                if (d < straight - 1e-9 * ext) return FuzzStepResult.Fail("vertex " + v + ": distance " + d + " below the straight distance " + straight);
            }
            return new FuzzStepResult();
        }
    }

    /// <summary> MeshPrincipalCurvature, a read-only check: finite, K1 >= K2 where valid </summary>
    public sealed class CurvatureStep : PipelineStep
    {
        public override string Name => "Curvature";
        public override FuzzStepResult Run(DMesh3 m, Random rng)
        {
            MeshPrincipalCurvature pc = MeshPrincipalCurvature.Compute(m, rng.Next(3));
            if (IsClosedMesh(m) && !m.VertexIndices().Any(v => pc.Valid[v])) return FuzzStepResult.Fail("no valid vertex on a closed mesh");
            foreach (int v in m.VertexIndices()) {
                if (!pc.Valid[v]) continue;
                if (double.IsNaN(pc.K1[v]) || double.IsNaN(pc.K2[v]) || double.IsInfinity(pc.K1[v]) || double.IsInfinity(pc.K2[v])) return FuzzStepResult.Fail("vertex " + v + ": non-finite curvature");
                if (pc.K1[v] < pc.K2[v]) return FuzzStepResult.Fail("vertex " + v + ": K1 " + pc.K1[v] + " < K2 " + pc.K2[v]);
            }
            return new FuzzStepResult();
        }
    }
}
