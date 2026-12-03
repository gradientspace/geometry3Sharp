using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;

namespace g3
{
    /// <summary>
    /// Hierarchical Axis-Aligned-Bounding-Box tree for a DMesh3 mesh.
    /// This class supports a variety of spatial queries, listed below.
    /// 
    /// You must call Build() (or pass autoBuild = true to the constructor) before any query.
    /// The tree does not update itself: if the mesh is modified afterwards (any vertex position or
    /// topology change, see DMesh3.ShapeTimestamp), queries throw an Exception until Build() is called again.
    /// Check IsValid to see if a rebuild is needed. Building is roughly O(n log n); queries are typically O(log n).
    /// Queries return triangle/vertex IDs (DMesh3.InvalidID if nothing is found); use the MeshQueries
    /// helpers (eg MeshQueries.TriangleDistance, MeshQueries.TriangleIntersection) to get points and distances.
    /// Ray queries require a normalized ray direction.
    /// 
    /// Various construction strategies are also available, the default is the
    /// fastest to build but if you are doing a *lot* of queries, you might experiment
    /// with the others (eg TopDownMedian)
    /// 
    /// Available queries:
    ///   - FindNearestTriangle(point, maxdist)
    ///   - FindNearestHitTriangle(ray, maxdist)
    ///   - FindAllHitTriangles(ray, maxdist)
    ///   - TestIntersection(triangle)
    ///   - TestIntersection(mesh)
    ///   - TestIntersection(otherAABBTree)
    ///   - FindAllIntersections(otherAABBTree)
    ///   - FindNearestTriangles(otherAABBTree, maxdist)
    ///   - IsInside(point)
    ///   - WindingNumber(point)
    ///   - FastWindingNumber(point)
    ///   - DoTraversal(generic_traversal_object)
    /// 
    /// Supported input range (docs/QA.md 2.5a): coordinate magnitudes up to 2^1000 (about 1e301) for the ray queries,
    /// IsInside and the winding numbers (fuzzed to there, MeshFuzzPilot); the squared distances of the nearest queries
    /// are representable for a mesh extent between 2^-450 and 2^450. Subnormal coordinates are fine for the queries, but
    /// a scaling by 2^k is exact only for normal numbers. Non-finite coordinates are outside.
    /// 
    /// </summary>
    public class DMeshAABBTree3 : ISpatial
    {
        protected DMesh3 mesh;
        protected int mesh_timestamp;

        /// <summary>
        /// Create a tree for mesh m. If autoBuild is true, Build() is called immediately with the default strategy,
        /// otherwise you must call Build() before running queries.
        /// </summary>
        public DMeshAABBTree3(DMesh3 m, bool autoBuild = false)
        {
            mesh = m;
            if (autoBuild)
                Build();
        }


        /// <summary> The mesh this tree was created for </summary>
        public DMesh3 Mesh { get { return mesh; } }


        /// <summary>
        /// If non-null, only triangle IDs that pass this filter (ie filter is true) are considered
        /// by the queries. Can be changed between queries without rebuilding the tree.
        /// </summary>
        public Func<int, bool> TriangleFilterF = null;


        /// <summary>
        /// Top-down build strategies will put at most this many triangles into a box (values below 2 count as 2).
        /// Larger value == shallower trees, but leaves cost more to test
        /// </summary>
        public int TopDownLeafMaxTriCount = 4;

        /// <summary>
        /// Bottom-up FastVolumeMetric cluster policy sorts available boxes along an axis
        /// and then proceeds from min to max, greedily grouping best-pairs. This value determines
        /// the range of the greedy search. Larger == slower but better bounding
        /// (at least in theory...)
        /// </summary>
        public int BottomUpClusterLookahead = 10;


        /// <summary>
        /// How should we build the tree? See the comments on each value.
        /// </summary>
        public enum BuildStrategy
        {
            Default,                // currently TopDownMidpoint

            TopDownMidpoint,        // Recursively split triangle set by midpoint of axis interval.
                                    //   This is the fastest and usually produces lower total-volume trees than bottom-up.
                                    //   Resulting trees are unbalanced, though.
            BottomUpFromOneRings,   // Construct leaf layer based on triangle one-rings, and then
                                    //   cluster boxes to build tree upward. Various cluster policies (below).
                                    //   About 2.5x slower than TopDownMidpoint. Trees are basically balanced, although
                                    //   current approach to clustering odd-count layers is to duplicate the extra box.
            TopDownMedian           // Like TopDownMidpoint except we sort the triangle lists at each step and split on the median.
                                    //   2-4x slower than TopDownMidpoint, but trees are generally more efficient and balanced.
        }

        /// <summary>
        /// Box clustering policy for BuildStrategy.BottomUpFromOneRings (ignored by the top-down strategies).
        /// </summary>
        public enum ClusterPolicy
        {
            Default,               // currently FastVolumeMetric
            Fastest,               // sort list and then just cluster sequential boxes. 
                                   //   Tree efficiency suffers, but fast.
            FastVolumeMetric,      // sort list and then check next N boxes for best cluster. Only slightly slower than
                                   //   sequential clustering but trees are often quite a bit more efficient.
            MinimalVolume          // compute full pair matrix at each step (N^2), and sequentially pick out best pairs.
                                   //   this usually does quite a bit better job, but it is unusable for large tri counts.
        }


        /// <summary>
        /// Build (or rebuild) the tree for the current state of the mesh. Must be called before any query,
        /// and again after the mesh is modified. Policy only matters for bottom-up strategies.
        /// </summary>
        public void Build(BuildStrategy eStrategy = BuildStrategy.TopDownMidpoint, 
                          ClusterPolicy ePolicy = ClusterPolicy.Default)
        {
            if (mesh.TriangleCount == 0)
                build_top_down(false);
            else if (eStrategy == BuildStrategy.BottomUpFromOneRings)
                build_by_one_rings(ePolicy);
            else if (eStrategy == BuildStrategy.TopDownMedian)
                build_top_down(true);
            else if (eStrategy == BuildStrategy.TopDownMidpoint)
                build_top_down(false);
            else if (eStrategy == BuildStrategy.Default)
                build_top_down(false);
            mesh_timestamp = mesh.ShapeTimestamp;
            exact_winding_cache_timestamp = -1;
            exact_winding_cache = null;
            box_eps = ComputeBoxPadding(mesh.TriangleCount == 0 ? Vector3d.Zero : box_centers[root_index],
                                        mesh.TriangleCount == 0 ? Vector3d.Zero : box_extents[root_index]);
        }


        /// <summary>
        /// True if the tree was built for the current mesh shape (ShapeTimestamp unchanged since Build()).
        /// If false, queries will throw.
        /// </summary>
        public bool IsValid { get { return mesh_timestamp == mesh.ShapeTimestamp; } }


        /// <summary>
        /// Does this ISpatial implementation support nearest-point query? (yes)
        /// </summary>
        public bool SupportsNearestTriangle { get { return true; } }


        /// <summary>
        /// Find the triangle closest to p, strictly closer than fMaxDist, or return DMesh3.InvalidID.
        /// Use MeshQueries.TriangleDistance() to get the closest point and distance.
        /// Throws if the tree is not built or the mesh was modified since Build().
        /// </summary>
        public virtual int FindNearestTriangle(Vector3d p, double fMaxDist = double.MaxValue)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.FindNearestTriangle: mesh has been modified since tree construction");

            double fNearestSqr = (fMaxDist < double.MaxValue) ? fMaxDist * fMaxDist : double.MaxValue;
            int tNearID = DMesh3.InvalidID;
            find_nearest_tri(root_index, p, ref fNearestSqr, ref tNearID);
            return tNearID;
        }
        /// <summary>
        /// Find the triangle closest to p, strictly closer than fMaxDist, or return DMesh3.InvalidID.
        /// fNearestDistSqr is the SQUARED distance to that triangle (fMaxDist^2, or double.MaxValue, if none was found).
        /// Use MeshQueries.TriangleDistance() to get more information
        /// </summary>
        public virtual int FindNearestTriangle(Vector3d p, out double fNearestDistSqr, double fMaxDist = double.MaxValue)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.FindNearestTriangle: mesh has been modified since tree construction");

            fNearestDistSqr = (fMaxDist < double.MaxValue) ? fMaxDist * fMaxDist : double.MaxValue;
            int tNearID = DMesh3.InvalidID;
            find_nearest_tri(root_index, p, ref fNearestDistSqr, ref tNearID);
            return tNearID;
        }
        /// <summary>
        /// (internal, MeshHausdorffDistance, #873) the triangle nearest to p, comparing the distances as |p - c| to the closest point c
        /// (DistPoint3Triangle3) instead of the square root of the squared-distance form, which cancels near the surface to about
        /// 2^-26 E (E the triangle's size) and so may pick a triangle that is farther by that much (eg two coplanar triangles that share
        /// an edge p lies near). The traversal of FindNearestTriangle (on equal box distances it may visit a box more), deterministic;
        /// InvalidID if the tree has no triangle. distance: |p - c| of the triangle found (double.MaxValue if none, or if none is finite)
        /// </summary>
        internal int FindNearestTriangleByClosestPoint(Vector3d p, out double distance)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.FindNearestTriangleByClosestPoint: mesh has been modified since tree construction");
            distance = double.MaxValue;
            double nearestSqr = double.MaxValue;
            int tNearID = DMesh3.InvalidID;
            find_nearest_tri_closest(root_index, ref p, ref distance, ref nearestSqr, ref tNearID);
            return tNearID;
        }
        void find_nearest_tri_closest(int iBox, ref Vector3d p, ref double nearest, ref double nearestSqr, ref int tID)
        {
            int idx = box_to_index[iBox];
            if (idx < triangles_end) {
                int num_tris = index_list[idx];
                Triangle3d tri = new Triangle3d();
                for (int i = 1; i <= num_tris; ++i) {
                    int ti = index_list[idx + i];
                    if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                        continue;
                    mesh.GetTriVertices(ti, ref tri.V0, ref tri.V1, ref tri.V2);
                    Vector3d closest, bary;
                    DistPoint3Triangle3.DistanceSqr(ref p, ref tri, out closest, out bary);
                    double d = p.Distance(closest);
                    if (d < nearest) {
                        nearest = d; nearestSqr = d * d; tID = ti;
                    } else if (tID == DMesh3.InvalidID)
                        tID = ti;       // (a distance that is not finite: a triangle all the same, replaced by any finite one)
                }
            } else {
                // (boxes in the order and with the tests of find_nearest_tri, against the square of the nearest distance so far)
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {
                    iChild1 = (-iChild1) - 1;
                    if (box_distance_sqr(iChild1, p) <= nearestSqr)
                        find_nearest_tri_closest(iChild1, ref p, ref nearest, ref nearestSqr, ref tID);
                } else {
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;
                    double d1 = box_distance_sqr(iChild1, p), d2 = box_distance_sqr(iChild2, p);
                    int first = (d1 < d2) ? iChild1 : iChild2, second = (d1 < d2) ? iChild2 : iChild1;
                    double df = Math.Min(d1, d2), ds = (d1 < d2) ? d2 : d1;
                    if (df <= nearestSqr) {
                        find_nearest_tri_closest(first, ref p, ref nearest, ref nearestSqr, ref tID);
                        if (ds <= nearestSqr)
                            find_nearest_tri_closest(second, ref p, ref nearest, ref nearestSqr, ref tID);
                    }
                }
            }
        }

        protected void find_nearest_tri(int iBox, Vector3d p, ref double fNearestSqr, ref int tID)
        {
            int idx = box_to_index[iBox];
            if ( idx < triangles_end ) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i) {
                    int ti = index_list[idx + i];
                    if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                        continue;
                    double fTriDistSqr = MeshQueries.TriDistanceSqr(mesh, ti, p);
                    if ( fTriDistSqr < fNearestSqr ) {
                        fNearestSqr = fTriDistSqr;
                        tID = ti;
                    }
                }

            } else {                                // internal node, either 1 or 2 child boxes
                int iChild1 = index_list[idx];
                if ( iChild1 < 0 ) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    double fChild1DistSqr = box_distance_sqr(iChild1, p);
                    if ( fChild1DistSqr <= fNearestSqr )
                        find_nearest_tri(iChild1, p, ref fNearestSqr, ref tID);

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    double fChild1DistSqr = box_distance_sqr(iChild1, p);
                    double fChild2DistSqr = box_distance_sqr(iChild2, p);
                    if (fChild1DistSqr < fChild2DistSqr) {
                        if (fChild1DistSqr < fNearestSqr) {
                            find_nearest_tri(iChild1, p, ref fNearestSqr, ref tID);
                            if (fChild2DistSqr < fNearestSqr)
                                find_nearest_tri(iChild2, p, ref fNearestSqr, ref tID);
                        }
                    } else {
                        if (fChild2DistSqr < fNearestSqr) {
                            find_nearest_tri(iChild2, p, ref fNearestSqr, ref tID);
                            if (fChild1DistSqr < fNearestSqr)
                                find_nearest_tri(iChild1, p, ref fNearestSqr, ref tID);
                        }
                    }

                }
            }
        }



        /// <summary>
        /// Find the vertex closest to p, strictly closer than fMaxDist, or return DMesh3.InvalidID.
        /// Only vertices of triangles in the tree are considered (isolated vertices are never found).
        /// </summary>
        public virtual int FindNearestVertex(Vector3d p, double fMaxDist = double.MaxValue)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.FindNearestVertex: mesh has been modified since tree construction");

            double fNearestSqr = (fMaxDist < double.MaxValue) ? fMaxDist * fMaxDist : double.MaxValue;
            int vNearID = DMesh3.InvalidID;
            find_nearest_vtx(root_index, p, ref fNearestSqr, ref vNearID);
            return vNearID;
        }
        protected void find_nearest_vtx(int iBox, Vector3d p, ref double fNearestSqr, ref int vid)
        {
            int idx = box_to_index[iBox];
            if (idx < triangles_end) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i) {
                    int ti = index_list[idx + i];
                    if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                        continue;
                    Vector3i tv = mesh.GetTriangle(ti);
                    for ( int j = 0; j < 3; ++j ) {
                        double dsqr = mesh.GetVertex(tv[j]).DistanceSquared(ref p);
                        if (  dsqr < fNearestSqr ) {
                            fNearestSqr = dsqr;
                            vid = tv[j];
                        }
                    }
                }

            } else {                                // internal node, either 1 or 2 child boxes
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    double fChild1DistSqr = box_distance_sqr(iChild1, p);
                    if (fChild1DistSqr <= fNearestSqr)
                        find_nearest_vtx(iChild1, p, ref fNearestSqr, ref vid);

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    double fChild1DistSqr = box_distance_sqr(iChild1, p);
                    double fChild2DistSqr = box_distance_sqr(iChild2, p);
                    if (fChild1DistSqr < fChild2DistSqr) {
                        if (fChild1DistSqr < fNearestSqr) {
                            find_nearest_vtx(iChild1, p, ref fNearestSqr, ref vid);
                            if (fChild2DistSqr < fNearestSqr)
                                find_nearest_vtx(iChild2, p, ref fNearestSqr, ref vid);
                        }
                    } else {
                        if (fChild2DistSqr < fNearestSqr) {
                            find_nearest_vtx(iChild2, p, ref fNearestSqr, ref vid);
                            if (fChild1DistSqr < fNearestSqr)
                                find_nearest_vtx(iChild1, p, ref fNearestSqr, ref vid);
                        }
                    }

                }
            }
        }





        /// <summary>
        /// Does this ISpatial implementation support ray-triangle intersection? (yes)
        /// </summary>
        public bool SupportsTriangleRayIntersection { get { return true; } }

        /// <summary>
        /// Find id of first triangle that ray hits (smallest ray parameter, the lowest id among equal ones), strictly
        /// closer than fMaxDist along the ray, or return DMesh3.InvalidID. Hits behind the ray origin are ignored; both
        /// front and back faces are hit. The ray direction must be normalized, otherwise this throws.
        /// Use MeshQueries.TriangleIntersection() to get the hit point / ray parameter.
        /// </summary>
        public virtual int FindNearestHitTriangle(Ray3d ray, double fMaxDist = double.MaxValue)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.FindNearestHitTriangle: mesh has been modified since tree construction");
            if (ray.Direction.IsNormalized == false)
                throw new Exception("DMeshAABBTree3.FindNearestHitTriangle: ray direction is not normalized");

            // (no limit is double.MaxValue: a missed box is +infinity (box_ray_intersect_t), so it is skipped by the <=
            // test; a float.MaxValue limit lost every hit farther than 3.4e38, ie any mesh of that size)
            double fNearestT = (fMaxDist < double.MaxValue) ? fMaxDist : double.MaxValue;
            int tNearID = DMesh3.InvalidID;
            Vector3d d = ExactRayTriangle.LineDirection(ray.Origin, ray.Direction);
            find_hit_triangle(root_index, ref ray, ref d, ref fNearestT, ref tNearID);
            return tNearID;
        }

        protected void find_hit_triangle(int iBox, ref Ray3d ray, ref double fNearestT, ref int tID)
        {
            Vector3d d = ExactRayTriangle.LineDirection(ray.Origin, ray.Direction);
            find_hit_triangle(iBox, ref ray, ref d, ref fNearestT, ref tID);
        }

        // (lineDirection: the ray's ExactRayTriangle.LineDirection, once per query)
        void find_hit_triangle(int iBox, ref Ray3d ray, ref Vector3d lineDirection, ref double fNearestT, ref int tID)
        {
            int idx = box_to_index[iBox];
            if ( idx < triangles_end ) {            // triange-list case, array is [N t1 t2 ... tN]
                Triangle3d tri = new Triangle3d();
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i) {
                    int ti = index_list[idx + i];
                    if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                        continue;

                    mesh.GetTriVertices(ti, ref tri.V0, ref tri.V1, ref tri.V2);
                    double rayt;
                    if (IntrRay3Triangle3.Intersects(ref ray, ref lineDirection, ref tri.V0, ref tri.V1, ref tri.V2, out rayt)) {
                        // ties (a ray through a shared edge or vertex) go to the lowest id, as in
                        // MeshQueries.FindHitTriangle_LinearSearch: otherwise the traversal order, which the absolute box
                        // padding changes with the scale, picked the triangle
                        if (rayt < fNearestT || (rayt == fNearestT && ti < tID)) {
                            fNearestT = rayt;
                            tID = ti;
                        }
                    }
                    //IntrRay3Triangle3 ray_tri_hit = new IntrRay3Triangle3(ray, tri);
                    //if ( ray_tri_hit.Find() ) {
                    //    if ( ray_tri_hit.RayParameter < fNearestT ) {
                    //        fNearestT = ray_tri_hit.RayParameter;
                    //        tID = ti;
                    //    }
                    //}
                }

            } else {                                // internal node, either 1 or 2 child boxes
                double e = MathUtil.ZeroTolerancef;

                int iChild1 = index_list[idx];
                if ( iChild1 < 0 ) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    double fChild1T = box_ray_intersect_t(iChild1, ray);
                    if (fChild1T <= fNearestT + e) {
                        find_hit_triangle(iChild1, ref ray, ref lineDirection, ref fNearestT, ref tID);
                    }

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    double fChild1T = box_ray_intersect_t(iChild1, ray);
                    double fChild2T = box_ray_intersect_t(iChild2, ray);
                    if (fChild1T < fChild2T) {
                        if (fChild1T <= fNearestT + e) {
                            find_hit_triangle(iChild1, ref ray, ref lineDirection, ref fNearestT, ref tID);
                            if (fChild2T <= fNearestT + e) {
                                find_hit_triangle(iChild2, ref ray, ref lineDirection, ref fNearestT, ref tID);
                            }
                        }
                    } else {
                        if (fChild2T <= fNearestT + e) {
                            find_hit_triangle(iChild2, ref ray, ref lineDirection, ref fNearestT, ref tID);
                            if (fChild1T <= fNearestT + e) {
                                find_hit_triangle(iChild1, ref ray, ref lineDirection, ref fNearestT, ref tID);
                            }
                        }
                    }

                }
            }
        }








        /// <summary>
        /// Find the ids of all the triangles that the ray intersects, strictly closer than fMaxDist to the ray origin,
        /// and append them to hitTriangles if it is not null (in no particular order).
        /// Returns count of triangles. The ray direction must be normalized, otherwise this throws.
        /// </summary>
        public virtual int FindAllHitTriangles(Ray3d ray, List<int> hitTriangles = null, double fMaxDist = double.MaxValue)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.FindNearestHitTriangle: mesh has been modified since tree construction");
            if (ray.Direction.IsNormalized == false)
                throw new Exception("DMeshAABBTree3.FindNearestHitTriangle: ray direction is not normalized");

            // (no limit is double.MaxValue, see FindNearestHitTriangle)
            double fUseMaxDist = (fMaxDist < double.MaxValue) ? fMaxDist : double.MaxValue;
            Vector3d d = ExactRayTriangle.LineDirection(ray.Origin, ray.Direction);
            int nCount = find_all_hit_triangles(root_index, hitTriangles, ref ray, ref d, fUseMaxDist, false);
            return nCount;
        }

        protected int find_all_hit_triangles(int iBox, List<int> hitTriangles, ref Ray3d ray, double fMaxDist)
        {
            Vector3d d = ExactRayTriangle.LineDirection(ray.Origin, ray.Direction);
            return find_all_hit_triangles(iBox, hitTriangles, ref ray, ref d, fMaxDist, false);
        }

        // perturbed: count the crossings of the perturbed ray (ExactRayTriangle.RayHitPerturbedDirection: a ray through an edge
        // or a vertex crosses exactly one triangle of a closed fan), for IsInside's parity; else the hits of the
        // closed triangles (IntrRay3Triangle3)
        int find_all_hit_triangles(int iBox, List<int> hitTriangles, ref Ray3d ray, ref Vector3d lineDirection, double fMaxDist, bool perturbed)
        {
            int hit_count = 0;

            int idx = box_to_index[iBox];
            if ( idx < triangles_end ) {            // triange-list case, array is [N t1 t2 ... tN]
                Triangle3d tri = new Triangle3d();
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i) {
                    int ti = index_list[idx + i];
                    if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                        continue;

                    mesh.GetTriVertices(ti, ref tri.V0, ref tri.V1, ref tri.V2);
                    if (perturbed) {
                        // (only for IsInside, which casts an unbounded ray: no distance)
                        if (ExactRayTriangle.RayHitPerturbedDirection(ray.Origin, lineDirection, tri.V0, tri.V1, tri.V2) != ExactRayTriangle.Miss) {
                            if (hitTriangles != null)
                                hitTriangles.Add(ti);
                            hit_count++;
                        }
                        continue;
                    }
                    double rayt;
                    if (IntrRay3Triangle3.Intersects(ref ray, ref lineDirection, ref tri.V0, ref tri.V1, ref tri.V2, out rayt)) {
                        if (rayt < fMaxDist) {
                            if (hitTriangles != null)
                                hitTriangles.Add(ti);
                            hit_count++;
                        }
                    }
                    //IntrRay3Triangle3 ray_tri_hit = new IntrRay3Triangle3(ray, tri);
                    //if (ray_tri_hit.Find()) {
                    //    if (ray_tri_hit.RayParameter < fMaxDist) {
                    //        if (hitTriangles != null)
                    //            hitTriangles.Add(ti);
                    //        hit_count++;
                    //    }
                    //}
                }

            } else {                                // internal node, either 1 or 2 child boxes
                double e = MathUtil.ZeroTolerancef;

                int iChild1 = index_list[idx];
                if ( iChild1 < 0 ) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    double fChild1T = box_ray_intersect_t(iChild1, ray);
                    if (fChild1T <= fMaxDist + e)
                        hit_count += find_all_hit_triangles(iChild1, hitTriangles, ref ray, ref lineDirection, fMaxDist, perturbed);

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    double fChild1T = box_ray_intersect_t(iChild1, ray);
                    if (fChild1T <= fMaxDist + e)
                        hit_count += find_all_hit_triangles(iChild1, hitTriangles, ref ray, ref lineDirection, fMaxDist, perturbed);

                    double fChild2T = box_ray_intersect_t(iChild2, ray);
                    if (fChild2T <= fMaxDist + e) 
                        hit_count += find_all_hit_triangles(iChild2, hitTriangles, ref ray, ref lineDirection, fMaxDist, perturbed);
                }
            }

            return hit_count;
        }




        /// <summary>
        /// Return true if *any* triangle of testMesh intersects with our tree.
        /// Use TransformF to transform vertices of testMesh into space of this tree.
        /// If bBoundsCheck is false, we skip bbox/bbox early-out.
        /// This tests each triangle of testMesh against the tree; for two large meshes,
        /// TestIntersection(DMeshAABBTree3) is faster.
        /// </summary>
        public virtual bool TestIntersection(IMesh testMesh, Func<Vector3d, Vector3d> TransformF = null, bool bBoundsCheck = true)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.TestIntersection: mesh has been modified since tree construction");

            if (bBoundsCheck) {
                AxisAlignedBox3d meshBox = MeshMeasurements.Bounds(testMesh, TransformF);
                if (box_box_intersect(root_index, ref meshBox) == false )
                    return false;
            }

            if (TransformF == null)
                TransformF = (x) => { return x; };

            Triangle3d test_tri = new Triangle3d();
            foreach (int tid in testMesh.TriangleIndices()) {
                Index3i tri = testMesh.GetTriangle(tid);
                test_tri.V0 = TransformF(testMesh.GetVertex(tri.a));
                test_tri.V1 = TransformF(testMesh.GetVertex(tri.b));
                test_tri.V2 = TransformF(testMesh.GetVertex(tri.c));
                if (TestIntersection(test_tri))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Returns true if triangle intersects any triangle of our mesh
        /// </summary>
        public virtual bool TestIntersection(Triangle3d triangle)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.TestIntersection: mesh has been modified since tree construction");

            AxisAlignedBox3d triBounds = BoundsUtil.Bounds(ref triangle);
            int interTri = find_any_intersection(root_index, ref triangle, ref triBounds);
            return (interTri >= 0);
        }


        protected int find_any_intersection(int iBox, ref Triangle3d triangle, ref AxisAlignedBox3d triBounds)
        {
            int idx = box_to_index[iBox];
            if ( idx < triangles_end ) {            // triange-list case, array is [N t1 t2 ... tN]
                Triangle3d box_tri = new Triangle3d();
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i) {
                    int ti = index_list[idx + i];
                    if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                        continue;
                    mesh.GetTriVertices(ti, ref box_tri.V0, ref box_tri.V1, ref box_tri.V2);
                    if ( IntrTriangle3Triangle3.Intersects(ref triangle, ref box_tri))
                        return ti;
                }
            } else {                                // internal node, either 1 or 2 child boxes
                int iChild1 = index_list[idx];
                if ( iChild1 < 0 ) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    if ( box_box_intersect(iChild1, ref triBounds) )
                        return find_any_intersection(iChild1, ref triangle, ref triBounds);

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    int interTri = -1;
                    if ( box_box_intersect(iChild1, ref triBounds) ) 
                        interTri = find_any_intersection(iChild1, ref triangle, ref triBounds);
                    if ( interTri == -1 && box_box_intersect(iChild2, ref triBounds) )
                        interTri = find_any_intersection(iChild2, ref triangle, ref triBounds);
                    return interTri;
                }
            }

            return -1;
        }






        /// <summary>
        /// Returns true if there is *any* intersection between our mesh and 'other' mesh.
        /// TransformF takes vertices of otherTree into our tree - can be null if in same coord space.
        /// Both trees must be built and current with their meshes. Returns false if one mesh is entirely inside the other
        /// without the surfaces crossing.
        /// </summary>
        public virtual bool TestIntersection(DMeshAABBTree3 otherTree, Func<Vector3d, Vector3d> TransformF = null)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.TestIntersection: mesh has been modified since tree construction");

            check_other_tree(otherTree, "TestIntersection");

            if (find_any_intersection(root_index, otherTree, TransformF, otherTree.root_index, 0))
                return true;

            return false;
        }

        // A never-built tree must be told apart first: on a new empty mesh its timestamp still matches.
        void check_other_tree(DMeshAABBTree3 otherTree, string sQuery)
        {
            if (otherTree.box_to_index == null)
                throw new Exception("DMeshAABBTree3." + sQuery + ": other tree has not been built");
            if (otherTree.mesh_timestamp != otherTree.mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3." + sQuery + ": other mesh has been modified since tree construction");
        }

        protected bool find_any_intersection(int iBox, DMeshAABBTree3 otherTree, Func<Vector3d, Vector3d> TransformF, int oBox, int depth)
        {
            int idx = box_to_index[iBox];
            int odx = otherTree.box_to_index[oBox];

            if (idx < triangles_end && odx < otherTree.triangles_end) {
                // ok we are at triangles for both trees, do triangle-level testing
                Triangle3d tri = new Triangle3d(), otri = new Triangle3d();
                int num_tris = index_list[idx], onum_tris = otherTree.index_list[odx];

                // can re-use because Test() doesn't cache anything
                //IntrTriangle3Triangle3 intr = new IntrTriangle3Triangle3(new Triangle3d(), new Triangle3d());

                // outer iteration is "other" tris that need to be transformed (more expensive)
                for (int j = 1; j <= onum_tris; ++j) {
                    int tj = otherTree.index_list[odx + j];
                    if (otherTree.TriangleFilterF != null && otherTree.TriangleFilterF(tj) == false)
                        continue;
                    otherTree.mesh.GetTriVertices(tj, ref otri.V0, ref otri.V1, ref otri.V2);
                    if (TransformF != null) {
                        otri.V0 = TransformF(otri.V0);
                        otri.V1 = TransformF(otri.V1);
                        otri.V2 = TransformF(otri.V2);
                    }

                    // inner iteration over "our" triangles
                    for (int i = 1; i <= num_tris; ++i) {
                        int ti = index_list[idx + i];
                        if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                            continue;
                        mesh.GetTriVertices(ti, ref tri.V0, ref tri.V1, ref tri.V2);
                        if (IntrTriangle3Triangle3.Intersects(ref otri, ref tri))
                            return true;
                    }
                }
                return false;
            }

            // we either descend "our" tree or the other tree
            //   - if we have hit triangles on "our" tree, we have to descend other
            //   - if we hit triangles on "other", we have to descend ours
            //   - otherwise, we alternate at each depth. This produces wider
            //     branching but is significantly faster (~10x) for both hits and misses
            bool bDescendOther = (idx < triangles_end || depth % 2 == 0);
            if (bDescendOther && odx < otherTree.triangles_end)
                bDescendOther = false;      // can't
            
            if (bDescendOther) {
                // ok we hit triangles on our side but we need to still reach triangles on
                // the other side, so we descend "their" children

                // [TODO] could we do efficient box.intersects(transform(box)) test?
                //   ( Contains() on each xformed point? )
                AxisAlignedBox3d bounds = get_boxd(iBox);

                int oChild1 = otherTree.index_list[odx];
                if ( oChild1 < 0 ) {                 // 1 child, descend if nearer than cur min-dist
                    oChild1 = (-oChild1) - 1;
                    AxisAlignedBox3d oChild1Box = otherTree.get_boxd(oChild1, TransformF);
                    if (oChild1Box.Intersects(bounds) )
                        return find_any_intersection(iBox, otherTree, TransformF, oChild1, depth + 1);

                } else {                            // 2 children
                    oChild1 = oChild1 - 1;          // [TODO] could descend one w/ larger overlap volume first??
                    int oChild2 = otherTree.index_list[odx + 1] - 1;

                    bool intersects = false;
                    AxisAlignedBox3d oChild1Box = otherTree.get_boxd(oChild1, TransformF);
                    if ( oChild1Box.Intersects(bounds) ) 
                        intersects = find_any_intersection(iBox, otherTree, TransformF, oChild1, depth + 1);

                    if (intersects == false) {
                        AxisAlignedBox3d oChild2Box = otherTree.get_boxd(oChild2, TransformF);
                        if ( oChild2Box.Intersects(bounds) )
                            intersects = find_any_intersection(iBox, otherTree, TransformF, oChild2, depth + 1);
                    }
                    return intersects;
                }


            } else {
                // descend our tree nodes if they intersect w/ current bounds of other tree
                AxisAlignedBox3d oBounds = otherTree.get_boxd(oBox, TransformF);

                int iChild1 = index_list[idx];
                if ( iChild1 < 0 ) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    if ( box_box_intersect(iChild1, ref oBounds) )
                        return find_any_intersection(iChild1, otherTree, TransformF, oBox, depth + 1);

                } else {                            // 2 children
                    iChild1 = iChild1 - 1;          // [TODO] could descend one w/ larger overlap volume first??
                    int iChild2 = index_list[idx + 1] - 1;

                    bool intersects = false;
                    if ( box_box_intersect(iChild1, ref oBounds) ) 
                        intersects = find_any_intersection(iChild1, otherTree, TransformF, oBox, depth + 1);
                    if ( intersects == false && box_box_intersect(iChild2, ref oBounds) )
                        intersects = find_any_intersection(iChild2, otherTree, TransformF, oBox, depth + 1);
                    return intersects;
                }

            }
            return false;
        }





        /// <summary>
        /// Single-point intersection found by FindAllIntersections: t0 is the triangle of this tree's mesh,
        /// t1 the triangle of the other mesh.
        /// </summary>
        public struct PointIntersection
        {
            public int t0, t1;
            public Vector3d point;
        }
        /// <summary>
        /// Segment intersection [point0, point1] found by FindAllIntersections: t0 is the triangle of this tree's mesh,
        /// t1 the triangle of the other mesh.
        /// </summary>
        public struct SegmentIntersection
        {
            public int t0, t1;
            public Vector3d point0, point1;
        }
        /// <summary>
        /// Result of FindAllIntersections: lists of point and segment intersections (never null, possibly empty)
        /// </summary>
        public class IntersectionsQueryResult
        {
            public List<PointIntersection> Points;
            public List<SegmentIntersection> Segments;
        }


        /// <summary>
        /// Compute all intersections between two Meshes. 
        /// TransformF argument transforms vertices of otherTree to our tree (can be null if in same coord space)
        /// Returns pairs of intersecting triangles, which could intersect in either point or segment,
        /// in result.Points and result.Segments (points are in the coordinates of this tree).
        /// Currently *does not* return coplanar intersections. Both trees must be built and current with their meshes.
        /// </summary>
        public virtual IntersectionsQueryResult FindAllIntersections(DMeshAABBTree3 otherTree, Func<Vector3d, Vector3d> TransformF = null)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.FindIntersections: mesh has been modified since tree construction");

            check_other_tree(otherTree, "FindAllIntersections");

            IntersectionsQueryResult result = new IntersectionsQueryResult();
            result.Points = new List<PointIntersection>();
            result.Segments = new List<SegmentIntersection>();

            IntrTriangle3Triangle3 intr = new IntrTriangle3Triangle3(new Triangle3d(), new Triangle3d());
            find_intersections(root_index, otherTree, TransformF, otherTree.root_index, 0, intr, result);

            return result;
        }

        protected void find_intersections(int iBox, DMeshAABBTree3 otherTree, Func<Vector3d, Vector3d> TransformF, 
                                          int oBox, int depth,
                                          IntrTriangle3Triangle3 intr, IntersectionsQueryResult result)
        {
            int idx = box_to_index[iBox];
            int odx = otherTree.box_to_index[oBox];

            if (idx < triangles_end && odx < otherTree.triangles_end) {
                // ok we are at triangles for both trees, do triangle-level testing
                Triangle3d tri = new Triangle3d(), otri = new Triangle3d();
                int num_tris = index_list[idx], onum_tris = otherTree.index_list[odx];

                // outer iteration is "other" tris that need to be transformed (more expensive)
                for (int j = 1; j <= onum_tris; ++j) {
                    int tj = otherTree.index_list[odx + j];
                    if (otherTree.TriangleFilterF != null && otherTree.TriangleFilterF(tj) == false)
                        continue;
                    otherTree.mesh.GetTriVertices(tj, ref otri.V0, ref otri.V1, ref otri.V2);
                    if (TransformF != null) {
                        otri.V0 = TransformF(otri.V0);
                        otri.V1 = TransformF(otri.V1);
                        otri.V2 = TransformF(otri.V2);
                    }
                    intr.Triangle0 = otri;

                    // inner iteration over "our" triangles
                    for (int i = 1; i <= num_tris; ++i) {
                        int ti = index_list[idx + i];
                        if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                            continue;
                        mesh.GetTriVertices(ti, ref tri.V0, ref tri.V1, ref tri.V2);
                        intr.Triangle1 = tri;

                        // [RMS] Test() is much faster than Find() so it makes sense to call it first, as most
                        // triangles will not intersect (right?)
                        if (intr.Test()) {
                            if ( intr.Find() ) { 
                                if (intr.Quantity == 1) {
                                    result.Points.Add(new PointIntersection() 
                                            { t0 = ti, t1 = tj, point = intr.Points[0] });
                                } else if (intr.Quantity == 2) {
                                    result.Segments.Add( new SegmentIntersection() 
                                            { t0 = ti, t1 = tj, point0 = intr.Points[0], point1 = intr.Points[1] });
                                } else {
                                    throw new Exception("DMeshAABBTree.find_intersections: found quantity " + intr.Quantity );
                                }
                                }
                        }
                    }
                }

                // done these nodes
                return;
            }

            // we either descend "our" tree or the other tree
            //   - if we have hit triangles on "our" tree, we have to descend other
            //   - if we hit triangles on "other", we have to descend ours
            //   - otherwise, we alternate at each depth. This produces wider
            //     branching but is significantly faster (~10x) for both hits and misses
            bool bDescendOther = (idx < triangles_end || depth % 2 == 0);
            if (bDescendOther && odx < otherTree.triangles_end)
                bDescendOther = false;      // can't
            
            if (bDescendOther) {
                // ok we hit triangles on our side but we need to still reach triangles on
                // the other side, so we descend "their" children

                // [TODO] could we do efficient box.intersects(transform(box)) test?
                //   ( Contains() on each xformed point? )
                AxisAlignedBox3d bounds = get_boxd(iBox);

                int oChild1 = otherTree.index_list[odx];
                if ( oChild1 < 0 ) {                 // 1 child, descend if nearer than cur min-dist
                    oChild1 = (-oChild1) - 1;
                    AxisAlignedBox3d oChild1Box = otherTree.get_boxd(oChild1, TransformF);
                    if (oChild1Box.Intersects(bounds) )
                        find_intersections(iBox, otherTree, TransformF, oChild1, depth + 1, intr, result);

                } else {                            // 2 children
                    oChild1 = oChild1 - 1;

                    AxisAlignedBox3d oChild1Box = otherTree.get_boxd(oChild1, TransformF);
                    if ( oChild1Box.Intersects(bounds) ) 
                        find_intersections(iBox, otherTree, TransformF, oChild1, depth + 1, intr, result);

                    int oChild2 = otherTree.index_list[odx + 1] - 1;
                    AxisAlignedBox3d oChild2Box = otherTree.get_boxd(oChild2, TransformF);
                    if ( oChild2Box.Intersects(bounds) )
                        find_intersections(iBox, otherTree, TransformF, oChild2, depth + 1, intr, result);
                }

            } else {
                // descend our tree nodes if they intersect w/ current bounds of other tree
                AxisAlignedBox3d oBounds = otherTree.get_boxd(oBox, TransformF);

                int iChild1 = index_list[idx];
                if ( iChild1 < 0 ) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    if ( box_box_intersect(iChild1, ref oBounds) )
                        find_intersections(iChild1, otherTree, TransformF, oBox, depth + 1, intr, result);

                } else {                            // 2 children
                    iChild1 = iChild1 - 1;          
                    if ( box_box_intersect(iChild1, ref oBounds) ) 
                        find_intersections(iChild1, otherTree, TransformF, oBox, depth + 1, intr, result);

                    int iChild2 = index_list[idx + 1] - 1;
                    if ( box_box_intersect(iChild2, ref oBounds) )
                        find_intersections(iChild2, otherTree, TransformF, oBox, depth + 1, intr, result);
                }

            }
        }






        /// <summary>
        /// Find nearest pair of triangles on this tree with otherTree, strictly closer than max_dist.
        /// Both trees must be built and current with their meshes.
        /// TransformF transforms vertices of otherTree into our coordinates. can be null.
        /// Returns triangle-id pair (my_tri,other_tri), or Index2i.Max if there is none.
        /// distance is the (unsquared) distance between the pair. If there is none: max_dist, up to the rounding of its square, and double.MaxValue if that square overflows.
        /// Use MeshQueries.TrianglesDistance() to get more information
        /// </summary>
        public virtual Index2i FindNearestTriangles(DMeshAABBTree3 otherTree, Func<Vector3d, Vector3d> TransformF, out double distance, double max_dist = double.MaxValue)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.TestIntersection: mesh has been modified since tree construction");

            check_other_tree(otherTree, "FindNearestTriangles");

            double nearest_sqr = double.MaxValue;
            if (max_dist < double.MaxValue)
                nearest_sqr = max_dist * max_dist;
            Index2i nearest_pair = Index2i.Max;

            find_nearest_triangles(root_index, otherTree, TransformF, otherTree.root_index, 0, ref nearest_sqr, ref nearest_pair);
            distance = (nearest_sqr < double.MaxValue) ? Math.Sqrt(nearest_sqr) : double.MaxValue;
            return nearest_pair;
        }

        protected void find_nearest_triangles(int iBox, DMeshAABBTree3 otherTree, Func<Vector3d, Vector3d> TransformF, int oBox, int depth, ref double nearest_sqr, ref Index2i nearest_pair)
        {
            int idx = box_to_index[iBox];
            int odx = otherTree.box_to_index[oBox];

            if (idx < triangles_end && odx < otherTree.triangles_end) {
                // ok we are at triangles for both trees, do triangle-level testing
                Triangle3d tri = new Triangle3d(), otri = new Triangle3d();
                int num_tris = index_list[idx], onum_tris = otherTree.index_list[odx];

                DistTriangle3Triangle3 dist = new DistTriangle3Triangle3(new Triangle3d(), new Triangle3d());

                // outer iteration is "other" tris that need to be transformed (more expensive)
                for (int j = 1; j <= onum_tris; ++j) {
                    int tj = otherTree.index_list[odx + j];
                    if (otherTree.TriangleFilterF != null && otherTree.TriangleFilterF(tj) == false)
                        continue;
                    otherTree.mesh.GetTriVertices(tj, ref otri.V0, ref otri.V1, ref otri.V2);
                    if (TransformF != null) {
                        otri.V0 = TransformF(otri.V0);
                        otri.V1 = TransformF(otri.V1);
                        otri.V2 = TransformF(otri.V2);
                    }
                    dist.Triangle0 = otri;

                    // inner iteration over "our" triangles
                    for (int i = 1; i <= num_tris; ++i) {
                        int ti = index_list[idx + i];
                        if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                            continue;
                        mesh.GetTriVertices(ti, ref tri.V0, ref tri.V1, ref tri.V2);
                        dist.Triangle1 = tri;
                        double dist_sqr = dist.GetSquared();
                        if ( dist_sqr < nearest_sqr ) {
                            nearest_sqr = dist_sqr;
                            nearest_pair = new Index2i(ti, tj);
                        }
                    }
                }

                return;
            }

            // we either descend "our" tree or the other tree
            //   - if we have hit triangles on "our" tree, we have to descend other
            //   - if we hit triangles on "other", we have to descend ours
            //   - otherwise, we alternate at each depth. This produces wider
            //     branching but is significantly faster (~10x) for both hits and misses
            bool bDescendOther = (idx < triangles_end || depth % 2 == 0);
            if (bDescendOther && odx < otherTree.triangles_end)
                bDescendOther = false;      // can't

            if (bDescendOther) {
                // ok we reached triangles on our side but we need to still reach triangles on
                // the other side, so we descend "their" children
                AxisAlignedBox3d bounds = get_boxd(iBox);

                int oChild1 = otherTree.index_list[odx];
                if (oChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    oChild1 = (-oChild1) - 1;
                    AxisAlignedBox3d oChild1Box = otherTree.get_boxd(oChild1, TransformF);
                    if (oChild1Box.DistanceSquared(ref bounds) < nearest_sqr)
                        find_nearest_triangles(iBox, otherTree, TransformF, oChild1, depth + 1, ref nearest_sqr, ref nearest_pair);

                } else {                            // 2 children
                    oChild1 = oChild1 - 1;          
                    int oChild2 = otherTree.index_list[odx + 1] - 1;

                    AxisAlignedBox3d oChild1Box = otherTree.get_boxd(oChild1, TransformF);
                    AxisAlignedBox3d oChild2Box = otherTree.get_boxd(oChild2, TransformF);

                    // descend closer box first
                    double d1Sqr = oChild1Box.DistanceSquared(ref bounds);
                    double d2Sqr = oChild2Box.DistanceSquared(ref bounds);
                    if (d2Sqr < d1Sqr) {
                        if (d2Sqr < nearest_sqr)
                            find_nearest_triangles(iBox, otherTree, TransformF, oChild2, depth + 1, ref nearest_sqr, ref nearest_pair);
                        if (d1Sqr < nearest_sqr)
                            find_nearest_triangles(iBox, otherTree, TransformF, oChild1, depth + 1, ref nearest_sqr, ref nearest_pair);
                    } else {
                        if (d1Sqr < nearest_sqr)
                            find_nearest_triangles(iBox, otherTree, TransformF, oChild1, depth + 1, ref nearest_sqr, ref nearest_pair);
                        if (d2Sqr < nearest_sqr)
                            find_nearest_triangles(iBox, otherTree, TransformF, oChild2, depth + 1, ref nearest_sqr, ref nearest_pair);
                    }

                }

            } else {
                // descend our tree nodes if they intersect w/ current bounds of other tree
                AxisAlignedBox3d oBounds = otherTree.get_boxd(oBox, TransformF);

                int iChild1 = index_list[idx];
                if (iChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    if (box_box_distsqr(iChild1, ref oBounds) < nearest_sqr)
                        find_nearest_triangles(iChild1, otherTree, TransformF, oBox, depth + 1, ref nearest_sqr, ref nearest_pair);

                } else {                            // 2 children
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    // descend closer box first
                    double d1Sqr = box_box_distsqr(iChild1, ref oBounds);
                    double d2Sqr = box_box_distsqr(iChild2, ref oBounds);
                    if ( d2Sqr < d1Sqr ) {
                        if ( d2Sqr < nearest_sqr )
                            find_nearest_triangles(iChild2, otherTree, TransformF, oBox, depth + 1, ref nearest_sqr, ref nearest_pair);
                        if ( d1Sqr < nearest_sqr )
                            find_nearest_triangles(iChild1, otherTree, TransformF, oBox, depth + 1, ref nearest_sqr, ref nearest_pair);
                    } else {
                        if (d1Sqr < nearest_sqr)
                            find_nearest_triangles(iChild1, otherTree, TransformF, oBox, depth + 1, ref nearest_sqr, ref nearest_pair);
                        if (d2Sqr < nearest_sqr)
                            find_nearest_triangles(iChild2, otherTree, TransformF, oBox, depth + 1, ref nearest_sqr, ref nearest_pair);
                    }

                }

            }
        }







        /// <summary>
        /// Does this ISpatial support IsInside() test (yes!)
        /// </summary>
        public bool SupportsPointContainment { get { return true; } }

        /// <summary>
        /// Returns true if point p is inside this mesh, using a ray-crossing parity test: a ray in a fixed
        /// direction is cast from p and the point is inside if it crosses the surface an odd number of times. The
        /// crossings are exact, with a symbolic perturbation of the ray (ExactRayTriangle.RayHitPerturbedDirection): a ray
        /// through an edge or a vertex crosses it once, a ray in the plane of a triangle not at all, so the parity is right for every closed mesh (each edge in
        /// two triangles) without self-intersections and every p off its surface (p on the surface: either answer).
        /// For open, non-manifold, self-intersecting or noisy meshes the parity has no meaning: use
        /// WindingNumber(p) &gt; 0.5 (the general inside test for such inputs is ROADMAP Phase 5 #5, generalized
        /// winding numbers).
        /// </summary>
        public virtual bool IsInside(Vector3d p)
        {
            // This is a raycast crossing-count test, which is not ideal!
            // Only works for closed meshes.

            //AxisAlignedBox3f bounds = get_box(root_index);
            //Vector3d outside = bounds.Center + 2 * bounds.Diagonal;

            //Vector3d rayDir = Vector3d.AxisX;

            // [RMS] this is just a random direction I picked...
            Vector3d rayDir = new Vector3d(0.331960519038825,0.462531727525156,0.822111072077288);

            //Vector3d rayOrigin = p - 2 * bounds.Width * rayDir;
            Vector3d rayOrigin = p;

            // (the direction as given, not renormalized: the line through p and p + rayDir)
            int nHits = CountCrossings(rayOrigin, rayDir);

            return (nHits % 2) != 0;
        }

        /// <summary>
        /// The number of crossings of the ray from origin along direction (need not be normalized) with the mesh,
        /// each counted once (ExactRayTriangle.RayHitPerturbedDirection: a ray through an edge or a vertex crosses exactly one
        /// triangle of a closed fan; FindAllHitTriangles counts every triangle there). IsInside's parity.
        /// </summary>
        internal int CountCrossings(Vector3d origin, Vector3d direction)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.IsInside: mesh has been modified since tree construction");
            Ray3d ray = new Ray3d(origin, direction, true);
            Vector3d lineDirection = ExactRayTriangle.LineDirection(ray.Origin, ray.Direction);
            return find_all_hit_triangles(root_index, null, ref ray, ref lineDirection, double.MaxValue, true);
        }







        /// <summary>
        /// Instances of this class can be passed in to the DoTraversal() function to implement your
        /// own tree-traversal queries.
        /// NextBoxF() is called for each box node. Return false from this function to halt terminate 
        /// that branch of the traversal, or true to descend into that box's children (boxes or triangles).
        /// NextTriangleF() is called for each triangle.
        /// </summary>
        public class TreeTraversal
        {
            // return false to terminate this branch
            // arguments are box and depth in tree
            public Func<AxisAlignedBox3f, int, bool> NextBoxF = (box,depth) => { return true; };
            // if set, called instead of NextBoxF with the exact (double precision) box
            public Func<AxisAlignedBox3d, int, bool> NextBoxDF = null;

            public Action<int> NextTriangleF = (tID) => { };
        }


        /// <summary>
        /// Hierarchically descend through the tree nodes, calling the TreeTrversal functions at each level
        /// </summary>
        public virtual void DoTraversal(TreeTraversal traversal)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.DoTraversal: mesh has been modified since tree construction");

            tree_traversal(root_index, 0, traversal);
        }

        bool next_box(TreeTraversal traversal, int iBox, int depth)
        {
            return (traversal.NextBoxDF != null) ? traversal.NextBoxDF(get_boxd(iBox), depth) : traversal.NextBoxF(get_box(iBox), depth);
        }

        // traversal implementation. you can override to customize this if necessary.
        protected virtual void tree_traversal(int iBox, int depth, TreeTraversal traversal)
        {
            int idx = box_to_index[iBox];

            if ( idx < triangles_end ) {
                // triange-list case, array is [N t1 t2 ... tN]
                int n = index_list[idx];
                for ( int i = 1; i <= n; ++i ) {
                    int ti = index_list[idx + i];
                    if (TriangleFilterF != null && TriangleFilterF(ti) == false)
                        continue;
                    traversal.NextTriangleF(ti);
                }
            } else {
                int i0 = index_list[idx];
                if ( i0 < 0 ) {
                    // negative index means we only have one 'child' box to descend into
                    i0 = (-i0) - 1;
                    if ( next_box(traversal, i0, depth+1) )
                        tree_traversal(i0, depth+1, traversal);
                } else {
                    // positive index, two sequential child box indices to descend into
                    i0 = i0 - 1;
                    if ( next_box(traversal, i0, depth+1) )
                        tree_traversal(i0, depth+1, traversal);
                    int i1 = index_list[idx + 1] - 1;
                    if ( next_box(traversal, i1, depth+1) )
                        tree_traversal(i1, depth+1, traversal);
                }
            }
        }





        /*
         *  Hierarchical Mesh Winding Number computation
         */


        // test / benchmark hook: run the legacy Jacobson hierarchical WindingCache instead of ExactWindingCache
        internal bool ForceLegacyWindingCache;

        volatile ExactWindingCache exact_winding_cache;
        volatile int exact_winding_cache_timestamp = -1;

        /// <summary>
        /// Thread-safe lazy access to the exact ray-plus-boundary generalized winding cache (Antipodal / FEWN).
        /// </summary>
        internal ExactWindingCache GetExactWindingCache()
        {
            int stamp = mesh.ShapeTimestamp;
            if (mesh_timestamp != stamp)
                throw new Exception("DMeshAABBTree3.WindingNumber: mesh has been modified since tree construction");
            if (exact_winding_cache_timestamp == stamp) {
                ExactWindingCache cached = exact_winding_cache;
                if (cached != null)
                    return cached;
            }
            lock (winding_cache_lock) {
                if (exact_winding_cache_timestamp != stamp || exact_winding_cache == null) {
                    ExactWindingCache built = ExactWindingCache.Build(mesh, box_to_index, index_list, triangles_end, root_index, box_centers.size);
                    exact_winding_cache = built;
                    exact_winding_cache_timestamp = stamp;
                    return built;
                }
                return exact_winding_cache;
            }
        }

        /// <summary>
        /// Evaluate the generalized winding number of the mesh at point p (exact sum of triangle solid angles / 4pi).
        /// For a closed mesh with outward-facing normals this is 1 inside, 0 outside (-1 inside for an
        /// inside-out mesh, and n inside n nested shells). For open meshes it varies smoothly, and
        /// WindingNumber &gt; 0.5 is a robust inside test.
        ///
        /// Uses an exact +x ray-crossing count (symbolically perturbed via ExactPredicates) plus the coupled
        /// Antipodal / FEWN exterior-edge boundary sum (Martens, Trettner, Bessmeltsev 2026; Xie, Hafner, Wojtan
        /// 2026), falling back to the direct solid-angle sum on disconnected triangle soups (|∂M| &gt;= F).
        /// On closed meshes (|∂M| = 0) this returns the exact integer winding number from a single O(log F) ray.
        /// A point exactly on a triangle of the mesh has the principal value: the mean of the two sides (the limit of the average
        /// over a small sphere), independent of the coordinate axes. On a flat face of a closed mesh it is
        /// exactly n + 1/2 (inside a triangle and on inner edges and vertices; so w &gt; 0.5 is false there), on a crease or a corner
        /// the dihedral or solid-angle fraction (0.25 on a cube edge, 0.125 at its corner; 0.75 on a reflex edge), rounded within the
        /// bound of the edge angles; a flat sheet or a single triangle has 0 on it. However many planes of other bodies pass through a flat face point, the value is exactly n + 1/2. The value on the surface is independent of the order of the triangles and of the order of their corners bit for bit, also on creases, corners, cone apexes and open meshes, except on a disconnected triangle soup (|∂M| &gt;= F), where the direct solid-angle sum runs in the tree's triangle order, which depends on the input order (the triangles through the point are summed in a canonical order, grouped by the exact direction of their normal, O(n log n) for n triangles through the point), so a threshold exactly at such a value gives the same answer for every input order, and the same bits at every power-of-two scale, also across extreme exponents.
        /// The cache is built on first use (under a lock), so this can be called from multiple threads.
        /// </summary>
        public virtual double WindingNumber(Vector3d p)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.WindingNumber: mesh has been modified since tree construction");

            if (ForceLegacyWindingCache == false)
                return GetExactWindingCache().Evaluate(p);

            // legacy hierarchical WindingCache (retained for protected API compatibility and A/B benchmarks)
            if (WindingCache == null || winding_cache_timestamp != mesh.ShapeTimestamp) {
                lock (winding_cache_lock) {
                    if (WindingCache == null || winding_cache_timestamp != mesh.ShapeTimestamp) {
                        build_winding_cache();
                        winding_cache_timestamp = mesh.ShapeTimestamp;
                    }
                }
            }

            double sum = branch_winding_num(root_index, p);
            return sum / (4.0 * Math.PI);
        }

        // evaluate winding number contribution for all triangles below iBox
        protected double branch_winding_num(int iBox, Vector3d p)
        {
            Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
            double branch_sum = 0;

            int idx = box_to_index[iBox];
            if (idx < triangles_end) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i) {
                    int ti = index_list[idx + i];
                    mesh.GetTriVertices(ti, ref a, ref b, ref c);
                    branch_sum += MathUtil.TriSolidAngle(a, b, c, ref p);
                }

            } else {                                // internal node, either 1 or 2 child boxes
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;

                    // if we have winding cache, we can more efficiently compute contribution of all triangles
                    // below this box. Otherwise, recursively descend tree.
                    bool contained = box_contains(iChild1, p);
                    if (contained == false && WindingCache.ContainsKey(iChild1))
                        branch_sum += evaluate_box_winding_cache(iChild1, p);
                    else
                        branch_sum += branch_winding_num(iChild1, p);

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    bool contained1 = box_contains(iChild1, p);
                    if (contained1 == false && WindingCache.ContainsKey(iChild1))
                        branch_sum += evaluate_box_winding_cache(iChild1, p);
                    else
                        branch_sum += branch_winding_num(iChild1, p);

                    bool contained2 = box_contains(iChild2, p);
                    if (contained2 == false && WindingCache.ContainsKey(iChild2))
                        branch_sum += evaluate_box_winding_cache(iChild2, p);
                    else
                        branch_sum += branch_winding_num(iChild2, p);
                }
            }

            return branch_sum;
        }


        Dictionary<int, List<int>> WindingCache;
        volatile int winding_cache_timestamp = -1;
        readonly object winding_cache_lock = new object();

        protected void build_winding_cache()
        {
            // The basic strategy to build the winding cache is to descend the tree until we hit a node with N
            // triangles below it, then build a cache for those triangles. We also (currently) build all caches
            // above such a node, because it makes a big speed difference. Changing this threshold does not appear
            // to make a big difference in query speed, but it does affect the build time and memory usage.
            // If the mesh is large, we can use larger caches, but on a small mesh it may result in
            // not actually getting that many caches, which is les compute-efficient. 
            // So, we step up as the threshold the mesh gets larger.
            // [TODO] profile this? would be nice to have a functional relationship, but it is not linear...
            int WINDING_CACHE_THRESH = 100;
            if (Mesh.TriangleCount > 250000)
                WINDING_CACHE_THRESH = 500;
            if (Mesh.TriangleCount > 1000000)
                WINDING_CACHE_THRESH = 1000;

            WindingCache = new Dictionary<int, List<int>>();
            HashSet<int> root_hash;
            build_winding_cache(root_index, 0, WINDING_CACHE_THRESH, out root_hash);

            // [RMS] some debugging info
            //int cache_count = 0;
            //foreach (var value in WindingCache.Values)
            //    cache_count += value.Count;
            //System.Console.WriteLine("total cached kb: {0}  tricount {1} caches {2} boxes {3}  ", cache_count*sizeof(int)/1024, Mesh.TriangleCount, WindingCache.Count, box_centers.size);
        }
        protected int build_winding_cache(int iBox, int depth, int tri_count_thresh, out HashSet<int> tri_hash)
        {
            tri_hash = null;

            int idx = box_to_index[iBox];
            if (idx < triangles_end) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                return num_tris;

            } else {                                // internal node, either 1 or 2 child boxes
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    int num_child_tris = build_winding_cache(iChild1, depth+1, tri_count_thresh, out tri_hash);

                    // if count in child is large enough, we already built a cache at lower node
                    return num_child_tris;

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    // let each child build its own cache if it wants. If so, it will return the
                    // list of its child tris
                    HashSet<int> child2_hash;
                    int num_tris_1 = build_winding_cache(iChild1, depth+1, tri_count_thresh, out tri_hash);
                    int num_tris_2 = build_winding_cache(iChild2, depth+1, tri_count_thresh, out child2_hash);
                    bool build_cache = (num_tris_1 + num_tris_2 > tri_count_thresh);

                    if (depth == 0)
                        return num_tris_1 + num_tris_2;  // cannot build cache at level 0...

                    // collect up the triangles we need. there are various cases depending on what children already did
                    if ( tri_hash != null || child2_hash != null || build_cache ) {
                        if ( tri_hash == null && child2_hash != null ) {
                            collect_triangles(iChild1, child2_hash);
                            tri_hash = child2_hash;
                        } else {
                            if (tri_hash == null) {
                                tri_hash = new HashSet<int>();
                                collect_triangles(iChild1, tri_hash);
                            }
                            if (child2_hash == null)
                                collect_triangles(iChild2, tri_hash);
                            else
                                tri_hash.UnionWith(child2_hash);
                        }
                    }
                    if ( build_cache )
                        make_box_winding_cache(iBox, tri_hash);

                    return (num_tris_1 + num_tris_2);
                }
            }
        }

        /// collect all triangles under iBox, find open edges [a,b],
        /// and add them all to a list associated with iBox.
        /// An edge between two triangles that run along it in the same direction (inconsistent orientation)
        /// is part of the boundary of the patch too, twice; without it the winding number is wrong.
        protected void make_box_winding_cache(int iBox, HashSet<int> triangles)
        {
            Util.gDevAssert(WindingCache.ContainsKey(iBox) == false);

            List<int> edges = new List<int>();
            foreach ( int tid in triangles ) {
                Index3i tri = Mesh.GetTriangle(tid);
                Index3i nbr_tris = Mesh.GetTriNeighbourTris(tid);
                for ( int j = 0; j < 3; ++j) {
                    int a = tri[j], b = tri[(j + 1) % 3];
                    bool open = nbr_tris[j] == DMesh3.InvalidID || triangles.Contains(nbr_tris[j]) == false
                        || IndexUtil.find_tri_ordered_edge(a, b, Mesh.GetTriangle(nbr_tris[j])) >= 0;
                    if ( open ) {
                        edges.Add(b);
                        edges.Add(a);
                    }
                }
            }
            WindingCache[iBox] = edges;
        }

        // evaluate the winding cache for iBox
        protected double evaluate_box_winding_cache(int iBox, Vector3d p)
        {
            List<int> boxcache = WindingCache[iBox];
            int N = boxcache.Count / 2;
            // evaluate winding calc over arbitrary triangle fan that "closes" 
            // the open mesh below this box. 
            Vector3d c = box_centers[iBox];
            double cluster_sum = 0;
            for (int i = 0; i < N; ++i) {
                Vector3d a = Mesh.GetVertex(boxcache[2 * i]);
                Vector3d b = Mesh.GetVertex(boxcache[2 * i + 1]);
                cluster_sum += MathUtil.TriSolidAngle(a, b, c, ref p);
            }
            // contribution of open mesh is -sum over fan
            return -cluster_sum;
        }


        // collect all the triangles below iBox in a hash
        protected void collect_triangles(int iBox, HashSet<int> triangles)
        {
            int idx = box_to_index[iBox];
            if (idx < triangles_end) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i)
                    triangles.Add(index_list[idx + i]);
            } else {
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    collect_triangles((-iChild1) - 1, triangles);
                } else {                           // 2 children, descend closest first
                    collect_triangles(iChild1 - 1, triangles);
                    collect_triangles(index_list[idx + 1] - 1, triangles);
                }
            }
        }

        // the triangles below iBox appended to the list, in tree order (each triangle is in exactly one leaf)
        protected void collect_triangles(int iBox, List<int> triangles)
        {
            int idx = box_to_index[iBox];
            if (idx < triangles_end) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i)
                    triangles.Add(index_list[idx + i]);
            } else {
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {
                    collect_triangles((-iChild1) - 1, triangles);
                } else {
                    collect_triangles(iChild1 - 1, triangles);
                    collect_triangles(index_list[idx + 1] - 1, triangles);
                }
            }
        }









        /*
          *  Fast Mesh Winding Number computation
          */

        /// <summary>
        /// FWN beta parameter - is 2.0 in paper
        /// </summary>
        public double FWNBeta = 2.0;

        /// <summary>
        /// FWN approximation order. can be 1 or 2. 2 is more accurate, obviously.
        /// </summary>
        public int FWNApproxOrder = 2;


        /// <summary>
        /// Fast approximation of the winding number at p using far-field (dipole) approximations
        /// (Barill et al. 2018, Fast Winding Numbers). Same conventions as WindingNumber(p) (1 inside,
        /// 0 outside for a closed outward-oriented mesh), but the result is approximate (errors of a few
        /// percent up to about 0.1 are normal); accuracy is controlled by FWNBeta and FWNApproxOrder. The cache is built on the first call
        /// (thread-safe). Much faster than WindingNumber for many queries on large meshes. Scale-free: the expansion of a box
        /// is used by its centre and radius only (no absolute tolerance), so scaling the mesh and p by a power of two gives
        /// the same value bit for bit, also for tiny parts or parts far from the origin, as long as the areas (squares of the
        /// edge lengths) and the terms of the expansion (up to the fifth power of the distance) stay in the normal range:
        /// part sizes and query distances between about 2^-200 (6e-61) and 2^200. Outside that the expansion of a box is
        /// not used where its fifth power of the distance leaves the normal range (exact sums: right, but slow), and the
        /// cache's own sums can lose the last bits.
        /// </summary>
        public virtual double FastWindingNumber(Vector3d p)
        {
            if (mesh_timestamp != mesh.ShapeTimestamp)
                throw new Exception("DMeshAABBTree3.FastWindingNumber: mesh has been modified since tree construction");

            // the cache is built on first use, possibly by several threads at once, so build it under a
            // lock; the timestamp is set (volatile) only once the cache is complete
            if (FastWindingCache == null || fast_winding_cache_timestamp != mesh.ShapeTimestamp) {
                lock (fast_winding_cache_lock) {
                    if (FastWindingCache == null || fast_winding_cache_timestamp != mesh.ShapeTimestamp) {
                        build_fast_winding_cache();
                        fast_winding_cache_timestamp = mesh.ShapeTimestamp;
                    }
                }
            }

            // (the flat traversal makes the same decisions and sums the same terms in the same order as branch_fast_winding_num:
            // the value is the same bit for bit; FastWindingForceScalar takes the reference path)
            double sum = (fast_winding_flat != null && FastWindingForceScalar == false && FWNBeta >= 1.7320508075688772)
                ? flat_fast_winding_num(root_index, ref p)
                : branch_fast_winding_num(root_index, p);
            return sum;
        }

        // evaluate winding number contribution for all triangles below iBox
        protected double branch_fast_winding_num(int iBox, Vector3d p)
        {
            Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
            double branch_sum = 0;

            int idx = box_to_index[iBox];
            if (idx < triangles_end) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                Vector3d[] verts = fast_winding_leaf_vertices;
                int i = 1;
#if NET8_0_OR_GREATER
                // (groups of four triangles in the lanes of a vector: the same terms, bit for bit, FastWindingLeafKernel)
                double[] lanes = fast_winding_leaf_lanes;
                if (lanes != null && num_tris >= 2 && FastWindingForceScalar == false) {
                    int lane_o = fast_winding_leaf_lane_start[iBox];
                    for (; i <= num_tris; i += 4, lane_o += FastWindingLeafKernel.GroupSize) {
                        int n = Math.Min(4, num_tris - i + 1);
                        if (FastWindingLeafKernel.TrySum(lanes, lane_o, ref p, n, ref branch_sum) == false)
                            break;      // a triangle that needs the rescaled path: the scalar loop below, from this group on
                    }
                }
#endif
                for (; i <= num_tris; ++i) {
                    int o = 3 * (idx + i);
                    branch_sum += MathUtil.TriSolidAngle(verts[o], verts[o + 1], verts[o + 2], ref p) / MathUtil.FourPI;
                }

            } else {                                // internal node, either 1 or 2 child boxes
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;

                    // if we have winding cache, we can more efficiently compute contribution of all triangles
                    // below this box. Otherwise, recursively descend tree.
                    if (use_fast_winding_expansion(iChild1, ref p))
                        branch_sum += evaluate_box_fast_winding_cache(iChild1, ref p);
                    else
                        branch_sum += branch_fast_winding_num(iChild1, p);

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    if (use_fast_winding_expansion(iChild1, ref p))
                        branch_sum += evaluate_box_fast_winding_cache(iChild1, ref p);
                    else
                        branch_sum += branch_fast_winding_num(iChild1, p);

                    if (use_fast_winding_expansion(iChild2, ref p))
                        branch_sum += evaluate_box_fast_winding_cache(iChild2, ref p);
                    else
                        branch_sum += branch_fast_winding_num(iChild2, p);
                }
            }

            return branch_sum;
        }

        // the gate of the far-field expansion of a child box (branch_fast_winding_num and the test hook below)
        // (with FWNBeta below sqrt(3) the padded box as before: there the box test still matters, and the padding keeps a
        // point on a triangle inside the boxes above it under rounding, as callers that subtract the exact terms of the
        // triangles a point lies on rely on, eg ExactMeshBoolean.front_generalized_winding; from sqrt(3) on the centre and
        // radius exclude those boxes already, see box_contains_unpadded)
        bool use_fast_winding_expansion(int iBox, ref Vector3d p)
        {
            bool contained = FWNBeta >= 1.7320508075688772 ? box_contains_unpadded(iBox, p) : box_contains(iBox, p);
            return contained == false && can_use_fast_winding_cache(iBox, ref p);
        }

        /// <summary> Test hook: the number of triangles FastWindingNumber(p) sums exactly (the rest by expansions); the cache must have been built by a FastWindingNumber call. </summary>
        internal int FastWindingExactTriangleCount(Vector3d p)
        {
            return fast_winding_exact(root_index, ref p, null);
        }
        /// <summary> Test hook: the triangles FastWindingNumber(p) sums exactly, added to into (as FastWindingExactTriangleCount). </summary>
        internal void FastWindingExactTriangles(Vector3d p, List<int> into)
        {
            fast_winding_exact(root_index, ref p, into);
        }
        int fast_winding_exact(int iBox, ref Vector3d p, List<int> into)
        {
            int idx = box_to_index[iBox];
            if (idx < triangles_end) {
                int n = index_list[idx];
                if (into != null)
                    for (int i = 1; i <= n; ++i)
                        into.Add(index_list[idx + i]);
                return n;
            }
            int iChild1 = index_list[idx], count = 0;
            if (iChild1 < 0) {
                iChild1 = (-iChild1) - 1;
                if (use_fast_winding_expansion(iChild1, ref p) == false)
                    count += fast_winding_exact(iChild1, ref p, into);
            } else {
                iChild1 = iChild1 - 1;
                int iChild2 = index_list[idx + 1] - 1;
                if (use_fast_winding_expansion(iChild1, ref p) == false)
                    count += fast_winding_exact(iChild1, ref p, into);
                if (use_fast_winding_expansion(iChild2, ref p) == false)
                    count += fast_winding_exact(iChild2, ref p, into);
            }
            return count;
        }


        // The traversal of FastWindingNumber on flat arrays: the DVector lookups of box_to_index, index_list, box_centers and
        // box_extents and the construction of a box per test were about half of the time of a query on a mesh whose queries sum
        // hundreds of exact terms. Per box: its bounds (centre -/+ extents, as AxisAlignedBox3d builds them) and the centre and
        // radius of its expansion, so the two tests of a child (contained, expansion allowed) read one entry.
        struct FWFlatBox
        {
            public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
            public double CX, CY, CZ, R;
            public bool Cached;
        }
        FWFlatBox[] fast_winding_flat;
        int[] fast_winding_flat_to_index, fast_winding_flat_index_list;

        void build_fast_winding_flat()
        {
            int n = box_centers.size;
            var flat = new FWFlatBox[n];
            for (int i = 0; i < n; ++i) {
                Vector3d c = box_centers[i], e = box_extents[i];
                ref FWFlatBox f = ref flat[i];
                f.MinX = c.x - e.x; f.MinY = c.y - e.y; f.MinZ = c.z - e.z;
                f.MaxX = c.x + e.x; f.MaxY = c.y + e.y; f.MaxZ = c.z + e.z;
                if (fast_winding_cached[i]) {
                    f.Cached = true;
                    f.CX = FastWindingCache[i].Center.x; f.CY = FastWindingCache[i].Center.y; f.CZ = FastWindingCache[i].Center.z;
                    f.R = FastWindingCache[i].R;
                }
            }
            var toIndex = new int[box_to_index.size];
            for (int i = 0; i < toIndex.Length; ++i) toIndex[i] = box_to_index[i];
            var list = new int[index_list.size];
            for (int i = 0; i < list.Length; ++i) list[i] = index_list[i];
            fast_winding_flat_to_index = toIndex;
            fast_winding_flat_index_list = list;
            fast_winding_flat = flat;
        }

        // the contribution of child box iBox of a box: its expansion if allowed (use_fast_winding_expansion, with FWNBeta >= sqrt 3), else its triangles
        double flat_fast_winding_child(int iBox, ref Vector3d p)
        {
            ref FWFlatBox f = ref fast_winding_flat[iBox];
            if (f.Cached
                && (f.MinX <= p.x && f.MinY <= p.y && f.MinZ <= p.z && f.MaxX >= p.x && f.MaxY >= p.y && f.MaxZ >= p.z) == false) {
                // (can_use_fast_winding_cache)
                double dx = p.x - f.CX, dy = p.y - f.CY, dz = p.z - f.CZ;
                double dist_qp = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                double magnitude = Math.Max(Math.Abs(p.x), Math.Max(Math.Abs(p.y), Math.Abs(p.z)))
                    + Math.Max(Math.Abs(f.CX), Math.Max(Math.Abs(f.CY), Math.Abs(f.CZ)));
                if (dist_qp > FWNBeta * f.R + 3.552713678800501e-15 * magnitude) {
                    double d2 = dist_qp * dist_qp, d5 = d2 * d2 * dist_qp;
                    if (d5 >= 2.2250738585072014e-308 && d5 <= 5.617791046444737e306)
                        return evaluate_box_fast_winding_cache(iBox, ref p);
                }
            }
            return flat_fast_winding_num(iBox, ref p);
        }

        // branch_fast_winding_num on the flat arrays
        double flat_fast_winding_num(int iBox, ref Vector3d p)
        {
            double branch_sum = 0;
            int idx = fast_winding_flat_to_index[iBox];
            int[] list = fast_winding_flat_index_list;
            if (idx < triangles_end) {
                int num_tris = list[idx];
                Vector3d[] verts = fast_winding_leaf_vertices;
                int i = 1;
#if NET8_0_OR_GREATER
                double[] lanes = fast_winding_leaf_lanes;
                if (lanes != null && num_tris >= 2) {
                    int lane_o = fast_winding_leaf_lane_start[iBox];
                    for (; i <= num_tris; i += 4, lane_o += FastWindingLeafKernel.GroupSize) {
                        int n = Math.Min(4, num_tris - i + 1);
                        if (FastWindingLeafKernel.TrySum(lanes, lane_o, ref p, n, ref branch_sum) == false)
                            break;
                    }
                }
#endif
                for (; i <= num_tris; ++i) {
                    int o = 3 * (idx + i);
                    branch_sum += MathUtil.TriSolidAngle(verts[o], verts[o + 1], verts[o + 2], ref p) / MathUtil.FourPI;
                }
            } else {
                int iChild1 = list[idx];
                if (iChild1 < 0) {
                    branch_sum += flat_fast_winding_child((-iChild1) - 1, ref p);
                } else {
                    branch_sum += flat_fast_winding_child(iChild1 - 1, ref p);
                    branch_sum += flat_fast_winding_child(list[idx + 1] - 1, ref p);
                }
            }
            return branch_sum;
        }

        struct FWNInfo
        {
            public Vector3d Center;
            public double R;
            public Vector3d Order1Vec;
            public Matrix3d Order2Mat;
        }

        // per box (indexed by box id), valid where fast_winding_cached is set (arrays: the lookups are in the
        // inner loop of every evaluation)
        FWNInfo[] FastWindingCache;
        bool[] fast_winding_cached;
        Vector3d[] fast_winding_leaf_vertices;
        // the leaves of two or more triangles as groups of four in vector lanes (FastWindingLeafKernel), and the start of the
        // groups of each box; null without 256-bit vectors
        double[] fast_winding_leaf_lanes;
        int[] fast_winding_leaf_lane_start;
        /// <summary> Test hook: FastWindingNumber on the reference path (the DVector traversal, the exact terms one triangle at a time with MathUtil.TriSolidAngle) instead of the flat traversal and FastWindingLeafKernel; the same value bit for bit </summary>
        internal bool FastWindingForceScalar;
        volatile int fast_winding_cache_timestamp = -1;
        readonly object fast_winding_cache_lock = new object();

        /// <summary> Test hook: the number of boxes, and the cache of a box (false if it has none); the cache must have been built by a FastWindingNumber call. </summary>
        internal int BoxCountForTests => box_centers.size;
        internal bool TryGetFastWindingCoefficients(int iBox, out Vector3d center, out double radius, out Vector3d order1, out Matrix3d order2)
        {
            center = Vector3d.Zero; radius = 0; order1 = Vector3d.Zero; order2 = Matrix3d.Zero;
            if (fast_winding_cached == null || !fast_winding_cached[iBox]) return false;
            ref FWNInfo info = ref FastWindingCache[iBox];
            center = info.Center; radius = info.R; order1 = info.Order1Vec; order2 = info.Order2Mat;
            return true;
        }

        protected void build_fast_winding_cache()
        {
            // set this to a larger number to ignore caches if number of triangles is too small.
            // (seems to be no benefit to doing this...is holdover from tree-decomposition FWN code)
            int WINDING_CACHE_THRESH = 1;

            // (scale-free areas: with the absolute epsilon of GetTriInfo every triangle of a part with edges below about
            // 1e-8 had area 0, so the centre of every box of it was 0/0 and its expansion never used: a part of size 1e-7
            // in a unit frame, eg two spheres next to a part 1e8 away, made every query an exact sum over all their
            // triangles, #693)
            MeshTriInfoCache triCache = new MeshTriInfoCache(mesh, true);

            // the corners of the leaf triangles, in the order of index_list (contiguous for the leaf loop)
            fast_winding_leaf_vertices = new Vector3d[3 * triangles_end];
            for (int iBox = 0; iBox < box_to_index.size; ++iBox) {
                int idx = box_to_index[iBox];
                if (idx >= triangles_end)
                    continue;
                int num_tris = index_list[idx];
                for (int i = 1; i <= num_tris; ++i) {
                    int o = 3 * (idx + i);
                    mesh.GetTriVertices(index_list[idx + i], ref fast_winding_leaf_vertices[o], ref fast_winding_leaf_vertices[o + 1], ref fast_winding_leaf_vertices[o + 2]);
                }
            }
            fast_winding_leaf_lanes = null;
            fast_winding_leaf_lane_start = null;
#if NET8_0_OR_GREATER
            if (FastWindingLeafKernel.Available && (long)triangles_end * FastWindingLeafKernel.GroupSize < int.MaxValue / 2) {      // (beyond that, about 29M leaf triangles, the scalar path only)
                int groups = 0;
                for (int iBox = 0; iBox < box_to_index.size; ++iBox) {
                    int idx = box_to_index[iBox];
                    if (idx < triangles_end && index_list[idx] >= 2)
                        groups += (index_list[idx] + 3) / 4;
                }
                var lanes = new double[FastWindingLeafKernel.GroupSize * groups];
                var starts = new int[box_to_index.size];
                int next = 0;
                for (int iBox = 0; iBox < box_to_index.size; ++iBox) {
                    int idx = box_to_index[iBox];
                    if (idx >= triangles_end || index_list[idx] < 2)
                        continue;
                    int num_tris = index_list[idx];
                    starts[iBox] = next;
                    for (int i = 1; i <= num_tris; i += 4, next += FastWindingLeafKernel.GroupSize)
                        FastWindingLeafKernel.StoreGroup(lanes, next, fast_winding_leaf_vertices, 3 * (idx + i), Math.Min(4, num_tris - i + 1));
                }
                fast_winding_leaf_lanes = lanes;
                fast_winding_leaf_lane_start = starts;
            }
#endif
            FastWindingCache = new FWNInfo[box_centers.size];
            fast_winding_cached = new bool[box_centers.size];
            List<int> root_list;
            build_fast_winding_cache_lists(root_index, 0, WINDING_CACHE_THRESH, out root_list, triCache);
            fast_winding_flat = null;
            build_fast_winding_flat();
        }
        // the levels of the tree whose two subtrees build their caches concurrently (2^3 = 8 tasks at most): each
        // subtree writes only the cache entries of its own boxes, its triangle set is its own, and the work per box and
        // the order of its sums are those of the serial build, so the cache is the same bit for bit (0: the plain
        // recursion, the reference of FastWindingParallelBuildTests; any value gives the same cache)
        internal static int FastWindingParallelDepth = 3;

        int build_fast_winding_cache_lists(int iBox, int depth, int tri_count_thresh, out List<int> tri_list, MeshTriInfoCache triCache)
        {
            tri_list = null;

            int idx = box_to_index[iBox];
            if (idx < triangles_end) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                return num_tris;

            } else {                                // internal node, either 1 or 2 child boxes
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    int num_child_tris = build_fast_winding_cache_lists(iChild1, depth + 1, tri_count_thresh, out tri_list, triCache);

                    // if count in child is large enough, we already built a cache at lower node
                    return num_child_tris;

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    // let each child build its own cache if it wants. If so, it will return the
                    // list of its child tris
                    List<int> child2_list;
                    int num_tris_1, num_tris_2;
                    if (depth < FastWindingParallelDepth) {
                        var lists = new List<int>[2];
                        var counts = new int[2];
                        gParallel.ForRange(2, (k) => counts[k] = build_fast_winding_cache_lists(k == 0 ? iChild1 : iChild2, depth + 1, tri_count_thresh, out lists[k], triCache));
                        num_tris_1 = counts[0]; num_tris_2 = counts[1];
                        tri_list = lists[0]; child2_list = lists[1];
                    } else {
                        num_tris_1 = build_fast_winding_cache_lists(iChild1, depth + 1, tri_count_thresh, out tri_list, triCache);
                        num_tris_2 = build_fast_winding_cache_lists(iChild2, depth + 1, tri_count_thresh, out child2_list, triCache);
                    }
                    bool build_cache = (num_tris_1 + num_tris_2 > tri_count_thresh);

                    if (depth == 0)
                        return num_tris_1 + num_tris_2;  // cannot build cache at level 0...

                    // collect up the triangles we need. there are various cases depending on what children already did.
                    // The order of the list is the order the coefficient sums run in (and so their last bits): the list of the
                    // second child first if only that one has one (the first child's triangles are appended), otherwise the first
                    // child's, then the second's. Every triangle is below one leaf only, so no duplicates occur.
                    if (tri_list != null || child2_list != null || build_cache) {
                        if (tri_list == null && child2_list != null) {
                            var merged = new List<int>(num_tris_1 + num_tris_2);
                            merged.AddRange(child2_list);
                            collect_triangles(iChild1, merged);
                            tri_list = merged;
                        } else {
                            var merged = new List<int>(num_tris_1 + num_tris_2);
                            if (tri_list == null) collect_triangles(iChild1, merged);
                            else merged.AddRange(tri_list);
                            if (child2_list == null) collect_triangles(iChild2, merged);
                            else merged.AddRange(child2_list);
                            tri_list = merged;
                        }
                    }
                    if (build_cache)
                        make_box_fast_winding_cache(iBox, tri_list, triCache);

                    return (num_tris_1 + num_tris_2);
                }
            }
        }


        // The build with a HashSet per box that the tree used until 2026-11-12; kept (unused: protected, so part of the API of
        // upstream 1.0.324) while build_fast_winding_cache_lists above is the one the cache uses
        protected int build_fast_winding_cache(int iBox, int depth, int tri_count_thresh, out HashSet<int> tri_hash, MeshTriInfoCache triCache)
        {
            tri_hash = null;

            int idx = box_to_index[iBox];
            if (idx < triangles_end) {            // triange-list case, array is [N t1 t2 ... tN]
                int num_tris = index_list[idx];
                return num_tris;

            } else {                                // internal node, either 1 or 2 child boxes
                int iChild1 = index_list[idx];
                if (iChild1 < 0) {                 // 1 child, descend if nearer than cur min-dist
                    iChild1 = (-iChild1) - 1;
                    int num_child_tris = build_fast_winding_cache(iChild1, depth + 1, tri_count_thresh, out tri_hash, triCache);

                    // if count in child is large enough, we already built a cache at lower node
                    return num_child_tris;

                } else {                            // 2 children, descend closest first
                    iChild1 = iChild1 - 1;
                    int iChild2 = index_list[idx + 1] - 1;

                    // let each child build its own cache if it wants. If so, it will return the
                    // list of its child tris
                    HashSet<int> child2_hash;
                    int num_tris_1, num_tris_2;
                    if (depth < FastWindingParallelDepth) {
                        var hashes = new HashSet<int>[2];
                        var counts = new int[2];
                        gParallel.ForRange(2, (k) => counts[k] = build_fast_winding_cache(k == 0 ? iChild1 : iChild2, depth + 1, tri_count_thresh, out hashes[k], triCache));
                        num_tris_1 = counts[0]; num_tris_2 = counts[1];
                        tri_hash = hashes[0]; child2_hash = hashes[1];
                    } else {
                        num_tris_1 = build_fast_winding_cache(iChild1, depth + 1, tri_count_thresh, out tri_hash, triCache);
                        num_tris_2 = build_fast_winding_cache(iChild2, depth + 1, tri_count_thresh, out child2_hash, triCache);
                    }
                    bool build_cache = (num_tris_1 + num_tris_2 > tri_count_thresh);

                    if (depth == 0)
                        return num_tris_1 + num_tris_2;  // cannot build cache at level 0...

                    // collect up the triangles we need. there are various cases depending on what children already did
                    if (tri_hash != null || child2_hash != null || build_cache) {
                        if (tri_hash == null && child2_hash != null) {
                            collect_triangles(iChild1, child2_hash);
                            tri_hash = child2_hash;
                        } else {
                            if (tri_hash == null) {
                                tri_hash = new HashSet<int>();
                                collect_triangles(iChild1, tri_hash);
                            }
                            if (child2_hash == null)
                                collect_triangles(iChild2, tri_hash);
                            else
                                tri_hash.UnionWith(child2_hash);
                        }
                    }
                    if (build_cache)
                        make_box_fast_winding_cache(iBox, tri_hash, triCache);

                    return (num_tris_1 + num_tris_2);
                }
            }
        }


        // check if we can use fwn 
        protected bool can_use_fast_winding_cache(int iBox, ref Vector3d q)
        {
            if (fast_winding_cached[iBox] == false)
                return false;
            ref FWNInfo cacheInfo = ref FastWindingCache[iBox];

            double dist_qp = cacheInfo.Center.Distance(ref q);
            // (a slack of the coordinates' rounding beside beta R, 2^-48 of their magnitude (exact under 2^k): a point on a
            // triangle is within R of the centre in exact arithmetic, but the stored corners, centre and the query carry
            // rounding of a few units in the last place of the coordinates, which for a part whose size is near that
            // resolution (a sphere of radius 3e-4 at 1e12, collapsed onto a few grid points) let a box above the
            // triangle a point lies on take the expansion; the padded box of before kept those exact)
            Vector3d cc = cacheInfo.Center;
            double magnitude = Math.Max(Math.Abs(q.x), Math.Max(Math.Abs(q.y), Math.Abs(q.z)))
                + Math.Max(Math.Abs(cc.x), Math.Max(Math.Abs(cc.y), Math.Abs(cc.z)));
            if (dist_qp > FWNBeta * cacheInfo.R + 3.552713678800501e-15 * magnitude) {
                // (the expansion divides by the fifth power of the distance (times 4 pi): only where that is a normal double,
                // ie distances from about 2^-204 to 2^203.8. Below, it underflowed to 0 or a subnormal and the value was
                // NaN, infinite or wrong (a sphere of size 2^-210: NaN for every query); above 2^1019, 4 pi d^5 overflows
                // and the second-order term lost its d (x) d part (finite, 18 % off); the exact sum is right there)
                double d2 = dist_qp * dist_qp, d5 = d2 * d2 * dist_qp;
                return d5 >= 2.2250738585072014e-308 && d5 <= 5.617791046444737e306;
            }

            return false;
        }


        // compute FWN cache for all triangles underneath this box
        protected void make_box_fast_winding_cache(int iBox, IEnumerable<int> triangles, MeshTriInfoCache triCache)
        {
            Util.gDevAssert(fast_winding_cached[iBox] == false);

            // construct cache
            FWNInfo cacheInfo = new FWNInfo();
            FastTriWinding.ComputeCoeffs(Mesh, triangles, ref cacheInfo.Center, ref cacheInfo.R, ref cacheInfo.Order1Vec, ref cacheInfo.Order2Mat, triCache);

            FastWindingCache[iBox] = cacheInfo;
            fast_winding_cached[iBox] = true;
        }

        // evaluate the FWN cache for iBox
        protected double evaluate_box_fast_winding_cache(int iBox, ref Vector3d q)
        {
            ref FWNInfo cacheInfo = ref FastWindingCache[iBox];

            if (FWNApproxOrder == 2)
                return FastTriWinding.EvaluateOrder2Approx(ref cacheInfo.Center, ref cacheInfo.Order1Vec, ref cacheInfo.Order2Mat, ref q);
            else
                return FastTriWinding.EvaluateOrder1Approx(ref cacheInfo.Center, ref cacheInfo.Order1Vec, ref q);
        }










        /// <summary>
        /// Total sum of volumes of all boxes in the tree. Mainly useful to evaluate tree quality.
        /// </summary>
        public double TotalVolume()
        {
            double volSum = 0;
            TreeTraversal t = new TreeTraversal() {
                NextBoxF = (box, depth) => {
                    volSum += box.Volume;
                    return true;
                }
            };
            DoTraversal(t);
            return volSum;
        }

        /// <summary>
        /// Total sum-of-extents over all boxes in the tree. Mainly useful to evaluate tree quality.
        /// </summary>
        public double TotalExtentSum()
        {
            double extSum = 0;
            TreeTraversal t = new TreeTraversal() {
                NextBoxF = (box, depth) => {
                    extSum += box.Extents.LengthL1;
                    return true;
                }
            };
            DoTraversal(t);
            return extSum;
        }


        /// <summary>
        /// Root bounding box of tree (note: tree must be built by calling Build() first!)
        /// </summary>
        public AxisAlignedBox3d Bounds {
            get { return get_boxd(root_index); }
        }



        //
        // Internals - data structures, construction, etc
        //




        // storage for box nodes. 
        //   - box_to_index is a pointer into index_list
        //   - box_centers and box_extents are the centers/extents of the bounding boxes
        protected DVector<int> box_to_index;
        protected DVector<Vector3d> box_centers;
        protected DVector<Vector3d> box_extents;

        // list of indices for a given box. There is *no* marker/sentinel between
        // boxes, you have to get the starting index from box_to_index[]
        //
        // There are three kinds of records:
        //   - if i < triangles_end, then the list is a number of triangles,
        //       stored as [N t1 t2 t3 ... tN]
        //   - if i > triangles_end and index_list[i] < 0, this is a single-child
        //       internal box, with index (-index_list[i])-1     (shift-by-one in case actual value is 0!)
        //   - if i > triangles_end and index_list[i] > 0, this is a two-child
        //       internal box, with indices index_list[i]-1 and index_list[i+1]-1
        protected DVector<int> index_list;

        // index_list[i] for i < triangles_end is a triangle-index list, otherwise box-index pair/single
        protected int triangles_end = -1;

        // box_to_index[root_index] is the root node of the tree
        protected int root_index = -1;








        void build_top_down(bool bSorted)
        {
            // build list of valid triangles & centers. We skip any
            // triangles that have infinite/garbage vertices...
            int i = 0;
            int[] triangles = new int[mesh.TriangleCount];
            Vector3d[] centers = new Vector3d[mesh.TriangleCount];
            foreach ( int ti in mesh.TriangleIndices()) {
                Vector3d centroid = mesh.GetTriCentroid(ti);
                // (each coordinate: the squared length overflowed for finite centroids above about 1e154, and every
                // triangle of such a mesh was skipped)
                bool bInvalid = !(Math.Abs(centroid.x) <= double.MaxValue && Math.Abs(centroid.y) <= double.MaxValue
                    && Math.Abs(centroid.z) <= double.MaxValue);
                if (bInvalid) {
                    // (the sum of three finite corners above about 6e307 overflows: a third of each corner first, which
                    // is not the same double as the sum's third, so only here; before, such triangles were skipped)
                    Index3i f = mesh.GetTriangle(ti);
                    Vector3d a = mesh.GetVertex(f.a), b = mesh.GetVertex(f.b), c = mesh.GetVertex(f.c);
                    double third = 1.0 / 3.0;
                    centroid = new Vector3d(a.x * third + b.x * third + c.x * third, a.y * third + b.y * third + c.y * third,
                        a.z * third + b.z * third + c.z * third);
                    bInvalid = !(Math.Abs(centroid.x) <= double.MaxValue && Math.Abs(centroid.y) <= double.MaxValue
                        && Math.Abs(centroid.z) <= double.MaxValue);
                }
                if (bInvalid == false) {
                    triangles[i] = ti;
                    centers[i] = centroid;
                    i++;
                } // otherwise skip this tri
            }
            // (the triangles kept: before, the skipped ones' slots were split too, as triangle 0 at the origin)
            int count = i;

            boxes_set tris = new boxes_set();
            boxes_set nodes = new boxes_set();
            AxisAlignedBox3d rootBox;
            int leafLimit = Math.Max(TopDownLeafMaxTriCount, 2);    // a set is a leaf if its count is below this; below 2 the split never ends
            int rootnode = (bSorted) ?
                split_tri_set_sorted(triangles, centers, 0, count, 0, leafLimit, tris, nodes, out rootBox)
                : split_tri_set_midpoint(triangles, centers, 0, count, 0, leafLimit, tris, nodes, out rootBox);

            box_to_index = tris.box_to_index;
            box_centers = tris.box_centers;
            box_extents = tris.box_extents;
            index_list = tris.index_list;
            triangles_end = tris.iIndicesCur;
            int iIndexShift = triangles_end;
            int iBoxShift = tris.iBoxCur;

            // ok now append internal node boxes & index ptrs
            for ( i = 0; i < nodes.iBoxCur; ++i ) {
                box_centers.insert(nodes.box_centers[i], iBoxShift + i);
                box_extents.insert(nodes.box_extents[i], iBoxShift + i);
                // internal node indices are shifted
                box_to_index.insert(iIndexShift + nodes.box_to_index[i], iBoxShift + i);
            }

            // now append index list
            for ( i = 0; i < nodes.iIndicesCur; ++i ) {
                int child_box = nodes.index_list[i];
                if ( child_box < 0 ) {        // this is a triangles box
                    child_box = (-child_box) - 1;
                } else {
                    child_box += iBoxShift;
                }
                child_box = child_box + 1;
                index_list.insert(child_box, iIndexShift + i);
            }

            root_index = rootnode + iBoxShift;
        }



        class AxisComp : IComparer<Vector3d>
        {
            public int Axis = 0;
            // Compares by Height, Length, and Width.
            public int Compare(Vector3d a, Vector3d b) {
                return a[Axis].CompareTo(b[Axis]);
            }
        }

        // returns box id

        class boxes_set
        {
            public DVector<int> box_to_index = new DVector<int>();
            public DVector<Vector3d> box_centers = new DVector<Vector3d>();
            public DVector<Vector3d> box_extents = new DVector<Vector3d>();
            public DVector<int> index_list = new DVector<int>();
            public int iBoxCur = 0;
            public int iIndicesCur = 0;
        }

        int split_tri_set_sorted(int[] triangles, Vector3d[] centers, int iStart, int iCount, int depth, int minTriCount,
            boxes_set tris, boxes_set nodes, out AxisAlignedBox3d box)
        {
            box = AxisAlignedBox3d.Empty;
            int iBox = -1;

            if ( iCount < minTriCount ) {
                // append new triangles box
                iBox = tris.iBoxCur++;
                tris.box_to_index.insert(tris.iIndicesCur, iBox);

                tris.index_list.insert(iCount, tris.iIndicesCur++);
                for (int i = 0; i < iCount; ++i) {
                    tris.index_list.insert(triangles[iStart+i], tris.iIndicesCur++);
                    box.Contain(mesh.GetTriBounds(triangles[iStart + i]));
                }

                tris.box_centers.insert(box.Center, iBox);
                tris.box_extents.insert(box.Extents, iBox);
                
                return -(iBox+1);
            }

            AxisComp c = new AxisComp() { Axis = depth % 3 };
            Array.Sort(centers, triangles, iStart, iCount, c);
            int mid = iCount / 2;
            int n0 = mid;
            int n1 = iCount - mid;

            // create child boxes
            AxisAlignedBox3d box1;
            int child0 = split_tri_set_sorted(triangles, centers, iStart, n0, depth + 1, minTriCount, tris, nodes, out box);
            int child1 = split_tri_set_sorted(triangles, centers, iStart+mid, n1, depth + 1, minTriCount, tris, nodes, out box1);
            box.Contain(box1);

            // append new box
            iBox = nodes.iBoxCur++;
            nodes.box_to_index.insert(nodes.iIndicesCur, iBox);

            nodes.index_list.insert(child0, nodes.iIndicesCur++);
            nodes.index_list.insert(child1, nodes.iIndicesCur++);

            nodes.box_centers.insert(box.Center, iBox);
            nodes.box_extents.insert(box.Extents, iBox);

            return iBox;
        }








        int split_tri_set_midpoint(int[] triangles, Vector3d[] centers, int iStart, int iCount, int depth, int minTriCount,
            boxes_set tris, boxes_set nodes, out AxisAlignedBox3d box)
        {
            box = AxisAlignedBox3d.Empty;
            int iBox = -1;

            if ( iCount < minTriCount ) {
                // append new triangles box
                iBox = tris.iBoxCur++;
                tris.box_to_index.insert(tris.iIndicesCur, iBox);

                tris.index_list.insert(iCount, tris.iIndicesCur++);
                for (int i = 0; i < iCount; ++i) {
                    tris.index_list.insert(triangles[iStart+i], tris.iIndicesCur++);
                    box.Contain(mesh.GetTriBounds(triangles[iStart + i]));
                }

                tris.box_centers.insert(box.Center, iBox);
                tris.box_extents.insert(box.Extents, iBox);
                
                return -(iBox+1);
            }

            //compute interval along an axis and find midpoint
            int axis = depth % 3;
            Interval1d interval = Interval1d.Empty;
            for ( int i = 0; i < iCount; ++i ) 
                interval.Contain(centers[iStart + i][axis]);
            double midpoint = interval.Center;

            int n0, n1;
            // (any spread splits: a spread below an absolute 1e-8 (small meshes, thin sets) made another tree than the same
            // mesh scaled up, and so other tie-breaks in the queries; a midpoint that rounds onto an end is handled below)
            if (interval.a < interval.b) {
                // we have to re-sort the centers & triangles lists so that centers < midpoint
                // are first, so that we can recurse on the two subsets. We walk in from each side,
                // until we find two out-of-order locations, then we swap them.
                int l = 0;
                int r = iCount - 1;
                while (l < r) {
                    // [RMS] is <= right here? if v.axis == midpoint, then this loop
                    //   can get stuck unless one of these has an equality test. But
                    //   I did not think enough about if this is the right thing to do...
                    // (bounded: when the extremes are adjacent doubles, the midpoint can round to the larger one, so
                    // every center is <= midpoint; the scan ran past the set, into the other sets or out of the array)
                    while (l < iCount && centers[iStart + l][axis] <= midpoint)
                        l++;
                    // (r >= 0 bounds the scan when every center is above the midpoint: that needs a midpoint of -infinity,
                    // which the sum of two finite centers of about -MaxValue gives, since the overflow fallback of the
                    // centroids can return finite centers up to MaxValue; then n0 is 0 and the half and half rule below applies)
                    while (r >= 0 && centers[iStart + r][axis] > midpoint)
                        r--;
                    if (l >= r)
                        break;      //done!
                    //swap
                    Vector3d tmpc = centers[iStart + l]; centers[iStart + l] = centers[iStart + r];  centers[iStart + r] = tmpc;
                    int tmpt = triangles[iStart + l]; triangles[iStart + l] = triangles[iStart + r]; triangles[iStart + r] = tmpt;
                }

                n0 = l;
                n1 = iCount - n0;
                // a side left empty (every center on one side of the rounded midpoint): half and half, as for a
                // near-empty interval (before, the same set recursed with the next axis, without end on all three:
                // a stack overflow)
                if (n0 < 1 || n1 < 1) {
                    n0 = iCount / 2;
                    n1 = iCount - n0;
                }
            } else {
                // interval is near-empty, so no point trying to do sorting, just split half and half
                n0 = iCount / 2;
                n1 = iCount - n0;
            }

            // create child boxes
            AxisAlignedBox3d box1;
            int child0 = split_tri_set_midpoint(triangles, centers, iStart, n0, depth + 1, minTriCount, tris, nodes, out box);
            int child1 = split_tri_set_midpoint(triangles, centers, iStart+n0, n1, depth + 1, minTriCount, tris, nodes, out box1);
            box.Contain(box1);

            // append new box
            iBox = nodes.iBoxCur++;
            nodes.box_to_index.insert(nodes.iIndicesCur, iBox);

            nodes.index_list.insert(child0, nodes.iIndicesCur++);
            nodes.index_list.insert(child1, nodes.iIndicesCur++);

            nodes.box_centers.insert(box.Center, iBox);
            nodes.box_extents.insert(box.Extents, iBox);

            return iBox;
        }









        // strategy here is:
        //  1) partition triangles by vertex one-rings into leaf boxes
        //      1a) first pass where we skip one-rings that have < 3 free tris
        //      1b) second pass where we handle any missed tris
        //  2) sequentially combine N leaf boxes into (N/2 + N%2) layer 2 boxes
        //  3) repeat until layer K has only 1 box, which is root of tree
        void build_by_one_rings(ClusterPolicy ePolicy)
        {
            box_to_index = new DVector<int>();
            box_centers = new DVector<Vector3d>();
            box_extents = new DVector<Vector3d>();
            int iBoxCur = 0;

            index_list = new DVector<int>();
            int iIndicesCur = 0;

            // replace w/ BitArray ?
            byte[] used_triangles = new byte[mesh.MaxTriangleID];
            Array.Clear(used_triangles, 0, used_triangles.Length);

            // temporary buffer
            int nMaxEdgeCount = mesh.GetMaxVtxEdgeCount();
            int[] temp_tris = new int[2*nMaxEdgeCount];

            // first pass: cluster by one-ring, but if # of free tris
            //  in a ring is small (< 3), push onto spill list to try again,
            //  because those tris might be picked up by a bigger cluster
            DVector<int> spill = new DVector<int>();
            foreach ( int vid in mesh.VertexIndices() ) {
                int tCount = add_one_ring_box(vid, used_triangles, temp_tris,
                    ref iBoxCur, ref iIndicesCur, spill, 3);
                if (tCount < 3)
                    spill.Add(vid);
            }

            // second pass: check any spill vertices. Most are probably gone 
            // now, but a few stray triangles might still exist
            int N = spill.Length;
            for ( int si = 0; si < N; ++si ) {
                int vid = spill[si];
                add_one_ring_box(vid, used_triangles, temp_tris,
                    ref iBoxCur, ref iIndicesCur, null, 0);
            }


            // [RMS] test code to make sure each triangle is in exactly one list
            //foreach ( int tid in mesh.TriangleIndices() ) {
            //    int n = used_triangles[tid];
            //    if (n != 1)
            //        Util.gBreakToDebugger();
            //}

            // keep track of where triangle lists end
            triangles_end = iIndicesCur;

            // this defines ClusterPolicy.Default
            //ClusterFunctionType clusterF = cluster_boxes;
            //ClusterFunctionType clusterF = cluster_boxes_matrix;
            ClusterFunctionType clusterF = cluster_boxes_nearsearch;

            if (ePolicy == ClusterPolicy.Fastest)
                clusterF = cluster_boxes;
            else if (ePolicy == ClusterPolicy.MinimalVolume)
                clusterF = cluster_boxes_matrix;
            else if (ePolicy == ClusterPolicy.FastVolumeMetric)
                clusterF = cluster_boxes_nearsearch;

            // ok, now repeatedly cluster current layer of N boxes into N/2 + N%2 boxes,
            // until we hit a 1-box layer, which is root of the tree
            int nPrevEnd = iBoxCur;
            int nLayerSize = clusterF(0, iBoxCur, ref iBoxCur, ref iIndicesCur);
            int iStart = nPrevEnd;
            int iCount = iBoxCur - nPrevEnd;
            while ( nLayerSize > 1 ) {
                nPrevEnd = iBoxCur;
                nLayerSize = clusterF(iStart, iCount, ref iBoxCur, ref iIndicesCur);
                iStart = nPrevEnd;
                iCount = iBoxCur - nPrevEnd;
            }

            root_index = iBoxCur - 1;
        }



        // Appends a box that contains free triangles in one-ring of vertex vid.
        // If tri count is < spill threshold, push onto spill list instead.
        // Returns # of free tris found.
        int add_one_ring_box(int vid, byte[] used_triangles, int[] temp_tris, 
            ref int iBoxCur, ref int iIndicesCur,
            DVector<int> spill, int nSpillThresh )
        {
            // collect free triangles
            int num_free = 0;
            foreach ( int tid in mesh.VtxTrianglesItr(vid) ) {
                if ( used_triangles[tid] == 0 ) 
                    temp_tris[num_free++] = tid;
            }

            // none free, get out
            if (num_free == 0)
                return 0;

            // if we only had a couple free triangles, wait and see if
            // they get picked up by another vert
            if (num_free < nSpillThresh) {
                spill.Add(vid);
                return num_free;
            }

            // append new box
            AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
            int iBox = iBoxCur++;
            box_to_index.insert(iIndicesCur, iBox);

            index_list.insert(num_free, iIndicesCur++);
            for (int i = 0; i < num_free; ++i) {
                index_list.insert(temp_tris[i], iIndicesCur++);
                used_triangles[temp_tris[i]]++;     // incrementing for sanity check below, just need to set to 1
                box.Contain(mesh.GetTriBounds(temp_tris[i]));
            }

            box_centers.insert(box.Center, iBox);
            box_extents.insert(box.Extents, iBox);
            return num_free;
        }


        public delegate int ClusterFunctionType(int iStart, int iCount, ref int iBoxCur, ref int iIndicesCur);

        // Turn a span of N boxes into N/2 boxes, by pairing boxes
        // Except, of course, if N is odd, then we get N/2+1, where the +1
        // box has a single child box (ie just a copy).
        // [TODO] instead merge that extra box into on of parents? Reduces tree depth by 1
        int cluster_boxes(int iStart, int iCount, ref int iBoxCur, ref int iIndicesCur)
        {
            int[] indices = new int[iCount];
            for (int i = 0; i < iCount; ++i)
                indices[i] = iStart + i;

            int nDim = 0;
            Array.Sort(indices, (a, b) => {
                double axis_min_a = box_centers[a][nDim] - box_extents[a][nDim];
                double axis_min_b = box_centers[b][nDim] - box_extents[b][nDim];
                return (axis_min_a == axis_min_b) ? 0 :
                            (axis_min_a < axis_min_b) ? -1 : 1;
            });

            int nPairs = iCount / 2;
            int nLeft = iCount - 2 * nPairs;

            // this is dumb! but lets us test the rest...
            for ( int pi = 0; pi < nPairs; pi++ ) {
                int i0 = indices[2*pi];
                int i1 = indices[2*pi + 1];

                Vector3d center, extent;
                get_combined_box(i0, i1, out center, out extent);

                // append new box
                int iBox = iBoxCur++;
                box_to_index.insert(iIndicesCur, iBox);

                index_list.insert(i0+1, iIndicesCur++);
                index_list.insert(i1+1, iIndicesCur++);

                box_centers.insert(center, iBox);
                box_extents.insert(extent, iBox);
            }

            // [todo] could we merge with last other box? need a way to tell
            //   that there are 3 children though...could use negative index for that?
            if ( nLeft > 0 ) {
                if (nLeft > 1)
                    Util.gBreakToDebugger();
                int iLeft = indices[2*nPairs];
                duplicate_box(iLeft, ref iBoxCur, ref iIndicesCur);
            }

            return nPairs + nLeft;
        }






        // Turn a span of N boxes into N/2 boxes, by pairing boxes
        // Except, of course, if N is odd, then we get N/2+1, where the +1
        // box has a single child box (ie just a copy).
        // [TODO] instead merge that extra box into on of parents? Reduces tree depth by 1
        int cluster_boxes_nearsearch(int iStart, int iCount, ref int iBoxCur, ref int iIndicesCur)
        {
            int[] indices = new int[iCount];
            for (int i = 0; i < iCount; ++i)
                indices[i] = iStart + i;

            Func<int, int, double> boxMetric = combined_box_volume;
            //Func<int, int, double> boxMetric = combined_box_length;

            // sort indices by x axis
            // cycling axes (ie at each depth) seems to produce much worse results...
            int nDim = 0;
            Array.Sort(indices, (a, b) => {
                double axis_min_a = box_centers[a][nDim] - box_extents[a][nDim];
                double axis_min_b = box_centers[b][nDim] - box_extents[b][nDim];
                return (axis_min_a == axis_min_b) ? 0 :
                            (axis_min_a < axis_min_b) ? -1 : 1;
            });

            int nPairs = iCount / 2;
            int nLeft = iCount - 2 * nPairs;

            // bounded greedy clustering. 
            // Search ahead next N boxes in sorted-by-axis list, and find
            // the one that creates minimal box metric when combined with us.
            int N = BottomUpClusterLookahead;
            int[] nextNi = new int[N];
            double[] nextNc = new double[N];
            int pj;
            for ( int pi = 0; pi < iCount-1; pi++ ) {
                int i0 = indices[pi];
                if (i0 < 0)
                    continue;
                int nStop = Math.Min(N, iCount - pi - 1);
                for ( int k = 0; k < nStop; ++k ) {
                    pj = pi + k + 1;
                    nextNi[k] = pj;
                    int ik = indices[pj];
                    if (ik < 0)
                        nextNc[k] = double.MaxValue;
                    else
                        nextNc[k] =  boxMetric(i0, ik);
                }
                Array.Sort(nextNc, nextNi, 0, nStop);
                if (nextNc[0] == double.MaxValue)
                    continue;

                pj = nextNi[0];
                int i1 = indices[pj];
                if (i1 < 0)
                    Util.gBreakToDebugger();

                Vector3d center, extent;
                get_combined_box(i0, i1, out center, out extent);

                // append new box
                int iBox = iBoxCur++;
                box_to_index.insert(iIndicesCur, iBox);

                index_list.insert(i0+1, iIndicesCur++);
                index_list.insert(i1+1, iIndicesCur++);

                box_centers.insert(center, iBox);
                box_extents.insert(extent, iBox);

                indices[pi] = -(indices[pi]+1);
                indices[pj] = -(indices[pj]+1);
            }

            // [todo] could we merge with last other box? need a way to tell
            //   that there are 3 children though...could use negative index for that?
            if (nLeft > 0) {
                int iLeft = -1;
                for (int i = 0; iLeft < 0 && i < indices.Length; ++i)
                    if (indices[i] >= 0)
                        iLeft = indices[i];
                duplicate_box(iLeft, ref iBoxCur, ref iIndicesCur);
            }

            return nPairs + nLeft;
        }








        static double find_smallest_upper(double[,] m, ref int ii, ref int jj)
        {
            double v = double.MaxValue;
            int rows = m.GetLength(0);
            int cols = m.GetLength(1);
            for (int i = 0; i < rows; ++i) {
                for (int j = i+1; j < cols; ++j) {
                    if ( m[i,j] < v ) {
                        v = m[i, j];
                        ii = i;
                        jj = j;
                    }
                }
            }
            return v;
        }


        // greedy-optimal clustering of boxes. Compute all-pairs distance matrix, and 
        // then incrementally pull out minimal pairs. This does a great job but it
        // gets insanely slow because the all-pairs matrix takes too long...
        //   (actually the real cost is probably find_smallest_upper_matrix, which maybe
        //    we could avoid by sorting rows? not sure...)
        int cluster_boxes_matrix(int iStart, int iCount, ref int iBoxCur, ref int iIndicesCur)
        {
            int[] indices = new int[iCount];
            for (int i = 0; i < iCount; ++i)
                indices[i] = iStart + i;

            Func<int, int, double> boxMetric = combined_box_volume;

            double[,] matrix = new double[iCount, iCount];
            for (int i = 0; i < iCount; ++i) {
                for (int j = 0; j <= i; ++j)
                    matrix[i, j] = double.MaxValue;
                for (int j = i + 1; j < iCount; ++j) {
                    matrix[i, j] = boxMetric(indices[i], indices[j]);
                }
            }

            int nPairs = iCount / 2;
            int nLeft = iCount - 2 * nPairs;

            for (int k = 0; k < nPairs; ++k ) {
                int si = 0, sj = 0;
                bool bFound = false;
                while (!bFound) {
                    /*double s = */find_smallest_upper(matrix, ref si, ref sj);
                    if (indices[si] >= 0 && indices[sj] >= 0)
                        bFound = true;
                    matrix[si, sj] = double.MaxValue;
                }

                int i0 = indices[si];
                int i1 = indices[sj];

                Vector3d center, extent;
                get_combined_box(i0, i1, out center, out extent);

                // append new box
                int iBox = iBoxCur++;
                box_to_index.insert(iIndicesCur, iBox);

                index_list.insert(i0 + 1, iIndicesCur++);
                index_list.insert(i1 + 1, iIndicesCur++);

                box_centers.insert(center, iBox);
                box_extents.insert(extent, iBox);

                indices[si] = -(indices[si]+1);
                indices[sj] = -(indices[sj]+1);
            }

            // [todo] could we merge with last other box? need a way to tell
            //   that there are 3 children though...could use negative index for that?
            if (nLeft > 0) {
                int iLeft = -1;
                for (int i = 0; iLeft < 0 && i < indices.Length; ++i)
                    if (indices[i] >= 0)
                        iLeft = indices[i];
                duplicate_box(iLeft, ref iBoxCur, ref iIndicesCur);
            }

            return nPairs + nLeft;
        }






        void duplicate_box(int i, ref int iBoxCur, ref int iIndicesCur)
        {
            // duplicate box at this level... ?
            int iBox = iBoxCur++;
            box_to_index.insert(iIndicesCur, iBox);

            // negative index means only one child
            index_list.insert(-(i+1), iIndicesCur++);
                
            box_centers.insert(box_centers[i], iBox);
            box_extents.insert(box_extents[i], iBox);
        }




        // construct box that contains two boxes
        void get_combined_box(int b0, int b1, out Vector3d center, out Vector3d extent)
        {
            Vector3d c0 = box_centers[b0];
            Vector3d e0 = box_extents[b0];
            Vector3d c1 = box_centers[b1];
            Vector3d e1 = box_extents[b1];

            double minx = Math.Min(c0.x - e0.x, c1.x - e1.x);
            double maxx = Math.Max(c0.x + e0.x, c1.x + e1.x);
            double miny = Math.Min(c0.y - e0.y, c1.y - e1.y);
            double maxy = Math.Max(c0.y + e0.y, c1.y + e1.y);
            double minz = Math.Min(c0.z - e0.z, c1.z - e1.z);
            double maxz = Math.Max(c0.z + e0.z, c1.z + e1.z);

            center = new Vector3d(0.5 * (minx + maxx), 0.5 * (miny + maxy), 0.5 * (minz + maxz));
            extent = new Vector3d(0.5 * (maxx - minx), 0.5 * (maxy - miny), 0.5 * (maxz - minz));
        }


        // Boxes are stored in double precision: with float boxes, meshes far from the origin (eg UTM
        // coordinates, where float resolution is ~0.5m) had boxes that did not contain their triangles,
        // so ray casts and nearest-point queries missed them.
        // The padding of every box (stored boxes are tight; queries use them padded by this, so the rounding of c +- e
        // can never make a box miss a triangle). It is proportional to the larger of the size of the mesh and its
        // distance from the origin, 2^-40 of it (thousands of units in the last place), so that scaling a mesh by a
        // power of two scales the padding exactly and a query gives the same answer bit for bit: a fixed padding
        // (50 * Epsilonf) changed the order in which the boxes of a nearest-point query are visited, and with it the
        // triangle that wins a tie. It also stays far below the detail of the mesh (a padding of a fraction of the
        // size would make the boxes of a fine part of a large scene overlap, and the queries slow). Coordinates so
        // large that their sum overflows get the fixed padding (too small there, as before).
        double box_eps = 50.0 * MathUtil.Epsilonf;

        // the padding for a root box with this center and half extents (see box_eps)
        internal static double ComputeBoxPadding(Vector3d rootCenter, Vector3d rootExtent)
        {
            double size = 2 * Math.Max(rootExtent.x, Math.Max(rootExtent.y, rootExtent.z));
            double far = Math.Max(Math.Abs(rootCenter.x) + rootExtent.x, Math.Max(Math.Abs(rootCenter.y) + rootExtent.y, Math.Abs(rootCenter.z) + rootExtent.z));
            double m = Math.Max(size, far);
            if (!(m < double.MaxValue) || !(m > 0))
                return 50.0 * MathUtil.Epsilonf;
            return m * 9.0949470177292824e-13;      // 2^-40
        }

        // float box for the public TreeTraversal.NextBoxF; rounded outwards so it contains the double box
        AxisAlignedBox3f get_box(int iBox)
        {
            AxisAlignedBox3d b = get_boxd(iBox);
            return new AxisAlignedBox3f(
                new Vector3f(round_down(b.Min.x), round_down(b.Min.y), round_down(b.Min.z)),
                new Vector3f(round_up(b.Max.x), round_up(b.Max.y), round_up(b.Max.z)));
        }
        // (a finite double beyond the float range converts to the infinity on its own side; the bound on the other side is then +-float.MaxValue, not the infinity)
        internal static float round_down(double v)
        {
            float f = (float)v;
            if (f <= v) return f;
            return float.IsPositiveInfinity(f) ? float.MaxValue : next_float(f, -1);
        }
        internal static float round_up(double v)
        {
            float f = (float)v;
            if (f >= v) return f;
            return float.IsNegativeInfinity(f) ? -float.MaxValue : next_float(f, 1);
        }
        // The bits are read and written in place: BitConverter.GetBytes allocated two arrays per call (up to about 200 B per
        // box of a NextBoxF traversal), and BitConverter.SingleToInt32Bits does not exist on netstandard2.0.
        internal static unsafe float next_float(float f, int dir)
        {
            if (float.IsNaN(f) || float.IsInfinity(f)) return f;
            if (f == 0) return dir * float.Epsilon;
            int bits = *(int*)&f;
            bits += ((f > 0) == (dir > 0)) ? 1 : -1;
            return *(float*)&bits;
        }
        AxisAlignedBox3d get_boxd(int iBox)
        {
            Vector3d c = box_centers[iBox];
            Vector3d e = box_extents[iBox];
            return new AxisAlignedBox3d(ref c, e.x + box_eps, e.y + box_eps, e.z + box_eps);
        }
        AxisAlignedBox3d get_boxd(int iBox, Func<Vector3d, Vector3d> TransformF)
        {
            if (TransformF != null) {
                AxisAlignedBox3d box = get_boxd(iBox);
                return BoundsUtil.Bounds(ref box, TransformF);
            } else {
                return get_boxd(iBox);
            }
        }

        double box_ray_intersect_t(int iBox, Ray3d ray)
        {
            Vector3d c = box_centers[iBox];
            Vector3d e = box_extents[iBox];
            AxisAlignedBox3d box = new AxisAlignedBox3d(ref c, e.x + box_eps, e.y + box_eps, e.z + box_eps);

            double ray_t;
            // (a culling test: the conservative form never misses a box that the exact test hits, and makes no exact computation)
            if (IntrExactBox3.RayAabbMay(ref ray.Origin, ref ray.Direction, ref box, 0, out ray_t)) {
                return ray_t;
            } else {
                return double.PositiveInfinity;     // (a miss: farther than any limit, double.MaxValue included)
            }
        }

        bool box_box_intersect(int iBox, ref AxisAlignedBox3d testBox)
        {
            // [TODO] could compute this w/o constructing box
            Vector3d c = box_centers[iBox];
            Vector3d e = box_extents[iBox];
            AxisAlignedBox3d box = new AxisAlignedBox3d(ref c, e.x + box_eps, e.y + box_eps, e.z + box_eps);

            return box.Intersects(testBox);
        }

        double box_box_distsqr(int iBox, ref AxisAlignedBox3d testBox)
        {
            // [TODO] could compute this w/o constructing box
            Vector3d c = box_centers[iBox];
            Vector3d e = box_extents[iBox];
            AxisAlignedBox3d box = new AxisAlignedBox3d(ref c, e.x + box_eps, e.y + box_eps, e.z + box_eps);
            return box.DistanceSquared(ref testBox);
        }


        double box_distance_sqr(int iBox, Vector3d p)
        {
            // [TODO] could compute this w/o constructing box
            Vector3d c = box_centers[iBox];
            Vector3d e = box_extents[iBox];
            AxisAlignedBox3d box = new AxisAlignedBox3d(ref c, e.x + box_eps, e.y + box_eps, e.z + box_eps);

            return box.DistanceSquared(p);
        }


        // the stored (tight) box, without box_eps: the gate of the far-field expansion in branch_fast_winding_num. The
        // padding (2^-40 of the mesh's distance from the origin) is there so that queries never miss a triangle; here it
        // only decides whether the expansion of a box may be used, which its centre and radius decide already: R is the
        // largest distance from the stored centre (whatever its rounding) to a vertex, so the tight box lies in the cube of half size R around it
        // and every point of it is within sqrt(3) R; with FWNBeta >= sqrt(3) (default 2) a point at more than FWNBeta R
        // is outside the tight box, up to the rounding of the stored box (the margin (2 - sqrt(3)) R = 0.27 R absorbs it).
        // For a smaller FWNBeta the test still matters, and the padded box is used as before. Padded, the boxes of a small
        // part far from the origin (a part of size 1 at 1e12: a padding of 1.8) contained the queries near them, and
        // the expansion was not used (#693).
        bool box_contains_unpadded(int iBox, Vector3d p)
        {
            Vector3d c = box_centers[iBox];
            Vector3d e = box_extents[iBox];
            AxisAlignedBox3d box = new AxisAlignedBox3d(ref c, e.x, e.y, e.z);
            return box.Contains(p);
        }

        protected bool box_contains(int iBox, Vector3d p)
        {
            // [TODO] this could be way faster...
            Vector3d c = box_centers[iBox];
            Vector3d e = box_extents[iBox];
            AxisAlignedBox3d box = new AxisAlignedBox3d(ref c, e.x + box_eps, e.y + box_eps, e.z + box_eps);
            return box.Contains(p);
        }


        double combined_box_volume(int b0, int b1)
        {
            Vector3d c0 = box_centers[b0];
            Vector3d e0 = box_extents[b0];
            Vector3d c1 = box_centers[b1];
            Vector3d e1 = box_extents[b1];
            double minx = Math.Min(c0.x - e0.x, c1.x - e1.x);
            double maxx = Math.Max(c0.x + e0.x, c1.x + e1.x);
            double miny = Math.Min(c0.y - e0.y, c1.y - e1.y);
            double maxy = Math.Max(c0.y + e0.y, c1.y + e1.y);
            double minz = Math.Min(c0.z - e0.z, c1.z - e1.z);
            double maxz = Math.Max(c0.z + e0.z, c1.z + e1.z);
            return (maxx - minx) * (maxy - miny) * (maxz - minz);
        }
        double combined_box_length(int b0, int b1)
        {
            Vector3d c0 = box_centers[b0];
            Vector3d e0 = box_extents[b0];
            Vector3d c1 = box_centers[b1];
            Vector3d e1 = box_extents[b1];
            double minx = Math.Min(c0.x - e0.x, c1.x - e1.x);
            double maxx = Math.Max(c0.x + e0.x, c1.x + e1.x);
            double miny = Math.Min(c0.y - e0.y, c1.y - e1.y);
            double maxy = Math.Max(c0.y + e0.y, c1.y + e1.y);
            double minz = Math.Min(c0.z - e0.z, c1.z - e1.z);
            double maxz = Math.Max(c0.z + e0.z, c1.z + e1.z);
            return (maxx - minx)*(maxx - minx) + (maxy - miny)*(maxy - miny) + (maxz - minz)*(maxz - minz);
        }



        // 1) make sure we can reach every tri in mesh through tree (also demo of how to traverse tree...)
        // 2) make sure that triangles are contained in parent boxes
        public void TestCoverage()
        {
            int[] tri_counts = new int[mesh.MaxTriangleID];
            Array.Clear(tri_counts, 0, tri_counts.Length);
            int[] parent_indices = new int[box_to_index.Length];
            Array.Clear(parent_indices, 0, parent_indices.Length);

            test_coverage(tri_counts, parent_indices, root_index);

            foreach (int ti in mesh.TriangleIndices())
                if (tri_counts[ti] != 1)
                    Util.gBreakToDebugger();
        }

        // accumulate triangle counts and track each box-parent index. 
        // also checks that triangles are contained in boxes
        private void test_coverage(int[] tri_counts, int[] parent_indices, int iBox)
        {
            int idx = box_to_index[iBox];

            debug_check_child_tris_in_box(iBox);

            if ( idx < triangles_end ) {
                // triange-list case, array is [N t1 t2 ... tN]
                int n = index_list[idx];
                AxisAlignedBox3d box = get_boxd(iBox);
                for ( int i = 1; i <= n; ++i ) {
                    int ti = index_list[idx + i];
                    tri_counts[ti]++;

                    Index3i tv = mesh.GetTriangle(ti);
                    for ( int j = 0; j < 3; ++j ) {
                        Vector3d v = mesh.GetVertex(tv[j]);
                        if (!box.Contains(v))
                            Util.gBreakToDebugger();
                    }
                }

            } else {
                int i0 = index_list[idx];
                if ( i0 < 0 ) {
                    // negative index means we only have one 'child' box to descend into
                    i0 = (-i0) - 1;
                    parent_indices[i0] = iBox;
                    test_coverage(tri_counts, parent_indices, i0);
                } else {
                    // positive index, two sequential child box indices to descend into
                    i0 = i0 - 1;
                    parent_indices[i0] = iBox;
                    test_coverage(tri_counts, parent_indices, i0);
                    int i1 = index_list[idx + 1];
                    i1 = i1 - 1;
                    parent_indices[i1] = iBox;
                    test_coverage(tri_counts, parent_indices, i1);
                }
            }
        }
        // do full tree traversal below iBox and make sure that all triangles are further
        // than box-distance-sqr
        void debug_check_child_tri_distances(int iBox, Vector3d p)
        {
            double fBoxDistSqr = box_distance_sqr(iBox, p);

            TreeTraversal t = new TreeTraversal() {
                NextTriangleF = (tID) => {
                    double fTriDistSqr = MeshQueries.TriDistanceSqr(mesh, tID, p);
                    if (fTriDistSqr < fBoxDistSqr)
                        if ( Math.Abs(fTriDistSqr - fBoxDistSqr) > MathUtil.ZeroTolerance*100 )
                            Util.gBreakToDebugger();
                }
            };
            tree_traversal(iBox, 0, t);
        }

        // do full tree traversal below iBox to make sure that all child triangles are contained
        void debug_check_child_tris_in_box(int iBox)
        {
            AxisAlignedBox3d box = get_boxd(iBox);
            TreeTraversal t = new TreeTraversal() {
                NextTriangleF = (tID) => {
                    Index3i tv = mesh.GetTriangle(tID);
                    for (int j = 0; j < 3; ++j) {
                        Vector3d v = mesh.GetVertex(tv[j]);
                        if (box.Contains(v) == false)
                            Util.gBreakToDebugger();
                    }
                }
            };
            tree_traversal(iBox, 0, t);
        }



    }
}
