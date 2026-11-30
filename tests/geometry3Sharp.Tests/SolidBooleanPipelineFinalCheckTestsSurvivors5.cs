using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Fifth part of the value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-4 in SolidBooleanPipeline: the overlap test of two
    /// oriented boxes (ObbIntersects) against an independent separating-axis reference, the global scale exponent and the box of the batch predictor
    /// (TryGlobalScaleExp, IsFiniteBox), the mean degree and the Morton order against the exact overlap of rotated boxes, the advice of the inside-out refusal,
    /// the tolerance of the invented-surface check and its measure, the verdict of the rounding volume, and the component solids of a mesh (ComponentSolids,
    /// RemoveThinSolids) with the exact winding and crossings of a shell (ShellIndex.ExactWinding, CrossingsAlong) and its box touch (Touch, BoxHolds). Procedural inputs only; the name contains
    /// "SolidBooleanPipelineFinalCheckTests" so that the test-case-filter of the solid-pipeline shards selects it.
    /// </summary>
    public class SolidBooleanPipelineFinalCheckTestsSurvivors5
    {
        const BindingFlags NS = BindingFlags.NonPublic | BindingFlags.Static;

        // a private member that the test reaches by reflection: a rename fails here, by name, not with a NullReferenceException
        static T Found<T>(T member, string name) where T : class
        {
            Assert.True(member != null, "the private member " + name + " of SolidBooleanPipeline is gone or renamed: update this test");
            return member;
        }

        static Vector3d P(double x, double y, double z) => new Vector3d(x, y, z);

        // ---- the separating-axis reference: the largest signed gap over the 15 axes (positive: some axis separates the boxes) ----

        static Vector3d[] AxesOf(Box3d b) => new[] { b.AxisX, b.AxisY, b.AxisZ };
        static double[] ExtentsOf(Box3d b) => new[] { b.Extent.x, b.Extent.y, b.Extent.z };

        // the 15 unit axes: the 3 + 3 face normals, then the 9 cross products (null for a pair of nearly parallel axes)
        static Vector3d?[] UnitAxes(Box3d a, Box3d b, double minCross = 1e-3)
        {
            Vector3d[] aa = AxesOf(a), ba = AxesOf(b);
            var axes = new Vector3d?[15];
            for (int i = 0; i < 3; ++i) { axes[i] = aa[i]; axes[3 + i] = ba[i]; }
            for (int i = 0; i < 3; ++i)
                for (int j = 0; j < 3; ++j) {
                    Vector3d c = aa[i].Cross(ba[j]);
                    axes[6 + 3 * i + j] = c.Length > minCross ? c / c.Length : (Vector3d?)null;
                }
            return axes;
        }

        static double GapOn(Box3d a, Box3d b, Vector3d l)
        {
            Vector3d[] aa = AxesOf(a), ba = AxesOf(b);
            double[] ea = ExtentsOf(a), eb = ExtentsOf(b);
            double r = 0;
            for (int i = 0; i < 3; ++i) r += ea[i] * Math.Abs(aa[i].Dot(l)) + eb[i] * Math.Abs(ba[i].Dot(l));
            return Math.Abs((b.Center - a.Center).Dot(l)) - r;
        }

        static double[] Gaps(Box3d a, Box3d b, double minCross = 1e-3)
        {
            Vector3d?[] axes = UnitAxes(a, b, minCross);
            var g = new double[15];
            for (int k = 0; k < 15; ++k)
                g[k] = axes[k].HasValue ? GapOn(a, b, axes[k].Value) : double.NegativeInfinity;
            return g;
        }

        static Quaterniond RandRot(Random rng)
        {
            double u1 = rng.NextDouble(), u2 = rng.NextDouble() * 2.0 * Math.PI, u3 = rng.NextDouble() * 2.0 * Math.PI;
            double s1 = Math.Sqrt(1.0 - u1), s2 = Math.Sqrt(u1);
            var q = new Quaterniond(s1 * Math.Sin(u2), s1 * Math.Cos(u2), s2 * Math.Sin(u3), s2 * Math.Cos(u3));
            q.Normalize();
            return q;
        }

        static Box3d RandBox(Random rng, Vector3d center, double minExtent, double maxExtent)
        {
            Quaterniond q = RandRot(rng);
            Vector3d ext = P(minExtent + (maxExtent - minExtent) * rng.NextDouble(), minExtent + (maxExtent - minExtent) * rng.NextDouble(),
                minExtent + (maxExtent - minExtent) * rng.NextDouble());
            return new Box3d(center, q * Vector3d.AxisX, q * Vector3d.AxisY, q * Vector3d.AxisZ, ext);
        }

        static bool Obb(Box3d a, Box3d b) => SolidBooleanPipeline.ObbIntersects(ref a, ref b);

        [Fact]
        public void ObbIntersects_AgreesWithTheSeparatingAxisReference_OnRandomPairs()
        {
            var rng = new Random(20261130);
            int decided = 0, hit = 0;
            for (int n = 0; n < 6000; ++n) {
                Box3d a = RandBox(rng, Vector3d.Zero, 0.2, 1.5);
                Box3d b = RandBox(rng, P(4 * rng.NextDouble() - 2, 4 * rng.NextDouble() - 2, 4 * rng.NextDouble() - 2), 0.2, 1.5);
                double max = Gaps(a, b).Max();
                if (Math.Abs(max) < 1e-6)
                    continue;
                ++decided;
                bool expected = max < 0;
                if (expected) ++hit;
                Assert.Equal(expected, Obb(a, b));
                Assert.Equal(expected, Obb(b, a));
            }
            Assert.True(decided > 5000 && hit > 500 && decided - hit > 500, "decided " + decided + ", overlapping " + hit);
        }

        // One axis alone separates (or only touches) the boxes: b is shifted along the axis until its gap on that axis is the wanted value while
        // every other axis keeps a clear overlap. Each of the 15 axes is covered, with a gap on both sides of the verdict and a touch
        [Fact]
        public void ObbIntersects_EachOfThe15Axes_AloneDecidesThePair()
        {
            var rng = new Random(77031);
            for (int axis = 0; axis < 15; ++axis) {
                int found = 0, trials = 0;
                while (found < 12 && trials++ < 400000) {
                    Box3d a = RandBox(rng, Vector3d.Zero, 0.1, 2.0);
                    Box3d b = RandBox(rng, P(3 * rng.NextDouble() - 1.5, 3 * rng.NextDouble() - 1.5, 3 * rng.NextDouble() - 1.5), 0.1, 2.0);
                    Vector3d?[] axes = UnitAxes(a, b, 0.3);
                    if (!axes[axis].HasValue)
                        continue;
                    Vector3d l = axes[axis].Value;
                    double sign = (b.Center - a.Center).Dot(l) >= 0 ? 1 : -1;
                    double[] g = Gaps(a, b);
                    bool ok = true;
                    var shifted = new Box3d[3];
                    double[] wanted = { 0.03, -0.03, 0.0 };
                    for (int w = 0; w < 3 && ok; ++w) {
                        Box3d s = b;
                        s.Center = b.Center + sign * (wanted[w] - g[axis]) * l;
                        double[] g2 = Gaps(a, s);
                        if (Math.Abs(g2[axis] - wanted[w]) > 1e-9)
                            ok = false;
                        for (int k = 0; k < 15 && ok; ++k)
                            if (k != axis && g2[k] > -0.02)
                                ok = false;
                        shifted[w] = s;
                    }
                    if (!ok)
                        continue;
                    found++;
                    Assert.False(Obb(a, shifted[0]), "axis " + axis + " separates by 0.03");
                    Assert.True(Obb(a, shifted[1]), "axis " + axis + " overlaps by 0.03");
                    // (a pair that only touches is reported as overlapping: the test is conservative by its slack)
                    Assert.True(Obb(a, shifted[2]), "axis " + axis + " touches");
                    Assert.False(Obb(shifted[0], a), "axis " + axis + " separates by 0.03, swapped");
                }
                Assert.True(found >= 12, "axis " + axis + ": " + found + " isolated pairs");
            }
        }

        // A box without extent that lies exactly on the boundary of the other is a touch, and a touch is reported as overlapping (the strict
        // comparisons), line by line of the 15 axes: the extents are zero but for those that a line reads
        [Fact]
        public void ObbIntersects_ATouchOfDegenerateBoxes_Overlaps_ForEachAxis()
        {
            Func<Vector3d, Vector3d, Box3d> make = (c, e) => new Box3d(c, Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ, e);
            for (int i = 0; i < 3; ++i) {
                Vector3d ea = P(1, 1, 1); ea[i] = 0;
                Assert.True(Obb(make(Vector3d.Zero, ea), make(Vector3d.Zero, Vector3d.Zero)), "A axis " + i);
                Vector3d eb = P(1, 1, 1); eb[i] = 0;
                Assert.True(Obb(make(Vector3d.Zero, Vector3d.Zero), make(Vector3d.Zero, eb)), "B axis " + i);
            }
            for (int i = 0; i < 3; ++i)
                for (int j = 0; j < 3; ++j) {
                    Vector3d ea = Vector3d.Zero; ea[i] = 1;
                    Vector3d eb = Vector3d.Zero; eb[j] = 1;
                    Assert.True(Obb(make(Vector3d.Zero, ea), make(Vector3d.Zero, eb)), "cross " + i + "," + j);
                }
            Assert.True(Obb(make(Vector3d.Zero, P(1, 2, 3)), make(P(1, 0, 0), Vector3d.Zero)));
            Assert.True(Obb(make(Vector3d.Zero, P(1, 2, 3)), make(P(0, -2, 0), Vector3d.Zero)));
            Assert.True(Obb(make(Vector3d.Zero, P(1, 2, 3)), make(P(0, 0, 3), Vector3d.Zero)));
            Assert.False(Obb(make(Vector3d.Zero, P(1, 2, 3)), make(P(0, 0, 3.001), Vector3d.Zero)));
        }

        // ---- the batch predictor: scale exponent, finite box, mean degree, Morton order ----

        static DMesh3 RotBoxMesh(Box3d b)
        {
            DMesh3 m = RoundingThinVolumeTests.Box(-b.Extent, b.Extent);
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                m.SetVertex(v, b.Center + p.x * b.AxisX + p.y * b.AxisY + p.z * b.AxisZ);
            }
            return m;
        }

        static DMesh3 Moved(DMesh3 m, Vector3d shift, double scale)
        {
            var c = new DMesh3(m);
            foreach (int v in c.VertexIndices()) {
                Vector3d p = c.GetVertex(v);
                c.SetVertex(v, new Vector3d(p.x * scale + shift.x, p.y * scale + shift.y, p.z * scale + shift.z));
            }
            return c;
        }

        static Vector3d Cycle(Vector3d v, int by) => by == 0 ? v : by == 1 ? P(v.y, v.z, v.x) : P(v.z, v.x, v.y);

        // boxes whose three extents differ by at least 30 % (so that the principal axes of their corners are their own axes)
        static List<Box3d> DistinctBoxes(Random rng, int n, double spread)
        {
            var list = new List<Box3d>();
            while (list.Count < n) {
                double s = 0.5 + 0.5 * rng.NextDouble();
                double[] e = { 0.45 * s * (0.9 + 0.2 * rng.NextDouble()), 0.9 * s * (0.9 + 0.2 * rng.NextDouble()), 1.5 * s * (0.9 + 0.2 * rng.NextDouble()) };
                for (int i = 2; i > 0; --i) { int j = rng.Next(i + 1); double t = e[i]; e[i] = e[j]; e[j] = t; }
                Quaterniond q = RandRot(rng);
                list.Add(new Box3d(P(spread * rng.NextDouble(), spread * rng.NextDouble(), spread * rng.NextDouble()),
                    q * Vector3d.AxisX, q * Vector3d.AxisY, q * Vector3d.AxisZ, P(e[0], e[1], e[2])));
            }
            return list;
        }

        // the mean overlap degree of the boxes themselves: 2 * (the pairs that overlap) / n; null if a pair is too close to touching to be decided
        static double? ReferenceDegree(List<Box3d> boxes)
        {
            int pairs = 0;
            for (int i = 0; i < boxes.Count; ++i)
                for (int j = i + 1; j < boxes.Count; ++j) {
                    double max = Gaps(boxes[i], boxes[j]).Max();
                    if (Math.Abs(max) < 2e-3)
                        return null;
                    if (max < 0)
                        ++pairs;
                }
            return 2.0 * pairs / boxes.Count;
        }

        [Fact]
        public void MeanDegree_OfRotatedBoxes_IsTheNumberOfOverlappingPairs_AlsoMovedAndScaled()
        {
            var rng = new Random(4711);
            int used = 0;
            for (int round = 0; round < 60 && used < 8; ++round) {
                List<Box3d> boxes = DistinctBoxes(rng, 14, 4.0);
                double? expected = ReferenceDegree(boxes);
                if (!expected.HasValue || expected.Value == 0)
                    continue;
                ++used;
                List<DMesh3> meshes = boxes.Select(RotBoxMesh).ToList();
                Assert.Equal(expected.Value, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(meshes), 12);
                // the sweep axis is the widest axis of the set: the same set turned so that it is x, y or z, moved far from the origin and scaled by 2^k
                for (int by = 1; by < 3; ++by) {
                    var turned = meshes.Select(m => Moved(m, Vector3d.Zero, 1.0)).ToList();
                    foreach (DMesh3 m in turned)
                        foreach (int v in m.VertexIndices())
                            m.SetVertex(v, Cycle(m.GetVertex(v), by));
                    Assert.Equal(expected.Value, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(turned), 12);
                }
                var far = meshes.Select(m => Moved(m, P(5.5e6, -3.8e6, 420), 1.0)).ToList();
                Assert.Equal(expected.Value, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(far), 12);
                var big = meshes.Select(m => Moved(m, Vector3d.Zero, Math.Pow(2, 60))).ToList();
                Assert.Equal(expected.Value, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(big), 12);
                var small = meshes.Select(m => Moved(m, Vector3d.Zero, Math.Pow(2, -60))).ToList();
                Assert.Equal(expected.Value, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(small), 12);
            }
            Assert.True(used >= 8, "usable sets: " + used);
        }

        // boxes that overlap by a sliver count, boxes that are a sliver apart do not (their boxes, spheres and AABBs are all close to the limit)
        [Fact]
        public void MeanDegree_BoxesThatOverlapByASliver_Count_AndBoxesASliverApartDoNot()
        {
            const double d = 0.0625;
            var cube = RoundingThinVolumeTests.Box(Vector3d.Zero, P(1, 1, 1));
            Func<double, DMesh3> nextX = off => RoundingThinVolumeTests.Box(P(1 - off, 0, 0), P(2 - off, 1, 1));
            Func<double, DMesh3> nextY = off => RoundingThinVolumeTests.Box(P(0, 1 - off, 0), P(1, 2 - off, 1));
            Func<double, DMesh3> nextZ = off => RoundingThinVolumeTests.Box(P(0, 0, 1 - off), P(1, 1, 2 - off));
            foreach (Func<double, DMesh3> next in new[] { nextX, nextY, nextZ }) {
                Assert.Equal(1.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { cube, next(d) }), 12);
                Assert.Equal(1.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { next(d), cube }), 12);
                Assert.Equal(0.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { cube, next(-d) }), 12);
            }
            // three in a row: the middle one overlaps both, the outer two do not meet
            Assert.Equal(4.0 / 3, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { cube, nextX(d), RoundingThinVolumeTests.Box(P(2 - 2 * d, 0, 0), P(3 - 2 * d, 1, 1)) }), 12);
        }

        // two tiny meshes (1e-170) next to each other in a set whose scale is set by a far unit cube: they are found overlapping, and a separated
        // third one is not (their sizes and distances are far below the normal range of the squared values)
        [Fact]
        public void MeanDegree_OfTinyBoxes_StaysCorrectNextToAFarUnitCube()
        {
            double t = 1e-170;
            var far = RoundingThinVolumeTests.Box(P(1000, 1000, 1000), P(1001, 1001, 1001));
            var a = RoundingThinVolumeTests.Box(Vector3d.Zero, P(t, t, t));
            var b = RoundingThinVolumeTests.Box(P(0.5 * t, 0, 0), P(1.5 * t, t, t));
            Assert.Equal(2.0 / 3, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { a, b, far }), 12);
            var c = RoundingThinVolumeTests.Box(P(3 * t, 0, 0), P(4 * t, t, t));
            Assert.Equal(0.5, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { a, b, far, c }), 12);
        }

        // Two tiny cubes offset along their diagonal, normalized size about 2.6e-162: the sum of their radii (4.5e-162) is where its square, and the
        // squared length of the distance of the centers (0.9 to 0.99 of the sum, a sum of three squares that are each rounded), are a few steps of
        // the subnormal range. They overlap by 1 to 10 % of their edge in every axis and must be found; the same cubes apart must not
        [Fact]
        public void MeanDegree_OfTinyCubesOverlappingDiagonally_AtTheEdgeOfTheDoubleRange_IsNotLostToUnderflow()
        {
            var far = RoundingThinVolumeTests.Box(P(1000, 1000, 1000), P(1001, 1001, 1001));
            for (int step = 0; step < 100; ++step) {
                double s = 2.2e-159 + 0.01e-159 * step;
                Func<double, DMesh3> cube = o => RoundingThinVolumeTests.Box(P(o, o, o), P(o + s, o + s, o + s));
                for (int k = 1; k <= 10; ++k) {
                    double overlap = 0.01 * k;
                    DMesh3 a = cube(0), b = cube((1 - overlap) * s);
                    Assert.Equal(2.0 / 3, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { a, b, far }), 12);
                    Assert.Equal(0.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { a, cube((1 + overlap) * s), far }), 12);
                }
            }
        }

        // ---- asymmetric meshes: the center of the box of a mesh is not the center of its AABB ----

        static DMesh3 RandomTetrahedron(Random rng, Vector3d center)
        {
            var m = new DMesh3();
            Vector3d[] v = new Vector3d[4];
            for (int i = 0; i < 4; ++i)
                v[i] = center + P(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5) * 1.6;
            int[] id = v.Select(m.AppendVertex).ToArray();
            // outward orientation of the four faces
            Vector3d mid = (v[0] + v[1] + v[2] + v[3]) / 4;
            int[][] faces = { new[] { 0, 1, 2 }, new[] { 0, 3, 1 }, new[] { 0, 2, 3 }, new[] { 1, 3, 2 } };
            foreach (int[] f in faces) {
                Vector3d n = (v[f[1]] - v[f[0]]).Cross(v[f[2]] - v[f[0]]);
                if (n.Dot(mid - v[f[0]]) > 0) m.AppendTriangle(id[f[0]], id[f[2]], id[f[1]]);
                else m.AppendTriangle(id[f[0]], id[f[1]], id[f[2]]);
            }
            return m;
        }

        // the verdict of the three filters (AABB, sphere, box of ContOrientedBox3 on the raw vertices) for every pair; null if one is within a margin of its limit
        static double? ReferenceDegreeOfMeshes(List<DMesh3> meshes, out double largestCenterShift)
        {
            int n = meshes.Count;
            var boxes = new Box3d[n];
            var radius = new double[n];
            var aabb = new AxisAlignedBox3d[n];
            largestCenterShift = 0;
            for (int i = 0; i < n; ++i) {
                Vector3d[] verts = meshes[i].VertexIndices().Select(meshes[i].GetVertex).ToArray();
                var fit = new ContOrientedBox3(verts);
                Assert.True(fit.ResultValid);
                boxes[i] = fit.Box;
                radius[i] = verts.Max(v => v.Distance(fit.Box.Center));
                aabb[i] = meshes[i].GetBounds();
                largestCenterShift = Math.Max(largestCenterShift, fit.Box.Center.Distance(aabb[i].Center));
            }
            int pairs = 0;
            for (int i = 0; i < n; ++i)
                for (int j = i + 1; j < n; ++j) {
                    double overlapMin = double.MaxValue;
                    for (int k = 0; k < 3; ++k)
                        overlapMin = Math.Min(overlapMin, Math.Min(aabb[i].Max[k], aabb[j].Max[k]) - Math.Max(aabb[i].Min[k], aabb[j].Min[k]));
                    double sphere = boxes[i].Center.Distance(boxes[j].Center) - (radius[i] + radius[j]);
                    double gap = Gaps(boxes[i], boxes[j]).Max();
                    if (Math.Abs(overlapMin) < 2e-3 || Math.Abs(sphere) < 2e-3 || Math.Abs(gap) < 2e-3)
                        return null;
                    if (overlapMin > 0 && sphere < 0 && gap < 0)
                        ++pairs;
                }
            return 2.0 * pairs / n;
        }

        [Fact]
        public void MeanDegree_OfTetrahedra_UsesTheCenterOfTheirBoxes_NotOnlyTheCenterOfTheirAabbs()
        {
            var rng = new Random(551);
            int used = 0;
            for (int round = 0; round < 200 && used < 6; ++round) {
                var meshes = new List<DMesh3>();
                for (int i = 0; i < 16; ++i)
                    meshes.Add(RandomTetrahedron(rng, P(3 * rng.NextDouble(), 3 * rng.NextDouble(), 3 * rng.NextDouble())));
                double shift;
                double? expected = ReferenceDegreeOfMeshes(meshes, out shift);
                if (!expected.HasValue || expected.Value == 0 || shift < 0.05)
                    continue;
                ++used;
                Assert.Equal(expected.Value, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(meshes), 12);
                var moved = meshes.Select(m => Moved(m, P(40, -25, 70), 1.0)).ToList();
                Assert.Equal(expected.Value, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(moved), 12);
            }
            Assert.True(used >= 6, "usable sets: " + used);
        }

        // ---- TryGlobalScaleExp, IsFiniteBox ----

        static bool ScaleExp(IReadOnlyList<DMesh3> meshes, out int e)
        {
            object[] args = { meshes, 0 };
            bool ok = (bool)Found(typeof(SolidBooleanPipeline).GetMethod("TryGlobalScaleExp", NS), "TryGlobalScaleExp").Invoke(null, args);
            e = (int)args[1];
            return ok;
        }

        static DMesh3 Tri(Vector3d a, Vector3d b, Vector3d c)
        {
            var m = new DMesh3();
            m.AppendTriangle(m.AppendVertex(a), m.AppendVertex(b), m.AppendVertex(c));
            return m;
        }

        [Fact]
        public void TryGlobalScaleExp_IsTheExponentOfTheLargestCoordinate_OfAnyVertexAndAxis()
        {
            // the largest coordinate (here 100, exponent 7: 64 <= 100 < 128) at each of the three corners of the triangle and on each axis, negative or not
            for (int corner = 0; corner < 3; ++corner)
                for (int axis = 0; axis < 3; ++axis)
                    foreach (double sign in new[] { 1.0, -1.0 }) {
                        var v = new[] { P(1, 2, 3), P(-3, 2, 1), P(2, -1, 3) };
                        Vector3d big = P(5, 6, 7); big[axis] = sign * 100;
                        v[corner] = big;
                        int e;
                        Assert.True(ScaleExp(new[] { Tri(v[0], v[1], v[2]) }, out e));
                        Assert.Equal(7, e);
                    }
            // over the meshes: the largest of all, an empty and a null mesh are skipped, a mesh later in the list may hold it
            int e2;
            Assert.True(ScaleExp(new DMesh3[] { Tri(P(1, 1, 1), P(2, 1, 1), P(1, 2, 1)), null, new DMesh3(), Tri(P(0, 0, -1000), P(1, 0, 0), P(0, 1, 0)) }, out e2));
            Assert.Equal(10, e2);
            Assert.True(ScaleExp(new DMesh3[] { Tri(P(0, 0, -1000), P(1, 0, 0), P(0, 1, 0)), Tri(P(1, 1, 1), P(2, 1, 1), P(1, 2, 1)) }, out e2));
            Assert.Equal(10, e2);
            // a power of two is the next exponent up, a coordinate below 1 gives a negative one
            Assert.True(ScaleExp(new[] { Tri(P(128, 0, 0), P(1, 0, 0), P(0, 1, 0)) }, out e2));
            Assert.Equal(8, e2);
            Assert.True(ScaleExp(new[] { Tri(P(0.25, 0, 0), P(0, 0.125, 0), P(0, 0, 0.0625)) }, out e2));
            Assert.Equal(-1, e2);
        }

        [Fact]
        public void TryGlobalScaleExp_Refuses_ANonFiniteCoordinate_AndMeshesWithoutExtent()
        {
            int e;
            // (a vertex that no triangle uses does not count)
            DMesh3 unused = Tri(P(1, 2, 3), P(2, 2, 3), P(1, 3, 3));
            unused.AppendVertex(P(double.NaN, 0, 0));
            Assert.True(ScaleExp(new[] { unused }, out e));
            Assert.Equal(2, e);
            foreach (int corner in new[] { 0, 1, 2 })
                foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                    for (int axis = 0; axis < 3; ++axis) {
                        var v = new[] { P(1, 2, 3), P(2, 2, 3), P(1, 3, 3) };
                        Vector3d p = v[corner]; p[axis] = bad; v[corner] = p;
                        Assert.False(ScaleExp(new[] { Tri(v[0], v[1], v[2]) }, out e), "corner " + corner + " axis " + axis + " " + bad);
                    }
            Assert.False(ScaleExp(new[] { Tri(Vector3d.Zero, Vector3d.Zero, Vector3d.Zero) }, out e));
            Assert.False(ScaleExp(new DMesh3[] { null, new DMesh3() }, out e));
            Assert.False(ScaleExp(new DMesh3[0], out e));
        }

        [Fact]
        public void IsFiniteBox_NeedsEveryComponentOfTheCenterTheAxesAndTheExtentFinite()
        {
            MethodInfo isFinite = Found(typeof(SolidBooleanPipeline).GetMethod("IsFiniteBox", NS), "IsFiniteBox");
            Func<Box3d, bool> check = b => (bool)isFinite.Invoke(null, new object[] { b });
            var good = new Box3d(P(1, 2, 3), Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ, P(1, 2, 3));
            Assert.True(check(good));
            for (int part = 0; part < 5; ++part)
                for (int axis = 0; axis < 3; ++axis) {
                    Box3d b = good;
                    switch (part) {
                        case 0: { Vector3d v = b.Center; v[axis] = double.NaN; b.Center = v; break; }
                        case 1: { Vector3d v = b.AxisX; v[axis] = double.PositiveInfinity; b.AxisX = v; break; }
                        case 2: { Vector3d v = b.AxisY; v[axis] = double.NaN; b.AxisY = v; break; }
                        case 3: { Vector3d v = b.AxisZ; v[axis] = double.NegativeInfinity; b.AxisZ = v; break; }
                        default: { Vector3d v = b.Extent; v[axis] = double.NaN; b.Extent = v; break; }
                    }
                    Assert.False(check(b), "part " + part + " axis " + axis);
                }
        }

        // ---- the Morton order ----

        // the 30-bit key of the definition: each center is quantized to 10 bits of its box over the centers (x the most significant bit of each triple).
        // The quantization repeats the library's formula; what this reference checks independently is the bit interleave and the order (key, then index)
        static long ReferenceMortonKey(Vector3d c, Vector3d min, Vector3d span)
        {
            Func<double, double, double, int> q = (v, lo, sp) => sp > 0 ? Math.Min(1023, (int)Math.Floor((v - lo) / sp * 1023.0)) : 0;
            int[] bits = { q(c.x, min.x, span.x), q(c.y, min.y, span.y), q(c.z, min.z, span.z) };
            long key = 0;
            for (int b = 9; b >= 0; --b)
                for (int axis = 0; axis < 3; ++axis)
                    key = key * 2 + ((bits[axis] >> b) & 1);
            return key;
        }

        static int[] ReferenceMortonOrder(List<DMesh3> meshes)
        {
            var centers = new Vector3d[meshes.Count];
            var live = new bool[meshes.Count];
            var box = AxisAlignedBox3d.Empty;
            for (int i = 0; i < meshes.Count; ++i)
                if (meshes[i] != null && meshes[i].TriangleCount > 0) {
                    live[i] = true;
                    centers[i] = meshes[i].GetBounds().Center;
                    box.Contain(centers[i]);
                }
            Vector3d span = box.Max - box.Min;
            var key = new long[meshes.Count];
            for (int i = 0; i < meshes.Count; ++i)
                key[i] = live[i] ? ReferenceMortonKey(centers[i], box.Min, span) : 0;
            return Enumerable.Range(0, meshes.Count).OrderBy(i => key[i]).ThenBy(i => i).ToArray();
        }

        [Fact]
        public void MortonOrder_IsTheOrderOfThe30BitKeys_AlsoWithEmptyMeshesAnOffsetAndAFlatSet()
        {
            var rng = new Random(913);
            for (int round = 0; round < 12; ++round) {
                var meshes = new List<DMesh3>();
                int n = 12 + round;
                for (int i = 0; i < n; ++i) {
                    if (i % 7 == 3) { meshes.Add(i % 2 == 0 ? null : new DMesh3()); continue; }
                    Vector3d c = P(100 + 50 * rng.NextDouble(), -30 + 40 * rng.NextDouble(), 7 + 90 * rng.NextDouble());
                    if (round % 3 == 1) c.z = 7;              // a flat set: no span on z
                    if (round % 3 == 2) { c.x = 100 + rng.Next(4) * 10; c.y = -30 + rng.Next(3) * 20; }       // ties on x and y
                    meshes.Add(RoundingThinVolumeTests.Box(c - P(0.5, 0.5, 0.5), c + P(0.5, 0.5, 0.5)));
                }
                int[] expected = ReferenceMortonOrder(meshes);
                Assert.Equal(expected, SolidBooleanPipeline.MortonOrderIndices(meshes));
                // the given boxes are used as they are (the predictor hands over its normalized boxes: here the boxes of the meshes themselves)
                var boxes = meshes.Select(m => m != null && m.TriangleCount > 0 ? m.GetBounds() : AxisAlignedBox3d.Empty).ToArray();
                Assert.Equal(expected, SolidBooleanPipeline.MortonOrderIndices(meshes, boxes));
            }
        }

        [Fact]
        public void MortonOrder_OfASetWithoutScale_IsTheOrderOfTheInput()
        {
            var nan = Tri(P(double.NaN, 0, 0), P(1, 0, 0), P(0, 1, 0));
            var ok = RoundingThinVolumeTests.Box(P(5, 0, 0), P(6, 1, 1));
            var ok2 = RoundingThinVolumeTests.Box(P(0, 0, 0), P(1, 1, 1));
            Assert.Equal(new[] { 0, 1 }, SolidBooleanPipeline.MortonOrderIndices(new[] { nan, ok }));
            Assert.Equal(new[] { 0, 1, 2 }, SolidBooleanPipeline.MortonOrderIndices(new DMesh3[] { null, new DMesh3(), null }));
            Assert.Equal(new[] { 1, 0 }, SolidBooleanPipeline.MortonOrderIndices(new[] { ok, ok2 }));
        }

        // ---- InsideOutAdvice: the inputs it names, read from the counts of the boolean ----

        static ExactMeshBoolean AdviceOp(int[] cells, int[] pairs, ExactMeshBoolean.OrientationModes orientation, int selfIntersectingPairs = 0)
        {
            var meshes = new List<DMesh3>();
            for (int i = 0; i < Math.Max(cells.Length, 2); ++i)
                meshes.Add(RoundingThinVolumeTests.Box(P(2 * i, 0, 0), P(2 * i + 1, 1, 1)));
            var op = new ExactMeshBoolean(meshes, ExactMeshBoolean.Operations.Union) { Orientation = orientation };
            op.InsideOutCellsOfInput = cells;
            op.NestingSelfIntersectingPairsOfInput = pairs;
            op.SelfIntersectingPairs = selfIntersectingPairs;
            return op;
        }

        const ExactMeshBoolean.OrientationModes Nest = ExactMeshBoolean.OrientationModes.ByNesting;

        [Fact]
        public void InsideOutAdvice_NamesTheInputsWithSelfIntersections_ByTheirPipelineIndexAndCount()
        {
            // ByNesting tried: input 1 has inside-out components but no self-intersections (nesting could have helped it), input 2 has 3 self-intersecting pairs
            ExactMeshBoolean op = AdviceOp(new[] { 0, 2, 1 }, new[] { 0, 0, 3 }, Nest);
            string advice = SolidBooleanPipeline.InsideOutAdvice(op, new List<int> { 4, 5, 6 }, new List<SolidBooleanInputRepair>());
            Assert.Contains("input 6 self-intersects (3 pairs", advice);
            Assert.Contains("1 of its components are inside-out", advice);
            Assert.DoesNotContain("input 5 self-intersects", advice);
            Assert.DoesNotContain("input 4 ", advice);
            Assert.EndsWith(" or set AllowInsideOutInputs", advice);
            // an input of the list that the boolean does not have an index for keeps its own: the active list is shorter than the counts
            advice = SolidBooleanPipeline.InsideOutAdvice(op, new List<int> { 4 }, new List<SolidBooleanInputRepair>());
            Assert.Contains("input 2 self-intersects (3 pairs", advice);
            // from a start index on: the inputs before it are not named
            ExactMeshBoolean both = AdviceOp(new[] { 3, 2 }, new[] { 5, 7 }, Nest);
            advice = SolidBooleanPipeline.InsideOutAdvice(both, new List<int> { 8, 9 }, new List<SolidBooleanInputRepair>(), 1);
            Assert.DoesNotContain("input 8", advice);
            Assert.Contains("input 9 self-intersects (7 pairs", advice);
            advice = SolidBooleanPipeline.InsideOutAdvice(both, new List<int> { 8, 9 }, new List<SolidBooleanInputRepair>());
            Assert.Contains("input 8 self-intersects (5 pairs", advice);
            Assert.Contains("3 of its components are inside-out", advice);
            Assert.Contains("input 9 self-intersects (7 pairs", advice);
            Assert.Contains("2 of its components are inside-out", advice);
        }

        [Fact]
        public void InsideOutAdvice_WithoutPerInputPairs_OrWithoutByNesting_RecommendsByNestingInsteadOfNamingPairs()
        {
            // ByNesting, but the boolean has no per-input pair counts (a run that did not test them): no input is blamed, the nesting is the way
            ExactMeshBoolean noPairs = AdviceOp(new[] { 1, 1 }, null, Nest);
            string advice = SolidBooleanPipeline.InsideOutAdvice(noPairs, new List<int> { 0, 1 }, new List<SolidBooleanInputRepair>());
            Assert.DoesNotContain("self-intersects", advice);
            Assert.StartsWith("orient them", advice);
            Assert.DoesNotContain("ByNesting derives", advice);
            // without ByNesting: the same recommendation, with what ByNesting does and, if the inputs have self-intersections, how many
            ExactMeshBoolean given = AdviceOp(new[] { 1, 0 }, new[] { 4, 0 }, ExactMeshBoolean.OrientationModes.Refuse, 9);
            advice = SolidBooleanPipeline.InsideOutAdvice(given, new List<int> { 0, 1 }, new List<SolidBooleanInputRepair>());
            Assert.DoesNotContain("input 0 self-intersects", advice);
            Assert.Contains("Orientation = ByNesting derives the enclosed solid", advice);
            Assert.Contains("the inputs have 9 self-intersecting pairs", advice);
            given.SelfIntersectingPairs = 0;
            advice = SolidBooleanPipeline.InsideOutAdvice(given, new List<int> { 0, 1 }, new List<SolidBooleanInputRepair>());
            Assert.Contains("Orientation = ByNesting derives the enclosed solid", advice);
            Assert.DoesNotContain("self-intersecting pairs", advice);
            // an input that nesting could help is named as a repaired copy where it is one, and it is the only part otherwise
            var repaired = new List<SolidBooleanInputRepair> { new SolidBooleanInputRepair { Index = 1, Method = "MeshAutoRepair" } };
            advice = SolidBooleanPipeline.InsideOutAdvice(AdviceOp(new[] { 0, 2 }, new[] { 0, 0 }, Nest), new List<int> { 0, 1 }, repaired);
            Assert.StartsWith("input 1 is the closed copy that the input repair MeshAutoRepair produced", advice);
            Assert.Contains("; orient them", advice);
        }

        // ---- the tolerance and the measure of NoInventedSurface ----

        [Fact]
        public void InventedSurfaceToleranceOf_IsTheSafetyTimesTheLargerOfTheBoundAndTheUlpsPlusTheCellDiagonal()
        {
            const double safety = SolidBooleanPipeline.InventedSurfaceSafety, ulps = SolidBooleanPipeline.InventedSurfaceUlps;
            double ulp1 = Math.Pow(2, -52);
            // (the exact Assert.Equal checks below pin the order of evaluation safety * (rounding + snap) on purpose: the scaling by 2^k is bit-exact only with it)
            Assert.Equal(safety * 0.5, SolidBooleanPipeline.InventedSurfaceToleranceOf(0.5, 1, 0));
            Assert.Equal(safety * ulps * ulp1, SolidBooleanPipeline.InventedSurfaceToleranceOf(0, 1, 0));
            Assert.Equal(safety * ulps * ulp1 * 4, SolidBooleanPipeline.InventedSurfaceToleranceOf(0, 4.5, 0));
            // a cell adds its diagonal (the cell is a power of two: the product is exact)
            Assert.Equal(safety * (0.5 + 2 * Math.Sqrt(3)), SolidBooleanPipeline.InventedSurfaceToleranceOf(0.5, 1, 2));
            // no cell (0) and no sense of one (negative) add nothing
            Assert.Equal(safety * 0.5, SolidBooleanPipeline.InventedSurfaceToleranceOf(0.5, 1, -2));
            Assert.Equal(safety * 0.5, SolidBooleanPipeline.InventedSurfaceToleranceOf(0.5, 1, 0));
            // (the exact comparisons pin the order of evaluation safety * (rounding + snap) on purpose: every term is a power-of-two multiple, so it is exact)
            // the exact power-of-two scaling of the inputs scales the tolerance exactly
            double t = SolidBooleanPipeline.InventedSurfaceToleranceOf(0.375, 3, 0.25);
            Assert.Equal(t * 1024, SolidBooleanPipeline.InventedSurfaceToleranceOf(0.375 * 1024, 3 * 1024, 0.25 * 1024));
        }

        [Fact]
        public void UlpOf_IsTheUnitOfTheLastPlaceOfThePowerOfTwoBelowTheValue_AndZeroWhereItHasNoSense()
        {
            MethodInfo m = Found(typeof(SolidBooleanPipeline).GetMethod("ulpOf", NS), "ulpOf");
            Func<double, double> ulp = x => (double)m.Invoke(null, new object[] { x });
            Assert.Equal(Math.Pow(2, -52), ulp(1));
            Assert.Equal(Math.Pow(2, -52), ulp(1.999));
            Assert.Equal(Math.Pow(2, -51), ulp(2));
            Assert.Equal(Math.Pow(2, -51), ulp(-3.5));
            Assert.Equal(Math.Pow(2, 10), ulp(Math.Pow(2, 62) * 1.5));
            Assert.Equal(Math.Pow(2, -1022), ulp(Math.Pow(2, -970)));             // the smallest unit that is a normal number
            Assert.Equal(0.0, ulp(Math.Pow(2, -971)));                           // (a unit below it is not represented as such)
            Assert.Equal(0.0, ulp(1e-300));
            Assert.Equal(0.0, ulp(0));
            Assert.Equal(0.0, ulp(double.PositiveInfinity));
            Assert.Equal(0.0, ulp(double.NegativeInfinity));
            Assert.Equal(0.0, ulp(double.NaN));
        }

        [Fact]
        public void InventedSurfaceOf_ASampleExactlyAtTheTolerance_IsNotInvented_AndNeedsNoExactSearch()
        {
            // a large reference in the plane z = 0 and a triangle above it in the plane z = 4: every sample is at distance 4
            DMesh3 reference = Tri(P(-100, -100, 0), P(300, -100, 0), P(-100, 300, 0));
            DMesh3 mesh = Tri(P(0, 0, 4), P(10, 0, 4), P(0, 10, 4));
            SolidBooleanPipeline.InventedSurfaceMeasure at = SolidBooleanPipeline.InventedSurfaceOf(mesh, new List<DMesh3> { reference }, 4, CancellationToken.None);
            Assert.Equal(7, at.Samples);
            Assert.Equal(0, at.Fallbacks);
            Assert.Equal(0, at.Triangles);
            Assert.Equal(0.0, at.Area);
            Assert.Equal(0.0, at.Share);
            Assert.Equal(4.0, at.MaxDistance);
            // just below the distance: the triangle is invented (all of it), and every sample was decided by the exact search
            SolidBooleanPipeline.InventedSurfaceMeasure below = SolidBooleanPipeline.InventedSurfaceOf(mesh, new List<DMesh3> { reference }, 3.999, CancellationToken.None);
            Assert.Equal(7, below.Samples);
            Assert.Equal(7, below.Fallbacks);
            Assert.Equal(1, below.Triangles);
            Assert.Equal(50.0, below.Area, 12);
            Assert.Equal(1.0, below.Share, 12);
            Assert.Equal(4.0, below.MaxDistance, 12);
            // an empty reference does not count (and does not break the measure); the nearest of several is the one that counts
            DMesh3 nearer = Tri(P(-100, -100, 1), P(300, -100, 1), P(-100, 300, 1));
            SolidBooleanPipeline.InventedSurfaceMeasure two = SolidBooleanPipeline.InventedSurfaceOf(mesh,
                new List<DMesh3> { new DMesh3(), reference, nearer }, 3, CancellationToken.None);
            Assert.Equal(0, two.Triangles);
            Assert.Equal(3.0, two.MaxDistance, 12);
            Assert.Equal(0, two.Fallbacks);
        }

        [Fact]
        public void InventedSurfaceOf_ASmallMesh_IsMeasuredWithACancelledToken()
        {
            // the token is read every 1024th triangle: a mesh of one triangle is measured whole (the large one that stops is TheSampleLoop_ChecksForCancellation)
            DMesh3 reference = Tri(P(-100, -100, 0), P(300, -100, 0), P(-100, 300, 0));
            DMesh3 mesh = Tri(P(0, 0, 4), P(10, 0, 4), P(0, 10, 4));
            var cts = new CancellationTokenSource();
            cts.Cancel();
            SolidBooleanPipeline.InventedSurfaceMeasure m = SolidBooleanPipeline.InventedSurfaceOf(mesh, new List<DMesh3> { reference }, 4, cts.Token);
            Assert.NotNull(m);
            Assert.Equal(7, m.Samples);
        }

        [Fact]
        public void MeasureInventedSurface_Cancelled_ReportsFalse_AndAnExtendedSheetRaisesTheTolerance()
        {
            DMesh3 sphere = new Sphere3Generator_NormalizedCube { Radius = 1, EdgeVertices = 20 }.Generate().MakeDMesh();
            Assert.True(sphere.TriangleCount > 1024);
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = new SolidBooleanPipeline(new List<DMesh3> { sphere, RoundingThinVolumeTests.Box(P(5, 5, 5), P(6, 6, 6)) }, ExactMeshBoolean.Operations.Union) { Cancellation = cts.Token };
            MethodInfo measure = Found(typeof(SolidBooleanPipeline).GetMethod("measureInventedSurface", BindingFlags.NonPublic | BindingFlags.Instance), "measureInventedSurface");
            Assert.False((bool)measure.Invoke(cancelled, new object[] { sphere }));

            // an extended sheet is a reference too, and its coordinates count for the tolerance: the tolerance follows the largest coordinate of all
            DMesh3 cube = RoundingThinVolumeTests.Box(Vector3d.Zero, P(1, 1, 1));
            var p = new SolidBooleanPipeline(new List<DMesh3> { cube, RoundingThinVolumeTests.Box(P(0.5, 0.5, 0.5), P(2, 2, 2)) }, ExactMeshBoolean.Operations.Union);
            Assert.True((bool)measure.Invoke(p, new object[] { cube }));
            double plain = p.Report.InventedSurfaceTolerance;
            Assert.Equal(SolidBooleanPipeline.InventedSurfaceToleranceOf(0, 2, 0), plain);
            var ext = new SortedDictionary<int, DMesh3> { { 1, Tri(P(0, 0, 0), P(4096, 0, 0), P(0, 1, 0)) } };
            // (relies on the contract of the private field `extended`: the sheets that the run uses in place of the inputs, by input index; the run sets it, here it is set by hand)
            Found(typeof(SolidBooleanPipeline).GetField("extended", BindingFlags.NonPublic | BindingFlags.Instance), "extended").SetValue(p, ext);
            Assert.True((bool)measure.Invoke(p, new object[] { cube }));
            Assert.Equal(SolidBooleanPipeline.InventedSurfaceToleranceOf(0, 4096, 0), p.Report.InventedSurfaceTolerance);
            Assert.True(p.Report.InventedSurfaceTolerance > plain);
        }

        // ---- RoundingVolumeExceeds ----

        [Fact]
        public void RoundingVolumeExceeds_NothingChanged_NeverExceeds_WhateverTheFloor()
        {
            double change;
            Assert.False(SolidBooleanPipeline.RoundingVolumeExceeds(0, 0, 0.1, -1, out change));
            Assert.Equal(0.0, change);
            Assert.False(SolidBooleanPipeline.RoundingVolumeExceeds(2, 2, 0, -1, out change));
            Assert.Equal(0.0, change);
            // a volume that grows from nothing is an infinite change, and exceeds above the floor only
            Assert.True(SolidBooleanPipeline.RoundingVolumeExceeds(0, 5, 0.1, 1, out change));
            Assert.Equal(double.PositiveInfinity, change);
            Assert.False(SolidBooleanPipeline.RoundingVolumeExceeds(0, 0.5, 0.1, 1, out change));
            // the explained part is taken off the change of the others
            Assert.False(SolidBooleanPipeline.RoundingVolumeExceeds(1, 1.5, 0.5, 0.01, 0, out change));
            Assert.Equal(0.5, change);
            Assert.True(SolidBooleanPipeline.RoundingVolumeExceeds(1, 1.5, 0.25, 0.01, 0, out change));
            Assert.True(SolidBooleanPipeline.RoundingVolumeExceeds(1, 1.5, double.NaN, 0.01, 0, out change));
        }

        // ---- the components of a mesh as solids, and the exact winding of a shell ----

        static DMesh3 Together(params DMesh3[] meshes)
        {
            var all = new DMesh3();
            foreach (DMesh3 m in meshes)
                MeshEditor.Append(all, m);
            return all;
        }

        static DMesh3 Cube3(double x, double y, double z, double s) => RoundingThinVolumeTests.Box(P(x, y, z), P(x + s, y + s, z + s));
        static DMesh3 Hole(DMesh3 m, double x = double.MaxValue) { m.RemoveTriangle(m.TriangleIndices().First(tr => m.GetTriCentroid(tr).x <= x), true, false); return m; }
        static DMesh3 Inverted(DMesh3 m) { var c = new DMesh3(m); c.ReverseOrientation(); return c; }

        static int ComponentAtVertex(SolidBooleanPipeline.ComponentSolids cs, DMesh3 m, Vector3d v)
        {
            foreach (int id in m.VertexIndices())
                if (m.GetVertex(id).Distance(v) < 1e-12)
                    return cs.ComponentOfVertex[id];
            throw new InvalidOperationException("no such vertex");
        }

        [Fact]
        public void ComponentSolids_MeasuresEachComponent_AndAssignsACavityToTheSmallestShellThatHoldsIt()
        {
            // a unit-scale set in either order of its components: an outer shell (10), a solid shell inside it (6) with a cavity (2) inside that one,
            // a cavity (1) inside the big one only, a flat triangle floating in the big one and one far away, and a vertex that no triangle uses
            for (int order = 0; order < 2; ++order) {
                DMesh3 big = Cube3(0, 0, 0, 10), mid = Cube3(2, 2, 2, 6), tiny = Inverted(Cube3(4, 4, 4, 2)), side = Inverted(Cube3(0.5, 0.5, 0.5, 1));
                var flatIn = new DMesh3();
                flatIn.AppendTriangle(flatIn.AppendVertex(P(8, 8.5, 1)), flatIn.AppendVertex(P(9, 8.5, 1)), flatIn.AppendVertex(P(8, 9.5, 2)));
                var flatOut = new DMesh3();
                flatOut.AppendTriangle(flatOut.AppendVertex(P(30, 9, 5)), flatOut.AppendVertex(P(35, 0, 9)), flatOut.AppendVertex(P(39, 5, 0)));
                DMesh3[] parts = order == 0 ? new[] { big, mid, tiny, side, flatIn, flatOut } : new[] { flatOut, flatIn, side, tiny, mid, big };
                DMesh3 m = Together(parts);
                int unused = m.AppendVertex(P(77, 77, 77));
                SolidBooleanPipeline.ComponentSolids cs = SolidBooleanPipeline.ComponentSolids.Of(m);
                Assert.Equal(6, cs.Count);
                int cBig = ComponentAtVertex(cs, m, P(0, 0, 0)), cMid = ComponentAtVertex(cs, m, P(2, 2, 2)), cTiny = ComponentAtVertex(cs, m, P(4, 4, 4)),
                    cSide = ComponentAtVertex(cs, m, P(0.5, 0.5, 0.5)), cIn = ComponentAtVertex(cs, m, P(8, 8.5, 1)), cOut = ComponentAtVertex(cs, m, P(30, 9, 5));
                Assert.Equal(6, new[] { cBig, cMid, cTiny, cSide, cIn, cOut }.Distinct().Count());
                Assert.Equal(1000.0, cs.Volume[cBig], 9);
                Assert.Equal(216.0, cs.Volume[cMid], 9);
                Assert.Equal(-8.0, cs.Volume[cTiny], 9);
                Assert.Equal(-1.0, cs.Volume[cSide], 9);
                Assert.Equal(600.0, cs.Area[cBig], 9);
                Assert.Equal(24.0, cs.Area[cTiny], 9);
                Assert.Equal(0.0, cs.Volume[cIn], 12);
                Assert.True(cs.Area[cIn] > 0);
                foreach (int c in new[] { cBig, cMid, cTiny, cSide })
                    Assert.False(cs.Open[c]);
                Assert.True(cs.Open[cIn]);
                Assert.True(cs.Open[cOut]);
                // the box of a triangle has all three of its corners
                Assert.Equal(P(8, 8.5, 1), cs.Box[cIn].Min);
                Assert.Equal(P(9, 9.5, 2), cs.Box[cIn].Max);
                Assert.Equal(P(30, 0, 0), cs.Box[cOut].Min);
                Assert.Equal(P(39, 9, 9), cs.Box[cOut].Max);
                Assert.Equal(P(0, 0, 0), cs.Box[cBig].Min);
                Assert.Equal(P(10, 10, 10), cs.Box[cBig].Max);
                // the solids: a shell is its own, a cavity is the smallest shell's that holds it, a flat triangle inside a shell is inside it, outside any shell it is nobody's
                Assert.Equal(cBig, cs.Owner[cBig]);
                Assert.Equal(cMid, cs.Owner[cMid]);
                Assert.Equal(cMid, cs.Owner[cTiny]);
                Assert.Equal(cBig, cs.Owner[cSide]);
                Assert.Equal(cBig, cs.Owner[cIn]);
                Assert.Equal(-1, cs.Owner[cOut]);
                Assert.Equal(cMid, cs.SolidOfVertex(VertexAt(m, P(4, 4, 4))));
                Assert.Equal(cBig, cs.SolidOfVertex(VertexAt(m, P(0.5, 0.5, 0.5))));
                Assert.Equal(cBig, cs.SolidOfVertex(VertexAt(m, P(0, 0, 0))));
                Assert.Equal(cOut, cs.SolidOfVertex(VertexAt(m, P(30, 9, 5))));
                // (a vertex that no triangle uses is in no component and has no solid)
                Assert.Equal(-1, cs.ComponentOfVertex[unused]);
                Assert.Equal(-1, cs.SolidOfVertex(unused));
                Assert.All(m.VertexIndices().Where(v => v != unused), v => Assert.InRange(cs.ComponentOfVertex[v], 0, 5));
            }
        }

        static int VertexAt(DMesh3 m, Vector3d v)
        {
            foreach (int id in m.VertexIndices())
                if (m.GetVertex(id).Distance(v) < 1e-12)
                    return id;
            throw new InvalidOperationException("no such vertex");
        }

        [Fact]
        public void RemoveThinSolids_RemovesTheThinClosedSolids_WithTheirCavities_AndLeavesOpenOnesAndFlatOnesAlone()
        {
            // a thin slab with a cavity, a thick cube, a thin slab that is open (a triangle removed), an open slab with an open cavity, and a closed flat double triangle
            DMesh3 slab = Box3(0, 0, 0, 10, 10, 0.1), cavity = Inverted(Box3(4, 4, 0.04, 1, 1, 0.02));
            DMesh3 thick = Cube3(100, 0, 0, 5);
            DMesh3 openSlab = Hole(Box3(200, 0, 0, 10, 10, 0.1));
            DMesh3 openOuter = Hole(Box3(300, 0, 0, 10, 10, 0.2), 300), openCavity = Hole(Inverted(Box3(304, 4, 0.08, 1, 1, 0.04)));
            var flat = new DMesh3();
            int a = flat.AppendVertex(P(400, 0, 0)), b = flat.AppendVertex(P(401, 0, 0)), c = flat.AppendVertex(P(400, 1, 0));
            flat.AppendTriangle(a, b, c);
            flat.AppendTriangle(a, c, b);
            DMesh3 mesh = Together(slab, cavity, thick, openSlab, openOuter, openCavity, flat);
            SolidBooleanPipeline.ComponentSolids cs = SolidBooleanPipeline.ComponentSolids.Of(mesh);
            Assert.Equal(7, cs.Count);
            int cOuter = ComponentAtVertex(cs, mesh, P(300, 0, 0));
            int cCavity = ComponentAtVertex(cs, mesh, P(304, 4, 0.08));
            Assert.True(cs.Volume[cOuter] > 0 && cs.Volume[cCavity] < 0, "the open outer shell and its open cavity keep the sign of their volume");
            Assert.True(cs.Open[cOuter] && cs.Open[cCavity]);
            Assert.Equal(cOuter, cs.Owner[cCavity]);

            int before = mesh.TriangleCount;
            int removedTriangles = slab.TriangleCount + cavity.TriangleCount;
            List<SolidBooleanThinSolid> removed = SolidBooleanPipeline.RemoveThinSolids(mesh, 0.5);
            SolidBooleanThinSolid solid = Assert.Single(removed);
            Assert.Equal(2, solid.Shells);
            Assert.Equal(removedTriangles, solid.Triangles);
            Assert.Equal(10 - 0.02, solid.Volume, 9);
            Assert.Equal(204 + 2.08, solid.Area, 9);
            Assert.Equal(2 * solid.Volume / solid.Area, solid.Thickness, 12);
            Assert.True(solid.Thickness < 0.5);
            Assert.Equal(P(5, 5, 0.05), solid.Center);
            Assert.Equal(before - removedTriangles, mesh.TriangleCount);
            // the thick cube, both open solids and the flat double triangle are still there
            SolidBooleanPipeline.ComponentSolids after = SolidBooleanPipeline.ComponentSolids.Of(mesh);
            Assert.Equal(5, after.Count);
            // with a limit below the thickness of every solid nothing goes; with one above the cube's, the cube goes and the others stay
            Assert.Empty(SolidBooleanPipeline.RemoveThinSolids(mesh, 1e-9));
            List<SolidBooleanThinSolid> all = SolidBooleanPipeline.RemoveThinSolids(mesh, 100);
            Assert.Single(all);
            Assert.Equal(125.0, all[0].Volume, 9);
            Assert.Equal(150.0, all[0].Area, 9);
            Assert.Equal(4, SolidBooleanPipeline.ComponentSolids.Of(mesh).Count);
        }

        static DMesh3 Box3(double x, double y, double z, double sx, double sy, double sz) => RoundingThinVolumeTests.Box(P(x, y, z), P(x + sx, y + sy, z + sz));

        [Fact]
        public void ExactWinding_OfACube_IsOneInside_ZeroOutside_AndRefusesAPointOnTheSurface_FromEveryNearestFace()
        {
            DMesh3 cube = Cube3(0, 0, 0, 10);
            int[] tris = cube.TriangleIndices().ToArray();
            AxisAlignedBox3d box = cube.GetBounds();
            int w;
            // a point 1 from each of the six faces (and off the diagonals of the faces): that face is the nearest one
            foreach (Vector3d p in new[] { P(1, 5.3, 4.1), P(9, 5.3, 4.1), P(5.3, 1, 4.1), P(5.3, 9, 4.1), P(5.3, 4.1, 1), P(5.3, 4.1, 9), P(5.3, 4.1, 5.7) }) {
                Assert.True(SolidBooleanPipeline.ShellIndex.ExactWinding(cube, tris, box, p, out w), p.ToString());
                Assert.Equal(1, w);
            }
            DMesh3 inside = Inverted(cube);
            Assert.True(SolidBooleanPipeline.ShellIndex.ExactWinding(inside, tris, box, P(1, 5.3, 4.1), out w));
            Assert.Equal(-1, w);
            // outside the box: 0 without a count; on a face, an edge or a corner: no winding number
            Assert.True(SolidBooleanPipeline.ShellIndex.ExactWinding(cube, tris, box, P(11, 5, 5), out w));
            Assert.Equal(0, w);
            Assert.False(SolidBooleanPipeline.ShellIndex.ExactWinding(cube, tris, box, P(5.3, 4.1, 10), out w));
            Assert.False(SolidBooleanPipeline.ShellIndex.ExactWinding(cube, tris, box, P(10, 10, 5), out w));
            Assert.False(SolidBooleanPipeline.ShellIndex.ExactWinding(cube, tris, box, P(0, 0, 0), out w));
            // a point inside whose jittered rays are all through an edge or a vertex has none: 64 tries, and the first that is clean decides
            int calls = 0;
            Assert.False(SolidBooleanPipeline.ShellIndex.ExactWinding(cube, tris, box, P(5, 5, 1), out w, k => { ++calls; return Vector3d.Zero; }));
            Assert.Equal(64, calls);
            calls = 0;
            Assert.True(SolidBooleanPipeline.ShellIndex.ExactWinding(cube, tris, box, P(5, 5, 1), out w, k => { ++calls; return k < 5 ? Vector3d.Zero : P(0.01, 0.02, 0); }));
            Assert.Equal(6, calls);
            Assert.Equal(1, w);
        }

        [Fact]
        public void CrossingsAlong_CountsTheSignedCrossingsOfASegment_AndFlagsAnEdgeOrVertexHit()
        {
            DMesh3 cube = Cube3(0, 0, 0, 10);
            int[] tris = cube.TriangleIndices().ToArray();
            bool degenerate;
            // leaving the cube: +1, entering it: -1, through it: 0
            Assert.Equal(1, SolidBooleanPipeline.ShellIndex.CrossingsAlong(cube, tris, P(5.3, 4.1, 5.7), P(5.3, 4.1, 15), out degenerate));
            Assert.False(degenerate);
            Assert.Equal(-1, SolidBooleanPipeline.ShellIndex.CrossingsAlong(cube, tris, P(5.3, 4.1, 15), P(5.3, 4.1, 5.7), out degenerate));
            Assert.Equal(0, SolidBooleanPipeline.ShellIndex.CrossingsAlong(cube, tris, P(5.3, 4.1, -5), P(5.3, 4.1, 15), out degenerate));
            Assert.False(degenerate);
            Assert.Equal(0, SolidBooleanPipeline.ShellIndex.CrossingsAlong(cube, tris, P(5.3, 4.1, 11), P(5.3, 4.1, 15), out degenerate));
            // along the diagonal of a face (an edge of its two triangles), and through a corner
            SolidBooleanPipeline.ShellIndex.CrossingsAlong(cube, tris, P(5, 5, -5), P(5, 5, 15), out degenerate);
            Assert.True(degenerate);
            SolidBooleanPipeline.ShellIndex.CrossingsAlong(cube, tris, P(-5, -5, -5), P(15, 15, 15), out degenerate);
            Assert.True(degenerate);
            // a segment that ends in the plane of a face but beside it only crosses what it really crosses: the way out of the cube, once
            Assert.Equal(1, SolidBooleanPipeline.ShellIndex.CrossingsAlong(cube, tris, P(5.3, 4.1, 5.7), P(20, 4.1, 5.7), out degenerate));
            Assert.Equal(1, SolidBooleanPipeline.ShellIndex.CrossingsAlong(cube, tris, P(5.3, 4.1, 5.7), P(10, 20, 5.7), out degenerate));
            Assert.False(degenerate);
        }

        [Fact]
        public void TouchAndBoxHolds_AreThe256UnitsOfTheLargestCoordinateOfTheBox()
        {
            double eps = Math.Pow(2, -52);
            // the largest coordinate may be any of the six
            for (int k = 0; k < 6; ++k) {
                Vector3d lo = P(-1, -2, -3), hi = P(1, 2, 3);
                double big = 100 * (k + 1);
                if (k < 3) lo[k] = -big; else hi[k - 3] = big;
                Assert.Equal(256 * eps * big, SolidBooleanPipeline.ShellIndex.Touch(new AxisAlignedBox3d(lo, hi)));
            }
            Assert.Equal(0.0, SolidBooleanPipeline.ShellIndex.Touch(new AxisAlignedBox3d(Vector3d.Zero, Vector3d.Zero)));
            // a cavity box that sticks out by less than the touch distance is held, by more it is not (on each side)
            var shell = new AxisAlignedBox3d(P(1000, 1000, 1000), P(1010, 1010, 1010));
            double touch = SolidBooleanPipeline.ShellIndex.Touch(shell);
            for (int k = 0; k < 3; ++k)
                foreach (int side in new[] { -1, 1 }) {
                    Vector3d lo = P(1002, 1002, 1002), hi = P(1004, 1004, 1004);
                    if (side < 0) lo[k] = 1000 - 0.5 * touch; else hi[k] = 1010 + 0.5 * touch;
                    Assert.True(SolidBooleanPipeline.ShellIndex.BoxHolds(shell, new AxisAlignedBox3d(lo, hi)));
                    if (side < 0) lo[k] = 1000 - 4 * touch; else hi[k] = 1010 + 4 * touch;
                    Assert.False(SolidBooleanPipeline.ShellIndex.BoxHolds(shell, new AxisAlignedBox3d(lo, hi)));
                }
        }
    }
}
