using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    public partial class SolidBooleanPipelineTests
    {
        // ---- Procedural generators matching Spike 4A-2-0 (no committed mesh files) ----

        static Quaterniond BatchRandRot(Random rng)
        {
            double u1 = rng.NextDouble(), u2 = rng.NextDouble() * 2.0 * Math.PI, u3 = rng.NextDouble() * 2.0 * Math.PI;
            double s1 = Math.Sqrt(1.0 - u1), s2 = Math.Sqrt(u1);
            var q = new Quaterniond(s1 * Math.Sin(u2), s1 * Math.Cos(u2), s2 * Math.Sin(u3), s2 * Math.Cos(u3));
            q.Normalize();
            return q;
        }

        static DMesh3 BatchRotBox(Vector3d c, Vector3d extents, Quaterniond q, int sub = 1)
        {
            var m = new GridBox3Generator { Box = new Box3d(Vector3d.Zero, extents), EdgeVertices = sub + 1 }.Generate().MakeDMesh();
            MeshTransforms.Rotate(m, Vector3d.Zero, q);
            MeshTransforms.Translate(m, c);
            return m;
        }

        static DMesh3 BatchRotCyl(Vector3d c, double r, double h, Quaterniond q, int slices = 12)
        {
            var m = new CappedCylinderGenerator { BaseRadius = (float)r, TopRadius = (float)r, Height = (float)h, Slices = slices }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, new Vector3d(0, -0.5 * h, 0));
            MeshTransforms.Rotate(m, Vector3d.Zero, q);
            MeshTransforms.Translate(m, c);
            return m;
        }

        static List<DMesh3> BatchDenseSpheres(int n, int seed, int edgeVerts = 5)
        {
            double[] palette = { 0.60, 0.76, 0.775, 0.85, 0.90 };
            var rng = new Random(seed);
            var centers = new List<Vector3d>(n) { Vector3d.Zero };
            var radii = new List<double>(n) { 0.85 };
            while (centers.Count < n) {
                double r = palette[rng.Next(palette.Length)];
                int idx = rng.Next(centers.Count);
                double u = 2.0 * rng.NextDouble() - 1.0;
                double phi = 2.0 * Math.PI * rng.NextDouble();
                double s = Math.Sqrt(1.0 - u * u);
                var dir = new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), u);
                double frac = 0.55 + 0.30 * rng.NextDouble();
                Vector3d c = centers[idx] + dir * (frac * (radii[idx] + r));
                bool ok = true;
                for (int k = 0; k < centers.Count; ++k)
                    if (centers[k].Distance(c) <= 0.35 * Math.Min(radii[k], r)) { ok = false; break; }
                if (ok) {
                    centers.Add(c);
                    radii.Add(r);
                }
            }
            var res = new List<DMesh3>(n);
            for (int i = 0; i < n; ++i)
                res.Add(Sphere(centers[i], radii[i], edgeVerts));
            return res;
        }

        static List<DMesh3> BatchDenseBoxes(int n, int seed, int sub = 1)
        {
            var rng = new Random(seed);
            var centers = new List<Vector3d>(n) { Vector3d.Zero };
            var res = new List<DMesh3>(n) { BatchRotBox(Vector3d.Zero, new Vector3d(0.8, 0.65, 0.75), BatchRandRot(rng), sub) };
            while (res.Count < n) {
                Vector3d anchor = centers[rng.Next(centers.Count)];
                double u = 2.0 * rng.NextDouble() - 1.0;
                double phi = 2.0 * Math.PI * rng.NextDouble();
                double s = Math.Sqrt(1.0 - u * u);
                var dir = new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), u);
                Vector3d c = anchor + dir * (0.7 + 0.4 * rng.NextDouble());
                bool ok = true;
                for (int k = 0; k < centers.Count; ++k)
                    if (centers[k].Distance(c) <= 0.35) { ok = false; break; }
                if (ok) {
                    centers.Add(c);
                    var ext = new Vector3d(0.55 + 0.35 * rng.NextDouble(), 0.55 + 0.35 * rng.NextDouble(), 0.55 + 0.35 * rng.NextDouble());
                    res.Add(BatchRotBox(c, ext, BatchRandRot(rng), sub));
                }
            }
            return res;
        }

        static List<DMesh3> BatchDenseCyls(int n, int seed, int slices = 16)
        {
            var rng = new Random(seed);
            var centers = new List<Vector3d>(n) { Vector3d.Zero };
            var res = new List<DMesh3>(n) { BatchRotCyl(Vector3d.Zero, 0.65, 1.6, BatchRandRot(rng), slices) };
            while (res.Count < n) {
                Vector3d anchor = centers[rng.Next(centers.Count)];
                double u = 2.0 * rng.NextDouble() - 1.0;
                double phi = 2.0 * Math.PI * rng.NextDouble();
                double s = Math.Sqrt(1.0 - u * u);
                var dir = new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), u);
                Vector3d c = anchor + dir * (0.65 + 0.45 * rng.NextDouble());
                bool ok = true;
                for (int k = 0; k < centers.Count; ++k)
                    if (centers[k].Distance(c) <= 0.35) { ok = false; break; }
                if (ok) {
                    centers.Add(c);
                    res.Add(BatchRotCyl(c, 0.5 + 0.3 * rng.NextDouble(), 1.3 + 0.6 * rng.NextDouble(), BatchRandRot(rng), slices));
                }
            }
            return res;
        }

        static List<DMesh3> BatchHelix(int n, int edgeVerts = 5)
        {
            double[] radii = { 1.15, 1.08, 1.18, 1.05, 1.22 };
            var res = new List<DMesh3>(n);
            for (int i = 0; i < n; ++i) {
                double theta = i * (2.0 * Math.PI / 3.6);
                double z = i * (2.5 / 3.6);
                res.Add(Sphere(new Vector3d(Math.Cos(theta), Math.Sin(theta), z), radii[i % radii.Length], edgeVerts));
            }
            return res;
        }

        static List<DMesh3> BatchLattice(int side, int edgeVerts = 5)
        {
            var res = new List<DMesh3>(side * side * side);
            const double step = 1.8;
            for (int x = 0; x < side; ++x)
                for (int y = 0; y < side; ++y)
                    for (int z = 0; z < side; ++z)
                        res.Add(Sphere(new Vector3d(x * step, y * step, z * step), 1.0, edgeVerts));
            return res;
        }

        static List<DMesh3> BatchDiagRods(int n, int slices = 12)
        {
            var res = new List<DMesh3>(n);
            Quaterniond qBase = Quaterniond.AxisAngleD(new Vector3d(1, -1, 0).Normalized, 54.7356);
            Vector3d u = new Vector3d(1, -1, 0).Normalized;
            Vector3d v = new Vector3d(1, 1, -2).Normalized;
            int side = (int)Math.Ceiling(Math.Sqrt(n));
            int k = 0;
            for (int ix = 0; ix < side && k < n; ++ix) {
                for (int iy = 0; iy < side && k < n; ++iy) {
                    Vector3d c = (ix - side * 0.5) * 0.32 * u + (iy - side * 0.5) * 0.32 * v;
                    Quaterniond q = (k % 12 == 0)
                        ? Quaterniond.AxisAngleD(new Vector3d(1, 1, 0).Normalized, 54.7)
                        : qBase;
                    res.Add(BatchRotCyl(c, 0.14, 12.0, q, slices));
                    k++;
                }
            }
            return res;
        }

        static List<DMesh3> BatchOverlappingBoxChain(int n)
        {
            var res = new List<DMesh3>(n);
            for (int i = 0; i < n; ++i)
                res.Add(Box(new Vector3d(i * 1.2, (i % 2) * 0.2, (i % 3) * 0.15), 1.0, 2));
            return res;
        }

        static Dictionary<int, double> GroupAreaMap(DMesh3 mesh)
        {
            var map = new Dictionary<int, double>();
            foreach (int tid in mesh.TriangleIndices()) {
                int g = mesh.GetTriangleGroup(tid);
                double a = mesh.GetTriArea(tid);
                if (map.ContainsKey(g)) map[g] += a;
                else map[g] = a;
            }
            return map;
        }

        // ---- Direct unit tests for ObbIntersects, ComputeBatchUnionMeanDegree, MortonOrderIndices ----

        [Fact]
        public void BatchUnion_ObbIntersects_ChecksAll15FaceAndEdgeCrossAxes()
        {
            double invSqrt2 = 1.0 / Math.Sqrt(2.0);
            var unit = new Box3d(Vector3d.Zero, Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ, new Vector3d(1, 1, 1));
            var overlap = new Box3d(new Vector3d(1.5, 0.5, 0.5), Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ, new Vector3d(1, 1, 1));
            Assert.True(SolidBooleanPipeline.ObbIntersects(ref unit, ref overlap));

            // Test all 3 face axes of A (positive and negative separation)
            Vector3d[] stdAxes = { Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ };
            for (int axis = 0; axis < 3; ++axis) {
                foreach (double sign in new[] { 1.0, -1.0 }) {
                    var sep = new Box3d(sign * 2.05 * stdAxes[axis], Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ, new Vector3d(1, 1, 1));
                    Assert.False(SolidBooleanPipeline.ObbIntersects(ref unit, ref sep));
                    sep.Center = sign * 1.95 * stdAxes[axis];
                    Assert.True(SolidBooleanPipeline.ObbIntersects(ref unit, ref sep));
                }
            }

            // Test all 3 face axes of B (B rotated 45 deg so A's face axes overlap while only B's chosen axis separates)
            for (int bAxis = 0; bAxis < 3; ++bAxis) {
                int j1 = (bAxis + 1) % 3, j2 = (bAxis + 2) % 3;
                Vector3d n = (stdAxes[bAxis] + stdAxes[j1]) * invSqrt2;
                Vector3d t = (-stdAxes[bAxis] + stdAxes[j1]) * invSqrt2;
                Vector3d w = stdAxes[j2];
                Vector3d[] bAxes = new Vector3d[3];
                bAxes[bAxis] = n;
                bAxes[j1] = t;
                bAxes[j2] = w;
                double[] ext = new double[3];
                ext[bAxis] = 0.5;
                ext[j1] = 2.0;
                ext[j2] = 1.0;
                foreach (double sign in new[] { 1.0, -1.0 }) {
                    var sepB = new Box3d(sign * 1.96 * n, bAxes[0], bAxes[1], bAxes[2], new Vector3d(ext[0], ext[1], ext[2]));
                    Assert.False(SolidBooleanPipeline.ObbIntersects(ref unit, ref sepB));
                    sepB.Center = sign * 1.85 * n;
                    Assert.True(SolidBooleanPipeline.ObbIntersects(ref unit, ref sepB));
                }
            }

            // Test all 9 edge-edge cross-product axes Ai x Bj:
            // Rod A has long axis along Ai = X (length 5.0) and cross-section rotated 45 deg around X (extent 0.2).
            // Rod B has long axis along Bj = Y (length 5.0) and cross-section rotated 45 deg around Y (extent 0.2).
            // Placed at +/-0.62 along Z = X x Y: all 6 face normals overlap, ONLY Ai x Bj separates!
            for (int ai = 0; ai < 3; ++ai) {
                Vector3d[] aAxes = new Vector3d[3];
                double[] aExt = new double[3];
                aAxes[ai] = Vector3d.AxisX;
                aAxes[(ai + 1) % 3] = new Vector3d(0, invSqrt2, invSqrt2);
                aAxes[(ai + 2) % 3] = new Vector3d(0, -invSqrt2, invSqrt2);
                aExt[ai] = 5.0; aExt[(ai + 1) % 3] = 0.2; aExt[(ai + 2) % 3] = 0.2;
                var rodA = new Box3d(Vector3d.Zero, aAxes[0], aAxes[1], aAxes[2], new Vector3d(aExt[0], aExt[1], aExt[2]));

                for (int bj = 0; bj < 3; ++bj) {
                    Vector3d[] bAxes = new Vector3d[3];
                    double[] bExt = new double[3];
                    bAxes[bj] = Vector3d.AxisY;
                    bAxes[(bj + 1) % 3] = new Vector3d(invSqrt2, 0, invSqrt2);
                    bAxes[(bj + 2) % 3] = new Vector3d(-invSqrt2, 0, invSqrt2);
                    bExt[bj] = 5.0; bExt[(bj + 1) % 3] = 0.2; bExt[(bj + 2) % 3] = 0.2;

                    foreach (double sign in new[] { 1.0, -1.0 }) {
                        var rodB = new Box3d(new Vector3d(0, 0, sign * 0.62), bAxes[0], bAxes[1], bAxes[2], new Vector3d(bExt[0], bExt[1], bExt[2]));
                        Assert.False(SolidBooleanPipeline.ObbIntersects(ref rodA, ref rodB));
                        rodB.Center = new Vector3d(0, 0, sign * 0.50);
                        Assert.True(SolidBooleanPipeline.ObbIntersects(ref rodA, ref rodB));
                    }
                }
            }
        }

        [Fact]
        public void BatchUnion_MortonOrder_ExactZOrder_And_UnusedVerticesAndEmptyMeshesHandled()
        {
            Assert.Empty(SolidBooleanPipeline.MortonOrderIndices(null));

            // 8 cubes at the 8 corners of [0, 10]^3 in reversed order -> must sort into exact Z-order (X MSB, Y mid, Z LSB)
            var corners = new List<DMesh3>();
            for (int x = 1; x >= 0; --x)
                for (int y = 1; y >= 0; --y)
                    for (int z = 1; z >= 0; --z)
                        corners.Add(Box(new Vector3d(x * 10.0, y * 10.0, z * 10.0), 0.5, 1));
            int[] order = SolidBooleanPipeline.MortonOrderIndices(corners);
            Assert.Equal(new[] { 7, 6, 5, 4, 3, 2, 1, 0 }, order);

            // Multi-bit-plane Morton ordering across [0, 1023] so every shift/mask in Part1By2 affects the permutation:
            // Bounds are [0, 1023]^3 (span = 1023), so coordinate c quantizes directly to (uint)c.
            // Interleaving bits (x_i << 2 | y_i << 1 | z_i) orders single-bit positions strictly by (bitPlane, axis X>Y>Z):
            //   (0,0,0) < (0,0,1) < (0,1,0) < (1,0,0) < (0,0,2) < (0,2,0) < (2,0,0) < ... < (512,0,0) < (1023,1023,1023).
            var expectedCoords = new List<(int x, int y, int z)> { (0, 0, 0) };
            for (int bit = 0; bit < 10; ++bit) {
                int v = 1 << bit;
                expectedCoords.Add((0, 0, v));
                expectedCoords.Add((0, v, 0));
                expectedCoords.Add((v, 0, 0));
            }
            expectedCoords.Add((1023, 1023, 1023));
            // Supply in reverse order so Morton sort must reconstruct the exact ascending Z-order
            int count = expectedCoords.Count;
            var bitMeshes = new List<DMesh3>(count);
            for (int i = count - 1; i >= 0; --i) {
                var c = expectedCoords[i];
                bitMeshes.Add(Box(new Vector3d(c.x, c.y, c.z), 0.1, 1));
            }
            int[] bitOrder = SolidBooleanPipeline.MortonOrderIndices(bitMeshes);
            int[] expectedOrder = Enumerable.Range(0, count).Reverse().ToArray();
            Assert.Equal(expectedOrder, bitOrder);

            // Unused vertex with huge / NaN coordinates must be ignored by ComputeBatchUnionMeanDegree
            DMesh3 a = Box(Vector3d.Zero, 1, 1);
            DMesh3 b = Box(new Vector3d(1, 0, 0), 1, 1);
            a.AppendVertex(new Vector3d(double.NaN, 1e300, double.PositiveInfinity));
            Assert.Equal(1.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { a, b, new DMesh3(), null }));

            // All-zero coordinates returns 0.0 safely
            var zero = new DMesh3();
            int v0 = zero.AppendVertex(Vector3d.Zero), v1 = zero.AppendVertex(Vector3d.Zero), v2 = zero.AppendVertex(Vector3d.Zero);
            zero.AppendTriangle(v0, v1, v2);
            Assert.Equal(0.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { zero, new DMesh3(zero) }));
        }

        [Fact]
        public void BatchUnion_MeanDegree_And_MortonOrder_EdgeCases_And_Scale2kBitIdentity()
        {
            Assert.Equal(0.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(null));
            Assert.Equal(0.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new List<DMesh3>()));
            Assert.Equal(0.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { Box(Vector3d.Zero, 1, 1) }));

            // Non-finite coordinate in x, y, or z returns 0 safely
            foreach (Vector3d badPos in new[] { new Vector3d(double.NaN, 0, 0), new Vector3d(0, double.NaN, 0), new Vector3d(0, 0, double.PositiveInfinity) }) {
                DMesh3 nanMesh = Box(Vector3d.Zero, 1, 1);
                nanMesh.SetVertex(0, badPos);
                Assert.Equal(0.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { nanMesh, Box(Vector3d.Zero, 1, 1) }));
            }

            // Disjoint vs overlapping pair
            Assert.Equal(0.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { Box(Vector3d.Zero, 1, 1), Box(new Vector3d(5, 0, 0), 1, 1) }));
            Assert.Equal(1.0, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new[] { Box(Vector3d.Zero, 1, 1), Box(new Vector3d(1, 0, 0), 1, 1) }));

            // Morton ordering: 0/1 elements, planar, tie-break by original index
            Assert.Empty(SolidBooleanPipeline.MortonOrderIndices(new List<DMesh3>()));
            Assert.Equal(new[] { 0 }, SolidBooleanPipeline.MortonOrderIndices(new[] { Box(Vector3d.Zero, 1, 1) }));
            var identical = new[] { Box(Vector3d.Zero, 1, 1), Box(Vector3d.Zero, 1, 1), Box(Vector3d.Zero, 1, 1) };
            Assert.Equal(new[] { 0, 1, 2 }, SolidBooleanPipeline.MortonOrderIndices(identical));

            // 2^k scale bit-identity across extreme powers of two (2^-100 .. 2^100)
            List<DMesh3> dense = BatchDenseBoxes(24, 42, sub: 1);
            double degRef = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(dense);
            int[] mortonRef = SolidBooleanPipeline.MortonOrderIndices(dense);
            long degRefBits = BitConverter.DoubleToInt64Bits(degRef);

            foreach (int exp in new[] { -100, -20, -5, 5, 20, 100 }) {
                double scale = ExactPoint3.ScaleB(1.0, exp);
                var scaled = dense.Select(m => {
                    var c = new DMesh3(m);
                    foreach (int vid in c.VertexIndices()) {
                        Vector3d p = c.GetVertex(vid);
                        c.SetVertex(vid, new Vector3d(p.x * scale, p.y * scale, p.z * scale));
                    }
                    return c;
                }).ToList();
                double degScaled = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(scaled);
                int[] mortonScaled = SolidBooleanPipeline.MortonOrderIndices(scaled);
                Assert.Equal(degRefBits, BitConverter.DoubleToInt64Bits(degScaled));
                Assert.Equal(mortonRef, mortonScaled);
            }

            // UTM offset preserves predictor classification (no PCA catastrophic cancellation)
            var utm = dense.Select(m => {
                var c = new DMesh3(m);
                MeshTransforms.Translate(c, new Vector3d(5_500_000.0, 3_800_000.0, 420.0));
                return c;
            }).ToList();
            double degUtm = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(utm);
            Assert.True(Math.Abs(degUtm - degRef) < 0.5, $"UTM degree {degUtm:F2} drifted from origin {degRef:F2}");
            Assert.True(degUtm >= SolidBooleanPipeline.BatchUnionMinMeanDegree);

            // Mixed-exponent outlier at 1e160 must NOT underflow local PCA or sphere distances of unit-scale rods
            List<DMesh3> rodsWithOutlier = BatchDiagRods(25, slices: 8);
            double degRodsOnly = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(rodsWithOutlier);
            rodsWithOutlier.Add(Box(new Vector3d(1e160, 0, 0), 1.0, 1));
            double degRodsWithOutlier = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(rodsWithOutlier);
            Assert.True(degRodsWithOutlier < SolidBooleanPipeline.BatchUnionMinMeanDegree,
                $"1e160 outlier broke local PCA prescaling: deg={degRodsWithOutlier:F2} (without outlier={degRodsOnly:F2})");
        }

        // ---- Predictor separation on Spike 4A-2-0 adversarial sparse & dense cases ----

        [Fact]
        public void BatchUnion_Predictor_SeparatesAdversarialSparseFromDenseWithClearMargin()
        {
            // Adversarial sparse cases MUST stay well below 11.0 (lattice_216 and diag_rods_144 defeated naive AABB/subbox)
            double degLattice216 = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(BatchLattice(6, edgeVerts: 3));
            double degDiagRods144 = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(BatchDiagRods(144, slices: 12));
            double degHelix192 = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(BatchHelix(192, edgeVerts: 3));
            double degDenseSpheres24 = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(BatchDenseSpheres(24, 104, edgeVerts: 5));

            Assert.True(degLattice216 < 6.0, $"lattice_216 meanDegree = {degLattice216:F2}, expected < 6.0 (threshold 11.0)");
            Assert.True(degDiagRods144 < 6.0, $"diag_rods_144 meanDegree = {degDiagRods144:F2}, expected < 6.0 (threshold 11.0)");
            Assert.True(degHelix192 < 4.0, $"helix_192 meanDegree = {degHelix192:F2}, expected < 4.0 (threshold 11.0)");
            Assert.True(degDenseSpheres24 < SolidBooleanPipeline.BatchUnionMinMeanDegree, $"dense104_24 meanDegree = {degDenseSpheres24:F2}, expected < 11.0");

            // Dense cases MUST stay above 11.0 (closest dense case in the 24-case suite is dense103_48 at 12.42)
            double degDenseBoxes24 = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(BatchDenseBoxes(24, 42, sub: 2));
            double degDenseSpheres48 = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(BatchDenseSpheres(48, 104, edgeVerts: 5));
            double degDenseCyls24 = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(BatchDenseCyls(24, 42, slices: 16));

            Assert.True(degDenseBoxes24 >= SolidBooleanPipeline.BatchUnionMinMeanDegree, $"dense_boxes_24 meanDegree = {degDenseBoxes24:F2}");
            Assert.True(degDenseSpheres48 >= SolidBooleanPipeline.BatchUnionMinMeanDegree, $"dense104_48 meanDegree = {degDenseSpheres48:F2}");
            Assert.True(degDenseCyls24 >= SolidBooleanPipeline.BatchUnionMinMeanDegree, $"dense_cyls_24 meanDegree = {degDenseCyls24:F2}");
        }

        [Fact]
        public void BatchUnion_Predictor_CrossTfmExactDegreesAndRoutes()
        {
            // Executed on both net10.0 and net48 (CI windows-latest): verifies that Auto routing and
            // Sphere ^ PCA-OBB meanDegree match the committed benchmark baseline with clear margin to 11.0.
            var expected = new (string name, Func<List<DMesh3>> make, double refDeg, bool expectBatched)[] {
                ("dense104_24",    () => BatchDenseSpheres(24, 104, edgeVerts: 5),  8.3333, false),
                ("dense103_48",    () => BatchDenseSpheres(48, 103, edgeVerts: 5), 12.4167, true),
                ("dense104_48",    () => BatchDenseSpheres(48, 104, edgeVerts: 5), 14.2500, true),
                ("dense_boxes_24", () => BatchDenseBoxes(24, 42, sub: 2),          17.0000, true),
                ("dense_cyls_24",  () => BatchDenseCyls(24, 42, slices: 16),       14.8333, true),
                ("helix_192",      () => BatchHelix(192, edgeVerts: 5),             2.7708, false),
                ("lattice_216",    () => BatchLattice(6, edgeVerts: 5),             5.0000, false),
                ("diag_rods_144",  () => BatchDiagRods(144, slices: 12),            5.0833, false),
            };
            foreach (var (name, make, refDeg, expectBatched) in expected) {
                List<DMesh3> meshes = make();
                double deg = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(meshes);
                bool routedBatched = meshes.Count >= SolidBooleanPipeline.BatchUnionMinInputs
                    && deg >= SolidBooleanPipeline.BatchUnionMinMeanDegree;
                Assert.Equal(expectBatched, routedBatched);
                Assert.True(Math.Abs(deg - refDeg) < 0.1,
                    $"[{name}] meanDegree={deg:F4} drifted from cross-TFM reference {refDeg:F4} (threshold 11.0)");
            }
        }

        // ---- Pipeline integration: Off, Auto, ForceBatched, validation ----

        [Fact]
        public void BatchUnion_InvalidEnumValue_ReturnsInvalidInput()
        {
            var p = new SolidBooleanPipeline(BatchOverlappingBoxChain(4), U) {
                BatchUnion = (SolidBooleanPipeline.BatchUnionModes)99
            };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, p.Status);
        }

        [Fact]
        public void BatchUnion_Off_HasNoBatchRouteStep_And_SmallAutoIsBitIdentical()
        {
            List<DMesh3> small = BatchDenseBoxes(6, 42, sub: 1);
            var off = new SolidBooleanPipeline(small, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off };
            Assert.True(off.Compute(), off.Error);
            AssertSolid(off);
            Assert.DoesNotContain(off.Report.Route, r => r.Name == "BatchUnion");

            // N < 24 in Auto stays single-pass bit-identically with no BatchUnion route step
            var auto = new SolidBooleanPipeline(small, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto };
            Assert.True(auto.Compute(), auto.Error);
            AssertSolid(auto);
            Assert.DoesNotContain(auto.Report.Route, r => r.Name == "BatchUnion");
            Assert.Equal("", Invariance.Difference(off.Result, auto.Result));
        }

        [Fact]
        public void BatchUnion_Auto_StaysSinglePassOnAdversarialSparseInputs()
        {
            foreach (List<DMesh3> sparse in new[] { BatchDiagRods(25, slices: 8), BatchHelix(26, edgeVerts: 3) }) {
                var off = new SolidBooleanPipeline(sparse, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off };
                Assert.True(off.Compute(), off.Error);
                AssertSolid(off);

                var auto = new SolidBooleanPipeline(sparse, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto };
                Assert.True(auto.Compute(), auto.Error);
                AssertSolid(auto);
                Assert.True(auto.Report.Clean, auto.Report.NotCleanReason);
                Assert.Contains(auto.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("stays single-pass"));
                Assert.Equal("", Invariance.Difference(off.Result, auto.Result));
            }
        }

        [Fact]
        public void BatchUnion_Auto_RoutesDense24InputsToBatchedTree_CleanAndMatchesVolume()
        {
            List<DMesh3> dense = BatchDenseBoxes(24, 42, sub: 1);
            var off = new SolidBooleanPipeline(dense, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off };
            Assert.True(off.Compute(), off.Error);
            AssertSolid(off);
            Assert.True(off.Report.Clean, off.Report.NotCleanReason);

            var auto = new SolidBooleanPipeline(dense, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto };
            Assert.True(auto.Compute(), auto.Error);
            AssertSolid(auto);
            Assert.True(auto.Report.Clean, auto.Report.NotCleanReason);
            Assert.Contains(auto.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));

            double vOff = Invariance.Volume(off.Result);
            double vAuto = Invariance.Volume(auto.Result);
            double relErr = Math.Abs(vAuto - vOff) / Math.Max(1.0, Math.Abs(vOff));
            Assert.True(relErr < 1e-9, $"Volume mismatch: off={vOff}, auto={vAuto}, relErr={relErr:E3}");
        }

        [Theory]
        [InlineData(2, false)]
        [InlineData(3, true)]
        [InlineData(4, true)]
        [InlineData(5, true)]
        [InlineData(17, true)]
        [InlineData(18, true)]
        public void BatchUnion_ForceBatched_AllTreeShapes_AreCleanAndMatchSinglePassVolume(int count, bool expectBatched)
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(count);
            var off = new SolidBooleanPipeline(meshes, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off };
            Assert.True(off.Compute(), off.Error);
            AssertSolid(off);

            var forced = new SolidBooleanPipeline(meshes, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched };
            Assert.True(forced.Compute(), forced.Error);
            AssertSolid(forced);
            Assert.True(forced.Report.Clean, forced.Report.NotCleanReason);

            if (expectBatched) {
                Assert.Contains(forced.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));
                double vOff = Invariance.Volume(off.Result);
                double vForced = Invariance.Volume(forced.Result);
                double relErr = Math.Abs(vForced - vOff) / Math.Max(1.0, Math.Abs(vOff));
                Assert.True(relErr < 1e-9, $"N={count}: off={vOff}, forced={vForced}, relErr={relErr:E3}");
            } else {
                Assert.DoesNotContain(forced.Report.Route, r => r.Name == "BatchUnion");
                Assert.Equal("", Invariance.Difference(off.Result, forced.Result));
            }
        }

        [Fact]
        public void BatchUnion_NonUnionOperations_IgnoreBatchUnion()
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(4);
            foreach (ExactMeshBoolean.Operations op in new[] { I, D }) {
                var off = new SolidBooleanPipeline(meshes, op) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off };
                Assert.True(off.Compute(), off.Error);

                var forced = new SolidBooleanPipeline(meshes, op) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched };
                Assert.True(forced.Compute(), forced.Error);
                Assert.DoesNotContain(forced.Report.Route, r => r.Name == "BatchUnion");
                Assert.Equal("", Invariance.Difference(off.Result, forced.Result));
            }
        }

        [Theory]
        [InlineData(3)]
        [InlineData(5)]
        public void BatchUnion_PreserveTriangleGroups_And_GroupOffsets_MatchSinglePassPerGroupAreas(int count)
        {
            var meshes = new List<DMesh3>(count);
            var offsets = new int[count];
            for (int i = 0; i < count; ++i) {
                meshes.Add(TaggedCube(i * 1.1, 0, 0, i * 1.1 + 2.0, 2.0, 2.0, 1));
                offsets[i] = (i + 1) * 100;
            }

            var off = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off,
                PreserveTriangleGroups = true,
                GroupOffsets = offsets
            };
            Assert.True(off.Compute(), off.Error);
            AssertSolid(off);

            var forced = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                PreserveTriangleGroups = true,
                GroupOffsets = offsets
            };
            Assert.True(forced.Compute(), forced.Error);
            AssertSolid(forced);
            Assert.True(forced.Result.HasTriangleGroups);
            Assert.Contains(forced.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));

            Dictionary<int, double> areasOff = GroupAreaMap(off.Result);
            Dictionary<int, double> areasForced = GroupAreaMap(forced.Result);
            Assert.Equal(areasOff.Keys.OrderBy(k => k), areasForced.Keys.OrderBy(k => k));
            foreach (KeyValuePair<int, double> kv in areasOff) {
                double diff = Math.Abs(areasForced[kv.Key] - kv.Value);
                Assert.True(diff < 1e-9 * Math.Max(1.0, kv.Value), $"Group {kv.Key} area mismatch: off={kv.Value}, forced={areasForced[kv.Key]}");
            }
        }

        [Fact]
        public void BatchUnion_TrackFaceProvenance_StaysSinglePassWithRouteStep()
        {
            var meshes = new List<DMesh3> {
                TaggedCube(0, 0, 0, 2, 2, 2, 10),
                TaggedCube(1, 0, 0, 3, 2, 2, 20),
                TaggedCube(2, 0, 0, 4, 2, 2, 30),
                TaggedCube(3, 0, 0, 5, 2, 2, 40)
            };
            var forced = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                PreserveTriangleGroups = true,
                TrackFaceProvenance = true
            };
            Assert.True(forced.Compute(), forced.Error);
            AssertSolid(forced);
            Assert.NotNull(forced.ResultProvenance);
            Assert.Contains(forced.Report.Route, r => r.Name == "BatchUnion" && r.Reason.Contains("TrackFaceProvenance") && r.Change.Contains("stays single-pass"));
        }

        [Fact]
        public void BatchUnion_StrictVerification_PassesOnBatchedTree()
        {
            List<DMesh3> dense = BatchDenseBoxes(24, 42, sub: 1);
            var p = new SolidBooleanPipeline(dense, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto,
                Verification = SolidBooleanPipeline.VerificationModes.Standard | SolidBooleanPipeline.VerificationModes.InputIntentGuard
            };
            Assert.True(p.Compute(), p.Error);
            AssertSolid(p);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
            Assert.Contains(p.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));
            Assert.Contains(p.Report.Route, r => r.Name == "Verification");
            Assert.True(p.Report.ExactVolumeMax >= p.Report.ExactVolumeMin && p.Report.ExactVolumeMin > 0);
            Assert.Equal(p.Report.ExactComponents, p.Report.RoundedComponents);
        }

        [Theory]
        [InlineData(3, 2)] // 3rd raw input merges directly into root merge
        [InlineData(4, 3)] // inside a leaf boolean
        public void BatchUnion_InsideOutInput_RefusedByDefault_AllowedWhenOptIn(int count, int flipIndex)
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(count);
            meshes[flipIndex].ReverseOrientation();

            var refused = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched
            };
            Assert.False(refused.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, refused.Status);
            Assert.True(refused.Report.InsideOutCells > 0);

            var allowed = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                AllowInsideOutInputs = true
            };
            Assert.True(allowed.Compute(), allowed.Error);
            Assert.True(allowed.Report.InsideOutCells > 0);
        }

        [Fact]
        public void BatchUnion_OpenInputWithAutoRepair_FallsBackCleanly()
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(4);
            // Delete one triangle from mesh 0 so it is open
            meshes[0].RemoveTriangle(meshes[0].TriangleIndices().First());

            var p = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepair
            };
            Assert.True(p.Compute(), p.Error);
            AssertSolid(p);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
            Assert.Contains(p.Report.RepairedInputs, r => r.Index == 0);
        }

        [Theory]
        [InlineData(1)] // cancel inside leaf #1 (reaches leaf cancellation)
        [InlineData(2)] // cancel inside leaf #2 (reaches second-leaf cancellation)
        [InlineData(3)] // cancel inside root merge (reaches merge cancellation)
        public void BatchUnion_CancelledInsideRunBatchUnion_ReturnsCancelled(int cancelOnCall)
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(4); // 2 leaves + 1 root merge = 3 boolean calls
            using (var cts = new CancellationTokenSource()) {
                int calls = 0;
                var p = new SolidBooleanPipeline(meshes, U) {
                    BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                    Cancellation = cts.Token,
                    ConfigureBoolean = b => {
                        calls++;
                        if (calls == cancelOnCall) {
                            cts.Cancel();
                            b.Cancellation = cts.Token;
                        }
                    }
                };
                Assert.False(p.Compute());
                Assert.Equal(SolidBooleanPipeline.PipelineStatus.Cancelled, p.Status);
                Assert.Equal(cancelOnCall, calls);
            }
        }

        [Theory]
        [InlineData(false)] // closed mesh marked Sheet in Union
        [InlineData(true)]  // open mesh marked Sheet in Union
        public void BatchUnion_InputRolesSheetInUnion_RefusesLikeSinglePass(bool openSheet)
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(3);
            if (openSheet)
                meshes[2].RemoveTriangle(meshes[2].TriangleIndices().First());
            var roles = new List<ExactMeshBoolean.InputRole> {
                ExactMeshBoolean.InputRole.Solid,
                ExactMeshBoolean.InputRole.Solid,
                ExactMeshBoolean.InputRole.Sheet
            };

            var off = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off,
                InputRoles = roles
            };
            Assert.False(off.Compute());

            var forced = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                InputRoles = roles
            };
            Assert.False(forced.Compute());
            Assert.Equal(off.Status, forced.Status);
            Assert.Equal(off.BooleanStatus, forced.BooleanStatus);
            Assert.Equal(off.SheetReason, forced.SheetReason);
            Assert.Equal(ExactMeshBoolean.SheetRefusal.InUnion, forced.SheetReason);
        }

        [Fact]
        public void BatchUnion_InputRolesInvalidEnum_RefusesWithInvalidInput()
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(3);
            var forced = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                InputRoles = new List<ExactMeshBoolean.InputRole> {
                    ExactMeshBoolean.InputRole.Solid,
                    ExactMeshBoolean.InputRole.Solid,
                    (ExactMeshBoolean.InputRole)42
                }
            };
            Assert.False(forced.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, forced.Status);
        }

        [Theory]
        [InlineData(1)] // budget exceeded in leaf
        [InlineData(3)] // budget exceeded in root merge
        public void BatchUnion_BooleanFailed_PropagatesFromLeafAndMerge(int failOnCall)
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(4); // 2 leaves + 1 root merge
            int calls = 0;
            var p = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                ConfigureBoolean = b => {
                    calls++;
                    if (calls == failOnCall)
                        b.MaxPieces = 1;
                }
            };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.BooleanFailed, p.Status);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.BudgetExceeded, p.BooleanStatus);
            Assert.Equal(failOnCall, calls);
        }

        [Fact]
        public void BatchUnion_LeafRoundingWithStandardVerification_AggregatesAndPasses()
        {
            // Rotated overlapping spheres guarantee rounding runs on both leaves and root merge,
            // exercising RoundingVolume, ExactQuantities, TopologyPreservation, and NoInventedSurface together.
            var meshes = new List<DMesh3> {
                Sphere(new Vector3d(0.0, 0.0, 0.0), 1.0, 8),
                Sphere(new Vector3d(1.1, 0.13, 0.07), 1.0, 8),
                Sphere(new Vector3d(2.2, -0.11, 0.09), 1.0, 8),
                Sphere(new Vector3d(3.3, 0.08, -0.12), 1.0, 8)
            };
            var p = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.Standard
            };
            Assert.True(p.Compute(), p.Error);
            AssertSolid(p);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
            Assert.Contains(p.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));
            Assert.Contains(p.Report.Route, r => r.Name == "Verification");
            Assert.True(p.Report.RoundingVolumeBefore > 0 && p.Report.RoundingVolumeAfter > 0);
            Assert.True(p.Report.ExactVolumeMin > 0 && p.Report.ExactVolumeMax >= p.Report.ExactVolumeMin);
            Assert.Equal(p.Report.ExactComponents, p.Report.RoundedComponents);
        }

        // ---- Mandatory CLAUDE.md invariance (Similarity.All), reuse, and determinism tests ----

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void BatchUnion_Auto_SimilarityAll_BitIdenticalOnPow2AndCleanAcrossAllFrames(string name)
        {
            Similarity s = Similarity.ByName(name);
            List<DMesh3> baseInputs = BatchDenseBoxes(24, 42, sub: 1);

            var reference = new SolidBooleanPipeline(baseInputs, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto
            };
            Assert.True(reference.Compute(), reference.Error);
            AssertSolid(reference);
            Assert.True(reference.Report.Clean, reference.Report.NotCleanReason);
            Assert.Contains(reference.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));

            List<DMesh3> transformed = baseInputs.Select(m => Invariance.Transformed(m, s)).ToList();
            var run = new SolidBooleanPipeline(transformed, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto
            };
            Assert.True(run.Compute(), $"[{name}] {run.Error}");
            AssertSolid(run);
            Assert.True(run.Report.Clean, $"[{name}] {run.Report.NotCleanReason}");
            Assert.Contains(run.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));

            if (s.IsExact) {
                // Bit-identical result mesh and route strings on all 2^k scales
                Assert.Equal("", Invariance.Difference(Invariance.Transformed(reference.Result, s), run.Result));
                Assert.Equal(reference.Report.Route.Count, run.Report.Route.Count);
                for (int i = 0; i < reference.Report.Route.Count; ++i) {
                    Assert.Equal(reference.Report.Route[i].Name, run.Report.Route[i].Name);
                    Assert.Equal(reference.Report.Route[i].Reason, run.Report.Route[i].Reason);
                    Assert.Equal(reference.Report.Route[i].Change, run.Report.Route[i].Change);
                }
            } else {
                double expectedVol = Invariance.Volume(reference.Result) * s.Scale * s.Scale * s.Scale;
                double actualVol = Invariance.Volume(run.Result);
                double relErr = Math.Abs(actualVol - expectedVol) / Math.Max(1e-30, Math.Abs(expectedVol));
                Assert.True(relErr < 1e-5, $"[{name}] Volume mismatch: expected={expectedVol}, actual={actualVol}, relErr={relErr:E3}");
            }
        }

        [Fact]
        public void BatchUnion_Reuse_ResetsStateAcrossModeToggles()
        {
            List<DMesh3> dense = BatchDenseBoxes(24, 42, sub: 1);
            var p = new SolidBooleanPipeline(dense, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off };

            Assert.True(p.Compute(), p.Error);
            DMesh3 firstOff = new DMesh3(p.Result);
            Assert.DoesNotContain(p.Report.Route, r => r.Name == "BatchUnion");

            p.BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched;
            Assert.True(p.Compute(), p.Error);
            AssertSolid(p);
            Assert.Contains(p.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));

            p.BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto;
            Assert.True(p.Compute(), p.Error);
            AssertSolid(p);
            Assert.Contains(p.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));

            p.BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off;
            Assert.True(p.Compute(), p.Error);
            AssertSolid(p);
            Assert.DoesNotContain(p.Report.Route, r => r.Name == "BatchUnion");
            Assert.Equal("", Invariance.Difference(firstOff, p.Result));
        }

        [Fact]
        public void BatchUnion_Determinism_SerialMatchesParallelBitIdentically()
        {
            List<DMesh3> dense = BatchDenseBoxes(24, 42, sub: 1);

            var parallel = new SolidBooleanPipeline(dense, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto
            };
            Assert.True(parallel.Compute(), parallel.Error);
            AssertSolid(parallel);

            var serial = new SolidBooleanPipeline(dense, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto,
                ConfigureBoolean = b => b.ArrangementSingleShard = true
            };
            Assert.True(serial.Compute(), serial.Error);
            AssertSolid(serial);

            Assert.Equal("", Invariance.Difference(parallel.Result, serial.Result));
            Assert.Equal(parallel.Report.Route.Count, serial.Report.Route.Count);
            for (int i = 0; i < parallel.Report.Route.Count; ++i) {
                Assert.Equal(parallel.Report.Route[i].Name, serial.Report.Route[i].Name);
                Assert.Equal(parallel.Report.Route[i].Reason, serial.Report.Route[i].Reason);
                Assert.Equal(parallel.Report.Route[i].Change, serial.Report.Route[i].Change);
            }
        }

        [Theory]
        [InlineData(3, 2)] // 3rd raw input in root merge
        [InlineData(4, 1)] // inside leaf
        public void BatchUnion_InputIntentGuard_FlagsWindingOutsideZeroOneInput(int count, int badIndex)
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(count);
            // Make meshes[badIndex] contain a second nested outward box (winding number 2 inside cavity)
            DMesh3 nested = Box(meshes[badIndex].CachedBounds.Center, 0.3, 1);
            var combined = new DMesh3(meshes[badIndex]);
            MeshEditor.Append(combined, nested);
            meshes[badIndex] = combined;

            var p = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.InputIntentGuard
            };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.VerificationFailed, p.Status);
            Assert.Contains(badIndex, p.Report.InputsWithWindingOutsideZeroOne);
        }

        [Fact]
        public void BatchUnion_NonFiniteInput_ReturnsInvalidInput()
        {
            List<DMesh3> meshes = BatchOverlappingBoxChain(4);
            DMesh3 bad = Box(Vector3d.Zero, 1, 1);
            bad.SetVertex(0, new Vector3d(double.NaN, 0, 0));
            meshes[2] = bad;

            var p = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched
            };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, p.Status);
        }

        static DMesh3 RotatedSphere(Vector3d center, double radius, Quaterniond rot, int edgeVerts = 5)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube { EdgeVertices = edgeVerts, Radius = radius }.Generate().MakeDMesh();
            MeshTransforms.Rotate(m, Vector3d.Zero, rot);
            MeshTransforms.Translate(m, center);
            return m;
        }

        [Fact]
        public void BatchUnion_LeafExactQuantitiesDrift_RefusesWithVerificationFailed()
        {
            // Leaf 1: canonical thin-plates union whose rounding moves 0.71 % of volume (> default MaxRoundingVolumeChange 0.001).
            // Leaf 2: two large clean cubes far away so the root merge is disjoint (zero rounding at root!).
            // Per-leaf ExactQuantities must catch Leaf 1's drift and refuse with VerificationFailed naming "batch leaf".
            List<DMesh3> plates = RoundingThinVolumeTests.ThinPlates(
                RoundingThinVolumeTests.TA, RoundingThinVolumeTests.E, RoundingThinVolumeTests.Dz);
            DMesh3 bigA = Box(new Vector3d(100, 100, 100), 2.0, 1);
            DMesh3 bigB = Box(new Vector3d(101, 100, 100), 2.0, 1);

            var p = new SolidBooleanPipeline(new List<DMesh3> { plates[0], plates[1], bigA, bigB }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.ExactQuantities
            };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.VerificationFailed, p.Status);
            Assert.Null(p.Result);
            Assert.Contains("batch leaf", p.Error);
        }

        [Fact]
        public void BatchUnion_LeafThinComponentsKept_IsSummedIntoReport()
        {
            // Leaf 1: canonical thin CAD layers whose union triggers RoundingNotClean with OnlyThinComponents (ScaleDisparity > 0).
            // Leaf 2: two clean cubes far away so the root merge is disjoint (zero rounding at root!).
            List<DMesh3> layers = SolidBooleanPipelineThinSolidTests.Layers();
            var leafCheck = new SolidBooleanPipeline(layers, U);
            Assert.True(leafCheck.Compute(), leafCheck.Error);
            Assert.True(leafCheck.Report.ThinComponentsKept > 0, "leaf fixture should trigger ScaleDisparity / ThinComponentsKept");

            Vector3d shift = layers[0].CachedBounds.Center + new Vector3d(500, 500, 0);
            DMesh3 farA = Box(shift, 10.0, 1);
            DMesh3 farB = Box(shift + new Vector3d(5, 0, 0), 10.0, 1);
            var batched = new SolidBooleanPipeline(new List<DMesh3> { layers[0], layers[1], farA, farB }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched
            };
            Assert.True(batched.Compute(), batched.Error);
            AssertSolid(batched);
            Assert.Equal(leafCheck.Report.ThinComponentsKept, batched.Report.ThinComponentsKept);
        }

        [Fact]
        public void BatchUnion_18RotatedSpheres_StrictVerification_MultiLevelRoundingPasses()
        {
            // 18 overlapping rotated spheres -> ForceBatched uses groupSize=16 (leaves of 16 and 2 -> 2 leaves + 1 root merge),
            // forcing SafeRounding across both leaf level and root merge level under Verification = Strict.
            var rng = new Random(2026);
            var spheres = new List<DMesh3>(18);
            var centers = new List<Vector3d> { Vector3d.Zero };
            for (int i = 0; i < 18; ++i) {
                Vector3d c;
                if (i == 0) {
                    c = Vector3d.Zero;
                } else {
                    Vector3d anchor = centers[rng.Next(centers.Count)];
                    double u = 2.0 * rng.NextDouble() - 1.0;
                    double phi = 2.0 * Math.PI * rng.NextDouble();
                    double s = Math.Sqrt(1.0 - u * u);
                    c = anchor + new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), u) * (0.85 + 0.35 * rng.NextDouble());
                    centers.Add(c);
                }
                double u1 = rng.NextDouble(), u2 = rng.NextDouble() * 2.0 * Math.PI, u3 = rng.NextDouble() * 2.0 * Math.PI;
                var q = new Quaterniond(Math.Sqrt(1 - u1) * Math.Sin(u2), Math.Sqrt(1 - u1) * Math.Cos(u2), Math.Sqrt(u1) * Math.Sin(u3), Math.Sqrt(u1) * Math.Cos(u3));
                q.Normalize();
                spheres.Add(RotatedSphere(c, 0.8 + 0.15 * (i % 3), q, edgeVerts: 4));
            }

            var single = new SolidBooleanPipeline(spheres, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off,
                Verification = SolidBooleanPipeline.VerificationModes.NoInventedSurface
            };
            Assert.True(single.Compute(), single.Status + ": " + single.Error);

            var p = new SolidBooleanPipeline(spheres, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.Standard | SolidBooleanPipeline.VerificationModes.InputIntentGuard
            };
            Assert.True(p.Compute(), p.Status + ": " + p.Error);
            AssertSolid(p);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
            Assert.Contains(p.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("2 leaves, 1 merges"));
            Assert.Contains(p.Report.Route, r => r.Name == "Verification" && r.Change.Contains("passed"));
            Assert.True(p.Report.ExactVolumeMin > 0 && p.Report.ExactVolumeMax >= p.Report.ExactVolumeMin);
            Assert.Equal(p.Report.ExactComponents, p.Report.RoundedComponents);
            // Multi-level rounding bound sums leaf max + root merge max, strictly exceeding a single-pass bound
            Assert.True(single.Report.InventedSurfaceTolerance > 0);
            Assert.True(p.Report.InventedSurfaceTolerance > 1.5 * single.Report.InventedSurfaceTolerance,
                $"Expected multi-level InventedSurfaceTolerance ({p.Report.InventedSurfaceTolerance:G6}) > 1.5 * single-pass ({single.Report.InventedSurfaceTolerance:G6})");
        }

        [Fact]
        public void BatchUnion_LeafOnlyRoundingRemoved_RootTopologyMatchesStrict()
        {
            // Leaf 1 unions a large rotated box (with an appended 1e-8-scale rotated micro-box component) with another rotated box
            // so Leaf 1's rounding removes the micro-component (RoundingRemoved.Count > 0), while Leaf 2 and the disjoint root merge remove 0.
            // Exercises batchRootRoundingRemoved vs Report.RoundingRemoved.Count in TopologyPreservation.
            Quaterniond q1 = Quaterniond.AxisAngleD(new Vector3d(0.3, 0.5, 0.81).Normalized, 23);
            DMesh3 bigRot = Box(Vector3d.Zero, 10.0, 1);
            MeshTransforms.Rotate(bigRot, Vector3d.Zero, q1);
            // Disjoint 1e-8 rotated micro-box component appended to bigRot so Leaf 1's rounding collapses and removes it
            DMesh3 microA = Box(new Vector3d(12, 0, 0), 1e-8, 1);
            MeshTransforms.Rotate(microA, new Vector3d(12, 0, 0), q1);
            DMesh3 leafPairA = new DMesh3(bigRot);
            MeshEditor.Append(leafPairA, microA);
            DMesh3 leafPairB = Box(new Vector3d(1.5, 0.2, -0.3), 8.0, 1);
            MeshTransforms.Rotate(leafPairB, Vector3d.Zero, Quaterniond.AxisAngleD(new Vector3d(-0.6, 0.4, 0.7).Normalized, 31));

            // Confirm the 2-mesh leaf removes the micro-component during rounding
            var leafOnly = new SolidBooleanPipeline(new List<DMesh3> { leafPairA, leafPairB }, U) {
                Verification = SolidBooleanPipeline.VerificationModes.TopologyPreservation
            };
            Assert.True(leafOnly.Compute(), leafOnly.Status + ": " + leafOnly.Error);
            Assert.NotEmpty(leafOnly.Report.RoundingRemoved);

            DMesh3 farA = Box(new Vector3d(200, 0, 0), 2.0, 1);
            DMesh3 farB = Box(new Vector3d(201, 0, 0), 2.0, 1);
            var batched = new SolidBooleanPipeline(new List<DMesh3> { leafPairA, leafPairB, farA, farB }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.Standard | SolidBooleanPipeline.VerificationModes.InputIntentGuard
            };
            Assert.True(batched.Compute(), batched.Status + ": " + batched.Error);
            AssertSolid(batched);
            Assert.NotEmpty(batched.Report.RoundingRemoved);
            Assert.Equal(batched.Report.ExactComponents, batched.Report.RoundedComponents);
        }

        [Fact]
        public void BatchUnion_Predictor_SweepAndPrune_MatchesUtmCenteringBruteForceAndScalesFast()
        {
            // 1. UTM-offset local centering: overlapping rotated elongated boxes translated by UTM offset produce identical non-zero degree
            var originBoxes = new List<DMesh3>(16);
            var utmBoxes = new List<DMesh3>(16);
            Vector3d utm = new Vector3d(632117.25, 5712043.5, 113.75);
            Quaterniond q = Quaterniond.AxisAngleD(new Vector3d(0.4, 0.6, 0.69).Normalized, 37);
            for (int i = 0; i < 16; ++i) {
                DMesh3 b = new GridBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(2.0, 0.40, 0.15)), EdgeVertices = 2 }.Generate().MakeDMesh();
                MeshTransforms.Rotate(b, Vector3d.Zero, q);
                MeshTransforms.Translate(b, new Vector3d(0, i * 0.23, 0));
                originBoxes.Add(b);
                DMesh3 bu = new DMesh3(b);
                MeshTransforms.Translate(bu, utm);
                utmBoxes.Add(bu);
            }
            double degOrigin = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(originBoxes);
            double degUtm = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(utmBoxes);
            Assert.True(degOrigin > 1.0 && degOrigin < 15.0, $"UTM fixture should have partial non-zero overlap, got {degOrigin}");
            Assert.Equal(degOrigin, degUtm);

            // 2. Sweep-and-Prune parity vs exhaustive O(N^2) pairwise checks on mixed clusters, touching/identical-Min boxes, and zero-span coplanar centers
            var mixed = new List<DMesh3> {
                Box(new Vector3d(0, 0, 0), 1.0, 1),
                Box(new Vector3d(0, 0, 0), 1.0, 1),   // identical Min & Max
                Box(new Vector3d(1, 0, 0), 1.0, 1),   // boundary-touching on X
                Box(new Vector3d(0.5, 0.2, 0), 1.0, 1),
                Box(new Vector3d(5, 0, 0), 1.0, 1),
                Box(new Vector3d(5.2, 0, 0), 1.0, 1),
                Box(new Vector3d(5.4, 0, 0), 1.0, 1),
                Box(new Vector3d(20, 0, 0), 1.0, 1)
            };
            // Rotate a few to exercise non-symmetric OBB pair normalization (u < v)
            MeshTransforms.Rotate(mixed[3], mixed[3].CachedBounds.Center, Quaterniond.AxisAngleD(new Vector3d(1, 2, 3).Normalized, 29));
            MeshTransforms.Rotate(mixed[5], mixed[5].CachedBounds.Center, Quaterniond.AxisAngleD(new Vector3d(-2, 1, 1).Normalized, 41));
            int bruteHits = 0;
            for (int i = 0; i < mixed.Count; ++i) {
                for (int j = i + 1; j < mixed.Count; ++j) {
                    if (SolidBooleanPipeline.ComputeBatchUnionMeanDegree(new List<DMesh3> { mixed[i], mixed[j] }) > 0.0)
                        bruteHits += 2;
                }
            }
            double expectedDeg = (double)bruteHits / mixed.Count;
            Assert.True(expectedDeg > 0.0);
            Assert.Equal(expectedDeg, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(mixed));
            // 2^k scaling bit-identity on Sweep-and-Prune
            var scaledLarge = mixed.Select(m => Invariance.Transformed(m, Similarity.Pow2Large)).ToList();
            var scaledSmall = mixed.Select(m => Invariance.Transformed(m, Similarity.Pow2Small)).ToList();
            Assert.Equal(expectedDeg, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(scaledLarge));
            Assert.Equal(expectedDeg, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(scaledSmall));

            // 3. Sweep-and-Prune performance on 2,000 sparse boxes with local pairs (must stay fast)
            var sparse = new List<DMesh3>(2000);
            for (int i = 0; i < 2000; ++i)
                sparse.Add(Box(new Vector3d(i * 3.0, (i % 7) * 2.5, (i % 5) * 2.5), 1.0, 1));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double degSparse = SolidBooleanPipeline.ComputeBatchUnionMeanDegree(sparse);
            sw.Stop();
            Assert.Equal(0.0, degSparse);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Sweep-and-Prune took {sw.ElapsedMilliseconds} ms on 2000 boxes");
        }

        [Fact]
        public void BatchUnion_MortonTieBreak_IdenticalCentersPreserveOriginalOrder()
        {
            // Two boxes with identical center (0, 0, 0) plus an anchor box at (10, 10, 10)
            var meshes = new List<DMesh3> {
                Box(Vector3d.Zero, 1.0, 1),
                Box(Vector3d.Zero, 2.0, 1),
                Box(new Vector3d(10, 10, 10), 1.0, 1)
            };
            int[] order = SolidBooleanPipeline.MortonOrderIndices(meshes);
            Assert.Equal(new[] { 0, 1, 2 }, order);
        }

        [Fact]
        public void BatchUnion_Reuse_TwoForceBatchedRunsAndRecoveryAfterVerificationFailed_AreClean()
        {
            List<DMesh3> dense = BatchDenseBoxes(10, 77, sub: 1);
            var p = new SolidBooleanPipeline(dense, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.Standard | SolidBooleanPipeline.VerificationModes.InputIntentGuard
            };
            Assert.True(p.Compute(), p.Error);
            DMesh3 first = new DMesh3(p.Result);
            double vMin1 = p.Report.ExactVolumeMin, vMax1 = p.Report.ExactVolumeMax;
            int comp1 = p.Report.RoundedComponents, thin1 = p.Report.ThinComponentsKept, route1 = p.Report.Route.Count;

            Assert.True(p.Compute(), p.Error);
            Assert.Equal("", Invariance.Difference(first, p.Result));
            Assert.Equal(vMin1, p.Report.ExactVolumeMin);
            Assert.Equal(vMax1, p.Report.ExactVolumeMax);
            Assert.Equal(comp1, p.Report.RoundedComponents);
            Assert.Equal(thin1, p.Report.ThinComponentsKept);
            Assert.Equal(route1, p.Report.Route.Count);

            // Reuse after a VerificationFailed batched leaf drift: relaxing MaxRoundingVolumeChange must succeed with no leaked failure state
            List<DMesh3> plates = RoundingThinVolumeTests.ThinPlates(
                RoundingThinVolumeTests.TA, RoundingThinVolumeTests.E, RoundingThinVolumeTests.Dz);
            var failThenPass = new SolidBooleanPipeline(new List<DMesh3> {
                plates[0], plates[1],
                Box(new Vector3d(100, 100, 100), 2.0, 1),
                Box(new Vector3d(101, 100, 100), 2.0, 1)
            }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.ExactQuantities
            };
            Assert.False(failThenPass.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.VerificationFailed, failThenPass.Status);

            failThenPass.MaxRoundingVolumeChange = 0.05;
            Assert.True(failThenPass.Compute(), failThenPass.Status + ": " + failThenPass.Error);
            AssertSolid(failThenPass);
            Assert.Equal(0, failThenPass.Report.ThinComponentsKept);
        }

        [Fact]
        public void BatchUnion_ConfigureBooleanPerInputArrays_DoNotBreakLeavesOrSubtreeMerges()
        {
            var meshes = new List<DMesh3> {
                TaggedCube(0, 0, 0, 2, 2, 2, 1),
                TaggedCube(1, 0, 0, 3, 2, 2, 2),
                TaggedCube(2, 0, 0, 4, 2, 2, 3),
                TaggedCube(3, 0, 0, 5, 2, 2, 4)
            };
            var reference = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off,
                PreserveTriangleGroups = true,
                GroupOffsets = new[] { 0, 10, 20, 30 }
            };
            Assert.True(reference.Compute(), reference.Error);
            var expectedGroups = new HashSet<int>(reference.Result.TriangleIndices().Select(t => reference.Result.GetTriangleGroup(t)));
            Assert.Equal(new HashSet<int> { 1, 12, 23, 34 }, expectedGroups);

            var p = new SolidBooleanPipeline(meshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                PreserveTriangleGroups = true,
                GroupOffsets = new[] { 0, 10, 20, 30 },
                // Simulate a caller callback written for single-pass that sets full-length per-input arrays
                ConfigureBoolean = op => {
                    op.GroupOffsets = new[] { 99, 88, 77, 66 };
                    op.Roles = new List<ExactMeshBoolean.InputRole> {
                        ExactMeshBoolean.InputRole.Solid, ExactMeshBoolean.InputRole.Solid,
                        ExactMeshBoolean.InputRole.Solid, ExactMeshBoolean.InputRole.Solid
                    };
                    op.TrackFaceProvenance = true;
                }
            };
            Assert.True(p.Compute(), p.Status + ": " + p.Error);
            AssertSolid(p);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
            Assert.True(p.Result.HasTriangleGroups);
            var actualGroups = new HashSet<int>(p.Result.TriangleIndices().Select(t => p.Result.GetTriangleGroup(t)));
            Assert.Equal(expectedGroups, actualGroups);
        }

        [Fact]
        public void BatchUnion_InsideOutAdvice_MergeSubtreeSlot0_DoesNotBlameRawRightInput()
        {
            // Direct check of InsideOutAdvice startIndex:
            // When slot 0 is a merged subtree with cells[0] > 0 and slot 1 is raw input 2 (which was repaired so InsideOutAdvice
            // names "input 2" whenever an inside-out slot maps to 2):
            // - old bug (active = { 2, 2 }, startIndex = 0) wrongly blames "input 2";
            // - fixed call (active = { -1, 2 }, startIndex = 1) does NOT blame "input 2".
            var repaired = new List<SolidBooleanInputRepair> {
                new SolidBooleanInputRepair { Index = 2, Method = "MeshAutoRepair" }
            };

            DMesh3 flipA = Box(Vector3d.Zero, 1.0, 1);
            flipA.ReverseOrientation();
            DMesh3 goodB = Box(new Vector3d(5, 0, 0), 1.0, 1);
            var opSlot0Bad = new ExactMeshBoolean(new List<DMesh3> { flipA, goodB }, U) {
                CountInsideOutCells = true,
                Orientation = ExactMeshBoolean.OrientationModes.Refuse
            };
            Assert.True(opSlot0Bad.Compute(), opSlot0Bad.Error);
            Assert.True(opSlot0Bad.InsideOutCellsOfInput[0] > 0);
            Assert.Equal(0, opSlot0Bad.InsideOutCellsOfInput[1]);

            string oldBugAdvice = SolidBooleanPipeline.InsideOutAdvice(opSlot0Bad, new List<int> { 2, 2 }, repaired, startIndex: 0);
            Assert.Contains("input 2", oldBugAdvice);
            string fixedAdvice = SolidBooleanPipeline.InsideOutAdvice(opSlot0Bad, new List<int> { -1, 2 }, repaired, startIndex: 1);
            Assert.DoesNotContain("input 2", fixedAdvice);

            // Conversely, when raw input 2 on slot 1 IS inside-out, startIndex = 1 still reports "input 2"
            var opSlot1Bad = new ExactMeshBoolean(new List<DMesh3> { goodB, flipA }, U) {
                CountInsideOutCells = true,
                Orientation = ExactMeshBoolean.OrientationModes.Refuse
            };
            Assert.True(opSlot1Bad.Compute(), opSlot1Bad.Error);
            Assert.Equal(0, opSlot1Bad.InsideOutCellsOfInput[0]);
            Assert.True(opSlot1Bad.InsideOutCellsOfInput[1] > 0);
            string slot1Advice = SolidBooleanPipeline.InsideOutAdvice(opSlot1Bad, new List<int> { -1, 2 }, repaired, startIndex: 1);
            Assert.Contains("input 2", slot1Advice);
        }

        [Fact]
        public void BatchUnion_LeafExactQuantitiesThinAdjustment_PassesOnlyWithThinExplained()
        {
            // Leaf 1: two overlapping rotated 1x1x1e-11 thin plates whose exact intersection vertices round by ~1e-15..1e-12,
            // changing the thin result's volume by >> MaxRoundingVolumeChange (0.001) and >> floor (~1e-17).
            // Because the union is thinner than its own rounding length (~1.4e-5), thinExplained accounts for the full shift
            // so Leaf 1 passes ExactQuantities ONLY when rVol - thinExplained is used (kills mutant rVol - thinExplained -> rVol).
            Quaterniond q = Quaterniond.AxisAngleD(new Vector3d(0.3, 0.5, 0.81).Normalized, 23);
            DMesh3 plateA = new GridBox3Generator {
                Box = new Box3d(new Vector3d(0.0, 0.0, 0.0), new Vector3d(0.5, 0.5, 5e-12)),
                EdgeVertices = 2
            }.Generate().MakeDMesh();
            DMesh3 plateB = new GridBox3Generator {
                Box = new Box3d(new Vector3d(0.1, 0.1, 2e-12), new Vector3d(0.5, 0.5, 5e-12)),
                EdgeVertices = 2
            }.Generate().MakeDMesh();
            MeshTransforms.Rotate(plateA, Vector3d.Zero, q);
            MeshTransforms.Rotate(plateB, Vector3d.Zero, q);

            // Confirm single-leaf raw rounding change exceeds MaxRoundingVolumeChange (0.001) and floor
            var leafCheck = new SolidBooleanPipeline(new List<DMesh3> { plateA, plateB }, U) {
                Verification = SolidBooleanPipeline.VerificationModes.RoundingVolume | SolidBooleanPipeline.VerificationModes.ExactQuantities
            };
            Assert.True(leafCheck.Compute(), leafCheck.Status + ": " + leafCheck.Error);
            Assert.True(leafCheck.Report.RoundingVolumeChange > 1e-3,
                $"Expected raw thin leaf rounding change > 1e-3, got {leafCheck.Report.RoundingVolumeChange:E3}");

            DMesh3 farA = Box(new Vector3d(200, 0, 0), 0.1, 1);
            DMesh3 farB = Box(new Vector3d(200.05, 0, 0), 0.1, 1);

            var p = new SolidBooleanPipeline(new List<DMesh3> { plateA, plateB, farA, farB }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.ExactQuantities
            };
            Assert.True(p.Compute(), p.Status + ": " + p.Error);
            AssertSolid(p);
            Assert.Contains(p.Report.Route, r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered batches"));
        }

        [Fact]
        public void BatchUnion_LeafTopologyPreservationMismatch_RefusesWithVerificationFailed()
        {
            // Leaf 1 unions two overlapping cubes (exact: 1 genus-0 component, chi=2). Inject a clean genus-1 solid (chi=0)
            // as Leaf 1's post-rounding Result (simulating a silent rounding Euler-characteristic change with 0 RemovedComponentInfos)
            // while Leaf 2 and the disjoint root merge remain clean. Per-leaf TopologyPreservation must refuse with "batch leaf".
            var torusBuild = new SolidBooleanPipeline(
                new List<DMesh3> {
                    Box(Vector3d.Zero, 4.0, 1),
                    new GridBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.5, 5.0)), EdgeVertices = 2 }.Generate().MakeDMesh()
                },
                ExactMeshBoolean.Operations.Difference);
            Assert.True(torusBuild.Compute(), torusBuild.Error);
            DMesh3 genusOne = torusBuild.Result;
            var torusTopo = SolidBooleanPipeline.MeasureTopology(genusOne);
            Assert.Equal(1, torusTopo.Components);
            Assert.Equal(0, torusTopo.Euler);

            DMesh3 a = Box(Vector3d.Zero, 2.0, 1);
            DMesh3 b = Box(new Vector3d(1.0, 0, 0), 2.0, 1);
            DMesh3 farA = Box(new Vector3d(200, 0, 0), 2.0, 1);
            DMesh3 farB = Box(new Vector3d(201, 0, 0), 2.0, 1);

            var p = new SolidBooleanPipeline(new List<DMesh3> { a, b, farA, farB }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.TopologyPreservation,
                BatchOpObserverForTests = (op, label) => {
                    if (label == "batch leaf 1")
                        op.Result = new DMesh3(genusOne);
                }
            };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.VerificationFailed, p.Status);
            Assert.Null(p.Result);
            Assert.Contains("batch leaf 1", p.Error);
            Assert.Contains("Euler", p.Error);
        }
    }
}
