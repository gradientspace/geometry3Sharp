using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace g3
{
    public struct QuadtreeHeightHit2d
    {
        public int Id;
        public double Height;
    }

    /// <summary>
    /// Index of XY triangles with affine Z interpolation inside them; a point beside a triangle, within tolerance, gets the height
    /// of the nearest point of its boundary. It keeps a snapshot of them, unless built by <see cref="Over"/>. Concurrent queries own their output buffers.
    /// </summary>
    public sealed class TriangleQuadtree2d
    {
        Triangle3d[] items;
        readonly LooseQuadtree2d tree;

        public TriangleQuadtree2d() : this(new Triangle3d[0]) { }
        public TriangleQuadtree2d(IReadOnlyList<Triangle3d> triangles, bool parallelBuild = true)
        {
            if (triangles == null) throw new ArgumentNullException(nameof(triangles));
            items = Copy(triangles, parallelBuild);
            tree = LooseQuadtree2d.FromSource(new BoundsOfTriangles { Items = items }, items.Length, parallelBuild);
        }
        TriangleQuadtree2d(Triangle3d[] shared, LooseQuadtree2d built)
        {
            items = shared;
            tree = built;
        }
        static Triangle3d[] Copy(IReadOnlyList<Triangle3d> triangles, bool parallel)
        {
            var copy = new Triangle3d[triangles.Count];
            var array = triangles as Triangle3d[];
            if (array == null) {
                for (int i = 0; i < copy.Length; ++i) copy[i] = triangles[i];
            } else if (parallel && copy.Length >= LooseQuadtree2d.ParallelThreshold) {
                int size = LooseQuadtree2d.ParallelThreshold, blocks = (copy.Length + size - 1) / size;
                Parallel.For(0, blocks, k => Array.Copy(array, k * size, copy, k * size, Math.Min(size, copy.Length - k * size)));
            } else {
                Array.Copy(array, copy, copy.Length);
            }
            return copy;
        }
        struct BoundsOfTriangles : IBoxSource
        {
            internal Triangle3d[] Items;
            public AxisAlignedBox2d Box(int index) { return QuadtreeGeometry2d.Bounds(Items[index]); }
        }
        /// <summary>
        /// An index over the caller's array, without a copy of the triangles. The caller must not change them while the index is in use: it
        /// would not notice, and its answers would be wrong. Insert leaves the array alone: the first one moves the triangles to a copy.
        /// </summary>
        public static TriangleQuadtree2d Over(Triangle3d[] triangles, bool parallelBuild = true)
        {
            if (triangles == null) throw new ArgumentNullException(nameof(triangles));
            return new TriangleQuadtree2d(triangles, LooseQuadtree2d.FromSource(new BoundsOfTriangles { Items = triangles }, triangles.Length, parallelBuild));
        }
        public int Count { get { return tree.Count; } }
        public AxisAlignedBox2d Extent { get { return tree.Extent; } }
        public bool ContainsId(int id) { return tree.ContainsId(id); }
        public Triangle3d GetItem(int id)
        {
            if (!ContainsId(id)) throw new ArgumentOutOfRangeException(nameof(id));
            return items[id];
        }
        public int Insert(Triangle3d item)
        {
            AxisAlignedBox2d bounds = QuadtreeGeometry2d.Bounds(item);
            int count = tree.NextId;
            if (count == items.Length) Array.Resize(ref items, checked(count + Math.Max(4, count)));
            int id = tree.Insert(bounds);
            items[id] = item;
            return id;
        }
        public bool Remove(int id) { return tree.Remove(id); }
        public bool Remove(Triangle3d item)
        {
            var candidates = new List<int>();
            tree.QueryRectangle(QuadtreeGeometry2d.Bounds(item), candidates);
            int first = -1;
            foreach (int id in candidates)
                if (QuadtreeGeometry2d.Same(items[id], item) && (first < 0 || id < first)) first = id;
            return first >= 0 && tree.Remove(first);
        }
        public void QueryRectangle(AxisAlignedBox2d rectangle, List<int> results) { tree.QueryRectangle(rectangle, results); }
        public void QuerySegment(Vector2d a, Vector2d b, List<int> results) { tree.QuerySegment(a, b, results); }
        public bool Traverse<TVisitor>(ref TVisitor visitor) where TVisitor : struct, IQuadtreeVisitor2d
        {
            return tree.Traverse(ref visitor);
        }
        public int FindNearest(Vector2d point, double maxDistance = double.PositiveInfinity)
        {
            var metric = new DistanceMetric { Items = items, Point = point };
            return tree.FindNearest(point, ref metric, maxDistance);
        }
        public void FindNearestK(Vector2d point, int k, List<int> results, double maxDistance = double.PositiveInfinity)
        {
            var metric = new DistanceMetric { Items = items, Point = point };
            tree.FindNearestK(point, k, results, ref metric, maxDistance);
        }
        /// <summary>All exact hits, otherwise all absolute-distance tolerance hits. Degenerate triangles never yield heights.</summary>
        public void QueryHeights(Vector2d point, List<QuadtreeHeightHit2d> results,
            double tolerance = 0.01, bool stopAfterFirst = false)
        {
            QuadtreeGeometry2d.ValidateQuery(point, tolerance, results);
            results.Clear();
            var visitor = new HeightVisitor { Items = items, Tree = tree, Point = point, Results = results, Stop = stopAfterFirst };
            tree.Traverse(ref visitor);
            if (visitor.Found || tolerance == 0) return;
            if (stopAfterFirst) {
                double height;
                int nearest = NearestWithinTolerance(point, tolerance, out height);
                if (nearest >= 0) results.Add(new QuadtreeHeightHit2d { Id = nearest, Height = height });
                return;
            }
            visitor.Tolerance = tolerance;
            tree.Traverse(ref visitor);
        }
        /// <summary>
        /// Returns a height without a result-list allocation. Robust numeric fallbacks may allocate.
        /// Of several exact hits (overlapping triangles) the lowest ID gives the height, whatever the order of building and inserting;
        /// without an exact hit the nearest triangle within tolerance gives the height, the lowest ID on a tie.
        /// A height outside the finite double range throws ArithmeticException. Classification is exact;
        /// interpolated heights are rounded constructions.
        /// </summary>
        public bool TryGetHeight(Vector2d point, out double height, double tolerance = 0.01)
        {
            QuadtreeGeometry2d.Validate(point);
            QuadtreeGeometry2d.ValidateTolerance(tolerance);
            // (all exact hits are visited and the lowest ID kept: the first hit in the tree's order depends on the insertion history)
            var visitor = new HeightVisitor { Items = items, Tree = tree, Point = point, Stop = false, Lowest = true, BestId = -1 };
            tree.Traverse(ref visitor);
            if (visitor.Found) {
                // (the height of the winner only: a height computed for each lower ID on the way would make a throw depend on the order)
                height = QuadtreeGeometry2d.Height(items[visitor.BestId], point);
                if (!QuadtreeGeometry2d.Finite(height))
                    throw new ArithmeticException("The interpolated height is outside the finite double range.");
                return true;
            }
            height = 0;
            return tolerance > 0 && NearestWithinTolerance(point, tolerance, out height) >= 0;
        }
        int NearestWithinTolerance(Vector2d point, double tolerance, out double height)
        {
            var visitor = new NearestToleranceVisitor { Items = items, Tree = tree, Point = point, Tolerance = tolerance, Id = -1 };
            tree.Traverse(ref visitor);
            height = 0;
            if (visitor.Id < 0) return -1;
            height = QuadtreeGeometry2d.BoundaryHeight(items[visitor.Id], point);
            if (!QuadtreeGeometry2d.Finite(height))
                throw new ArithmeticException("The interpolated height is outside the finite double range.");
            return visitor.Id;
        }
        struct DistanceMetric : IQuadtreeDistance2d, IQuadtreeOverflowDistance2d
        {
            internal Triangle3d[] Items;
            internal Vector2d Point;
            public double Distance(int id) { return QuadtreeGeometry2d.TriangleDistance(Items[id], Point); }
            public int CompareOverflow(int a, int b)
            {
                return QuadtreeExactQuery2d.TriangleSquared(Point, Items[a]).CompareTo(
                    QuadtreeExactQuery2d.TriangleSquared(Point, Items[b]));
            }
        }
        struct NearestToleranceVisitor : IQuadtreeVisitor2d
        {
            internal Triangle3d[] Items;
            internal LooseQuadtree2d Tree;
            internal Vector2d Point;
            internal double Tolerance, Distance;
            internal int Id;
            public bool TestRegion(AxisAlignedBox2d region) { return QuadtreeGeometry2d.NearRegion(region, Point, Tolerance); }
            public bool Visit(int id)
            {
                if (!Tree.ItemNear(id, Point, Tolerance)) return false;
                ref Triangle3d triangle = ref Items[id];
                double distance;
                if (!QuadtreeGeometry2d.WithinTriangle(triangle, Point, Tolerance, out distance) ||
                    ExactPredicates.Orient2d(QuadtreeGeometry2d.XY(triangle.V0), QuadtreeGeometry2d.XY(triangle.V1), QuadtreeGeometry2d.XY(triangle.V2)) == 0) return false;
                if (Id < 0 || distance < Distance || (distance == Distance && id < Id)) {
                    Id = id;
                    Distance = distance;
                }
                return false;
            }
        }
        struct HeightVisitor : IQuadtreeVisitor2d
        {
            internal Triangle3d[] Items;
            internal LooseQuadtree2d Tree;
            internal Vector2d Point;
            internal double Tolerance, Height;
            internal List<QuadtreeHeightHit2d> Results;
            internal bool Stop, Found;
            /// <summary> exact hits only (Tolerance 0): keep the lowest ID in BestId, without a height, instead of each hit or the first </summary>
            internal bool Lowest;
            internal int BestId;
            public bool TestRegion(AxisAlignedBox2d region) { return QuadtreeGeometry2d.NearRegion(region, Point, Tolerance); }
            public bool Visit(int id)
            {
                if (!Tree.ItemNear(id, Point, Tolerance)) return false;
                ref Triangle3d triangle = ref Items[id];
                if (Tolerance == 0) {
                    if (!QuadtreeGeometry2d.Contains(triangle, Point)) return false;
                } else {
                    double distance;
                    if (!QuadtreeGeometry2d.WithinTriangle(triangle, Point, Tolerance, out distance) ||
                        ExactPredicates.Orient2d(QuadtreeGeometry2d.XY(triangle.V0), QuadtreeGeometry2d.XY(triangle.V1), QuadtreeGeometry2d.XY(triangle.V2)) == 0) return false;
                }
                if (Lowest) {
                    if (!Found || id < BestId) BestId = id;
                    Found = true;
                    return false;
                }
                Height = Tolerance == 0 ? QuadtreeGeometry2d.Height(triangle, Point) : QuadtreeGeometry2d.BoundaryHeight(triangle, Point);
                if (!QuadtreeGeometry2d.Finite(Height))
                    throw new ArithmeticException("The interpolated height is outside the finite double range.");
                Found = true;
                if (Results != null) Results.Add(new QuadtreeHeightHit2d { Id = id, Height = Height });
                return Stop;
            }
        }
    }
}
