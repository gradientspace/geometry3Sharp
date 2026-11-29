using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Invariance of the distance classes of distance/ over Similarity.All() (3D) and All2D() (2D) (scale and position
    /// matrix, docs/qa/scale-position-matrix.md, area 4): the distance, mapped back by the scale, and the closest
    /// points, mapped back by the inverse similarity, equal those of the identity frame; for the 2^k frames bit for bit.
    /// The inputs have a unique closest pair, away from the parallel and touching cases (those depend on the dimensionless
    /// determinant tests only). DistPoint3Circle3 / DistPoint2Circle2 for a point on a small circle: #1823.
    /// </summary>
    public class DistanceFramesTests
    {
        static Vector3d P(double x, double y, double z) => new Vector3d(x, y, z);

        // distance (in input units) and closest points (in the input frame) of one distance query in the frame s
        delegate (double dist, Vector3d[] points) Query3(Similarity s);

        static Func<Similarity, Func<Vector3d, Vector3d>> At = s => p => s.Apply(p);

        static IEnumerable<(string name, Query3 q)> Cases3()
        {
            yield return ("Line3Ray3", s => {
                var r = new DistLine3Ray3(new Ray3d(s.Apply(P(0.2, 0.1, 1)), s.ApplyDirection(P(1, 0.3, 0.2).Normalized)), new Line3d(s.Apply(P(0, 0, 0)), s.ApplyDirection(P(0.1, 1, 0.4).Normalized))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse(r.LineClosest), s.Inverse(r.RayClosest) });
            });
            yield return ("Line3Segment3", s => {
                var r = new DistLine3Segment3(new Line3d(s.Apply(P(0, 0, 0)), s.ApplyDirection(P(0.1, 1, 0.4).Normalized)), new Segment3d(s.Apply(P(-0.5, 0.2, 1)), s.Apply(P(1.1, 0.4, 1.3)))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse(r.LineClosest), s.Inverse(r.SegmentClosest) });
            });
            yield return ("Ray3Segment3", s => {
                var r = new DistRay3Segment3(new Ray3d(s.Apply(P(0.2, 0.1, 1)), s.ApplyDirection(P(1, 0.3, 0.2).Normalized)), new Segment3d(s.Apply(P(0.5, -0.5, 0)), s.Apply(P(0.7, 1.1, 0.3)))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse(r.RayClosest), s.Inverse(r.SegmentClosest) });
            });
            yield return ("Ray3Ray3", s => {
                var r = new DistRay3Ray3(new Ray3d(s.Apply(P(0.2, 0.1, 1)), s.ApplyDirection(P(1, 0.3, 0.2).Normalized)), new Ray3d(s.Apply(P(0.5, -0.5, 0)), s.ApplyDirection(P(0.1, 1, 0.4).Normalized))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse(r.Ray1Closest), s.Inverse(r.Ray2Closest) });
            });
            yield return ("Segment3Triangle3", s => {
                var r = new DistSegment3Triangle3(new Segment3d(s.Apply(P(0.3, 0.3, 1.2)), s.Apply(P(0.6, 0.5, 2.0))),
                    new Triangle3d(s.Apply(P(0, 0, 0)), s.Apply(P(1, 0, 0.1)), s.Apply(P(0, 1, 0.2)))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse(r.SegmentClosest), s.Inverse(r.TriangleClosest) });
            });
            yield return ("Line3Triangle3", s => {
                var r = new DistLine3Triangle3(new Line3d(s.Apply(P(2, 2, 1)), s.ApplyDirection(P(0.1, 0.2, 1).Normalized)),
                    new Triangle3d(s.Apply(P(0, 0, 0)), s.Apply(P(1, 0, 0.1)), s.Apply(P(0, 1, 0.2)))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse(r.LineClosest), s.Inverse(r.TriangleClosest) });
            });
            yield return ("Point3Circle3", s => {
                Vector3d u = s.ApplyDirection(P(1, 0, 0)), v = s.ApplyDirection(P(0, 1, 0)), n = s.ApplyDirection(P(0, 0, 1));
                var r = new DistPoint3Circle3(s.Apply(P(1.7, 0.6, 0.9)), new Circle3d(s.Apply(P(0.1, 0.2, 0.3)), 1.5 * s.Scale, u, v, n)).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse(r.CircleClosest) });
            });
            yield return ("Point3Cylinder3", s => {
                var r = new DistPoint3Cylinder3(s.Apply(P(2.1, 0.7, 0.4)), new Cylinder3d(s.Apply(P(0.1, 0.2, 0.3)), s.ApplyDirection(P(0.2, 0.1, 1).Normalized), 0.8 * s.Scale, 2 * s.Scale)).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse(r.CylinderClosest) });
            });
        }

        public static IEnumerable<object[]> Names3() => Similarity.All().SelectMany(s => Cases3().Select(c => new object[] { c.name, s.Name }));

        [Theory]
        [MemberData(nameof(Names3))]
        public void Distance3_AllSimilarities_SameDistanceAndClosestPoints(string query, string frame)
        {
            Similarity s = Similarity.ByName(frame);
            Query3 q = Cases3().First(c => c.name == query).q;
            var reference = q(Similarity.Identity);
            var result = q(s);
            Assert.True(reference.dist > 0.01, "the fixture is not a touching case");
            Assert.True(MathUtil.IsFinite(result.dist), s.Name);
            if (s.IsExact) {
                Assert.Equal(reference.dist, result.dist);
                Assert.Equal(reference.points, result.points);
            } else {
                Assert.True(Math.Abs(reference.dist - result.dist) <= 16 * s.Resolution(4), $"{query} {s.Name}: {result.dist} vs {reference.dist}");
                for (int i = 0; i < reference.points.Length; ++i)
                    Assert.True(reference.points[i].Distance(result.points[i]) <= 16 * s.Resolution(4), $"{query} {s.Name}: closest point {i} {result.points[i]} vs {reference.points[i]}");
            }
        }

        // ---- 2D ----------------------------------------------------------------------------------------------------------

        delegate (double dist, Vector2d[] points) Query2(Similarity s);

        static Vector2d Dir(Similarity s, Vector2d d) { Vector3d r = s.ApplyDirection(new Vector3d(d.x, d.y, 0)); return new Vector2d(r.x, r.y); }

        static IEnumerable<(string name, Query2 q)> Cases2()
        {
            yield return ("Line2Line2", s => {
                var r = new DistLine2Line2(new Line2d(s.Apply2d(new Vector2d(0, 0)), Dir(s, new Vector2d(1, 0.2).Normalized)), new Line2d(s.Apply2d(new Vector2d(0.5, 1)), Dir(s, new Vector2d(0.3, 1).Normalized))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse2d(r.Line1Closest), s.Inverse2d(r.Line2Closest) });
            });
            yield return ("Line2Segment2", s => {
                var r = new DistLine2Segment2(new Line2d(s.Apply2d(new Vector2d(0, 0)), Dir(s, new Vector2d(1, 0.2).Normalized)), new Segment2d(s.Apply2d(new Vector2d(0.5, 1)), s.Apply2d(new Vector2d(1.5, 1.4)))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse2d(r.LineClosest), s.Inverse2d(r.SegmentClosest) });
            });
            yield return ("Segment2Segment2", s => {
                var r = new DistSegment2Segment2(new Segment2d(s.Apply2d(new Vector2d(0, 0)), s.Apply2d(new Vector2d(1, 0.2))), new Segment2d(s.Apply2d(new Vector2d(1.5, 1)), s.Apply2d(new Vector2d(2.5, 1.6)))).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse2d(r.Segment1Closest), s.Inverse2d(r.Segment2Closest) });
            });
            yield return ("Point2Circle2", s => {
                var r = new DistPoint2Circle2(s.Apply2d(new Vector2d(1.7, 0.6)), new Circle2d(s.Apply2d(new Vector2d(0.1, 0.2)), 1.5 * s.Scale)).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse2d(r.CircleClosest) });
            });
            yield return ("Point2Box2", s => {
                Vector2d x = Dir(s, new Vector2d(1, 0)), y = Dir(s, new Vector2d(0, 1));
                var r = new DistPoint2Box2(s.Apply2d(new Vector2d(2.1, 0.7)), new Box2d(s.Apply2d(new Vector2d(0.1, 0.2)), x, y, new Vector2d(0.8, 0.5) * s.Scale)).Compute();
                return (Math.Sqrt(r.DistanceSquared) / s.Scale, new[] { s.Inverse2d(r.BoxClosest) });
            });
        }

        public static IEnumerable<object[]> Names2() => Similarity.All2D().SelectMany(s => Cases2().Select(c => new object[] { c.name, s.Name }));

        [Theory]
        [MemberData(nameof(Names2))]
        public void Distance2_AllSimilarities2D_SameDistanceAndClosestPoints(string query, string frame)
        {
            Similarity s = Similarity.ByName(frame);
            Query2 q = Cases2().First(c => c.name == query).q;
            var reference = q(Similarity.Identity);
            var result = q(s);
            Assert.True(reference.dist > 0.01 || query == "Line2Line2", "the fixture is not a touching case");
            if (s.IsExact) {
                Assert.Equal(reference.dist, result.dist);
                Assert.Equal(reference.points, result.points);
            } else {
                Assert.True(Math.Abs(reference.dist - result.dist) <= 16 * s.Resolution(4), $"{query} {s.Name}: {result.dist} vs {reference.dist}");
                for (int i = 0; i < reference.points.Length; ++i)
                    Assert.True(reference.points[i].Distance(result.points[i]) <= 16 * s.Resolution(4), $"{query} {s.Name}: closest point {i} {result.points[i]} vs {reference.points[i]}");
            }
        }
    }
}
