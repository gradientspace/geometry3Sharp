// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using g3;

namespace gs
{
    /// <summary>
    /// Offset surface of a terrain (TIN / height field) at a perpendicular distance: Distance > 0 above,
    /// &lt; 0 below the terrain (eg a safety layer or minimum cover below the surface). The offset is the
    /// boundary of the band of points within |Distance| of the terrain on that side: concave break lines
    /// stay sharp, convex ones become the round arcs of the true offset.
    ///
    /// On each vertical line, starting |Distance| above/below the terrain (where the distance is at most
    /// |Distance|), the first point farther than |Distance| is found by stepping and bisection; the
    /// direction from its closest terrain point is the exact normal of the offset. The surface is built
    /// with TerrainDualContouring, so the normals are Hermite data and it has few triangles.
    ///
    /// The result covers exactly the XY footprint of the terrain (its boundary lines are kept, see
    /// TerrainDualContouring.FootprintMesh). Beyond the terrain's border there is nothing, so a positive
    /// offset does not continue around the border (the round part of the true offset is not produced).
    ///
    /// Supported input range (docs/QA.md 2.5a): the terrain's coordinates are at most 2^200 in magnitude and its extent is in
    /// [2^-8, 2^200] (Distance at most 2^200 too, and at least 2^-40 of the largest coordinate, rounded down to a power of two);
    /// otherwise Compute() returns false and Result is null (before, an extent beyond 2^260 returned a wrong surface as a success).
    /// A null terrain also returns false. Error says why Compute() returned false.
    /// </summary>
    public class TerrainOffset
    {
        public DMesh3 Terrain;
        public double Distance;

        /// <summary> cell size of the result (0 = larger XY extent / GridResolution) </summary>
        public double CellSize = 0;
        public int GridResolution = 256;
        /// <summary> RMS merge tolerance of the quadtree (0 = 0.05 * cell size), see TerrainDualContouring </summary>
        public double Tolerance = 0;

        public Func<bool> CancelF = () => { return false; };

        // output
        public DMesh3 Result;
        /// <summary> why the last Compute() returned false; null after a success </summary>
        public string Error;


        public TerrainOffset(DMesh3 terrain, double distance)
        {
            Terrain = terrain;
            Distance = distance;
        }


        public bool Compute()
        {
            Result = null;      // a failing Compute leaves no result of an earlier one
            Error = null;
            if (Terrain == null)
                return fail("Terrain is null");
            if (Terrain.TriangleCount == 0)
                return fail("the terrain has no triangles");
            if (Distance == 0 || double.IsNaN(Distance) || double.IsInfinity(Distance))
                return fail("Distance must be finite and not zero (is " + Distance + ")");
            string range = TerrainInputRange.Check(Terrain, "the terrain");
            if (range != null)
                return fail(range);
            if (Math.Abs(Distance) > TerrainInputRange.MaxMagnitude)
                return fail("|Distance| is above 2^200, outside the supported range");
            spatial = new DMeshAABBTree3(Terrain, true);
            // bounds of the triangles (isolated vertices do not count)
            AxisAlignedBox3d b = AxisAlignedBox3d.Empty;
            foreach (int tid in Terrain.TriangleIndices())
                b.Contain(Terrain.GetTriBounds(tid));
            // a distance below 2^-40 of the largest coordinate is refused: the stepping from the terrain height could not advance
            // (a step of a quarter of a distance below half an ulp of z leaves z unchanged; it then ran up to 2^31 steps per sample,
            // #1786). A power of two of the coordinates, so the 2^k scales refuse the same distances.
            double maxCoord = Math.Max(b.Min.MaxAbs, b.Max.MaxAbs);
            if (maxCoord > 0 && Math.Abs(Distance) < ExactPoint3.ScaleB(1.0, exponent(maxCoord) - 40))
                return fail("|Distance| is below 2^-40 of the largest coordinate of the terrain (rounded down to a power of two)");
            // margins above and below relative to the terrain (a fixed 1 and 2 made the result depend on the scale, #1828)
            double pad = Math.Max(b.Depth, Math.Abs(Distance));
            top = b.Max.z + pad + Math.Abs(Distance);
            depth = b.Depth + 2 * pad + 2 * Math.Abs(Distance);
            AxisAlignedBox3d bounds = b;
            bounds.Min.z -= Math.Abs(Distance);
            bounds.Max.z += Math.Abs(Distance);
            // (the cancel is recorded from the contouring's own calls, not asked again afterwards)
            Func<bool> cancelF = CancelF;
            bool cancelled = false;
            var tdc = new TerrainDualContouring() {
                SampleF = sample, SampleBounds = bounds, FootprintMesh = Terrain, CellSize = CellSize, GridResolution = GridResolution,
                Tolerance = Tolerance, CancelF = () => { bool c = cancelF(); if (c) cancelled = true; return c; }
            };
            if (tdc.Compute() == false)
                return fail(cancelled ? "cancelled" : "the dual contouring of the offset failed: CellSize not finite, a grid above "
                    + "TerrainDualContouring.MaxCells, or no sample hit the terrain");
            Result = tdc.Result;
            return true;
        }

        bool fail(string reason)
        {
            Error = reason;
            return false;
        }

        DMeshAABBTree3 spatial;
        double top, depth;

        // the binary exponent of a positive finite x (2^e <= x < 2^(e+1)); -1023 for a subnormal x
        static int exponent(double x) => (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF) - 1023;

        // distance to the terrain and its closest point
        double distance(Vector3d p, out Vector3d closest)
        {
            // only distances up to about 2 |Distance| matter (farther = outside the band)
            int tid = spatial.FindNearestTriangle(p, 2 * Math.Abs(Distance));
            if (tid < 0) {
                closest = p;
                return double.MaxValue;
            }
            DistPoint3Triangle3 q = MeshQueries.TriangleDistance(Terrain, tid, p);
            closest = q.TriangleClosest;
            return Math.Sqrt(q.DistanceSquared);
        }

        bool sample(double x, double y, out double z, out Vector3d normal)
        {
            z = 0; normal = Vector3d.AxisZ;
            // terrain height (top surface)
            Ray3d ray = new Ray3d(new Vector3d(x, y, top), -Vector3d.AxisZ);
            int tid = spatial.FindNearestHitTriangle(ray, depth);
            if (tid < 0)
                return false;
            IntrRay3Triangle3 intr = MeshQueries.TriangleIntersection(Terrain, tid, ray);
            if (intr.Find() == false)
                return false;
            double zs = ray.PointAt(intr.RayParameter).z;

            double d = Math.Abs(Distance), dir = Math.Sign(Distance);
            Vector3d c;
            // inside the band at the vertical distance d; step outwards until farther than d. The distance
            // changes at most as fast as z, so from distance delta a step of d - delta cannot skip the exit;
            // the step is at least 0.25 d, which could only step over an exit interval shorter than that (the
            // line leaving the band and entering it again). Next to a high wall the exit can be the wall height away
            double zin = zs + dir * d, zout = double.NaN;
            double delta = distance(new Vector3d(x, y, zin), out c);
            // in double: the saturated int plus 10 wrapped to a negative count for a small Distance under a high relief, and every
            // sample failed (#1786)
            int maxSteps = (int)Math.Min(Math.Ceiling(depth / (0.25 * d)), int.MaxValue - 11) + 10;     // k <= maxSteps must end
            for (int k = 1; k <= maxSteps; ++k) {
                double zk = zin + dir * Math.Max(0.25 * d, d - delta);
                delta = distance(new Vector3d(x, y, zk), out c);
                if (delta > d) { zout = zk; break; }
                zin = zk;
            }
            if (double.IsNaN(zout))
                return false;
            for (int k = 0; k < 50; ++k) {
                double zm = 0.5 * (zin + zout);
                if (distance(new Vector3d(x, y, zm), out c) > d) zout = zm; else zin = zm;
                if (Math.Abs(zout - zin) < 1e-6 * d) break;      // relative to the distance, so the 2^k scales stop on the same step (#1828)
            }
            z = 0.5 * (zin + zout);
            Vector3d p = new Vector3d(x, y, z);
            distance(p, out c);
            normal = (p - c).Normalized;
            return true;
        }
    }
}
