// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using g3;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Tests for the open-operand classification pass (#1047: open_pass / trace_open_winding,
    /// PieceSideCache per-piece side memo, LocalFrame fixed-width corner coordinates, Center.Prepared
    /// fixed-width centroid limbs, and local_side interiorSide short-circuit).
    /// </summary>
    public class ExactMeshBooleanTestsOpenPass
    {
        static DMesh3 OpenBox(Vector3d min, Vector3d max, int omitFace = 5)
        {
            var g = new TrivialBox3Generator {
                Box = new Box3d(0.5 * (min + max), 0.5 * (max - min)),
                NoSharedVertices = false
            };
            DMesh3 m = g.Generate().MakeDMesh();
            // omit one face (2 triangles) to make an open shell
            int removed = 0;
            var toRemove = new List<int>();
            foreach (int tid in m.TriangleIndices()) {
                if (removed >= 2) break;
                Vector3d n = m.GetTriNormal(tid);
                bool match =
                    (omitFace == 0 && n.x < -0.5) || (omitFace == 1 && n.x > 0.5) ||
                    (omitFace == 2 && n.y < -0.5) || (omitFace == 3 && n.y > 0.5) ||
                    (omitFace == 4 && n.z < -0.5) || (omitFace == 5 && n.z > 0.5);
                if (match) {
                    toRemove.Add(tid);
                    removed++;
                }
            }
            foreach (int tid in toRemove)
                m.RemoveTriangle(tid);
            return new DMesh3(m, true);
        }

        static DMesh3 OpenSheetGrid(double x0, double y0, double size, double z, int n, double tiltX = 0, double tiltY = 0)
        {
            var m = new DMesh3();
            int[,] v = new int[n + 1, n + 1];
            for (int iy = 0; iy <= n; ++iy)
                for (int ix = 0; ix <= n; ++ix) {
                    double x = x0 + size * ix / n;
                    double y = y0 + size * iy / n;
                    double zz = z + tiltX * x + tiltY * y + 0.03 * Math.Sin(ix + 1.3 * iy);
                    v[ix, iy] = m.AppendVertex(new Vector3d(x, y, zz));
                }
            for (int iy = 0; iy < n; ++iy)
                for (int ix = 0; ix < n; ++ix) {
                    m.AppendTriangle(v[ix, iy], v[ix + 1, iy], v[ix + 1, iy + 1]);
                    m.AppendTriangle(v[ix, iy], v[ix + 1, iy + 1], v[ix, iy + 1]);
                }
            return m;
        }

        static (DMesh3 a, DMesh3 b) OpenShellPair()
        {
            // Two intersecting open shells with multi-triangle patches and cross-triangle steps
            DMesh3 a = OpenBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2), omitFace: 5);
            MeshEditor.Append(a, OpenSheetGrid(-0.2, -0.2, 2.4, 0.8, 5, tiltX: 0.05, tiltY: -0.04));
            DMesh3 b = OpenBox(new Vector3d(0.6, 0.5, -0.3), new Vector3d(2.6, 2.4, 1.7), omitFace: 4);
            MeshEditor.Append(b, OpenSheetGrid(0.3, 0.2, 2.2, 1.0, 5, tiltX: -0.06, tiltY: 0.05));
            return (a, b);
        }

        static void AssertFiniteNonEmpty(DMesh3 m)
        {
            Assert.NotNull(m);
            Assert.True(m.TriangleCount > 0);
            foreach (int vid in m.VertexIndices()) {
                Vector3d p = m.GetVertex(vid);
                Assert.True(MathUtil.IsFinite(p.x) && MathUtil.IsFinite(p.y) && MathUtil.IsFinite(p.z), $"vertex {vid}: {p}");
            }
        }

        [Fact]
        public void PieceSideCache_PutGetGrowClearReuse()
        {
            var cache = new ExactMeshBoolean.PieceSideCache();
            Assert.Equal(16, cache.Capacity);

            var expected = new Dictionary<int, int>();
            var rng = new Random(1047);
            // Insert 200 distinct triangle indices (including 0 and large indices) to force multiple growths (16 -> 32 -> 64 -> 128 -> 512)
            int[] special = { 0, 1, 2, 15, 16, 17, 1024, 1000003, int.MaxValue - 1 };
            foreach (int ui in special) {
                int val = (ui % 3) - 1; // -1, 0, +1
                int got, slot;
                Assert.False(cache.TryGet(ui, out got, out slot));
                if (expected.Count % 2 == 0)
                    cache.PutAt(ui, val, slot);
                else
                    cache.Put(ui, val);
                expected[ui] = val;
            }
            for (int i = 0; i < 200; ++i) {
                int ui = rng.Next(0, 500000);
                if (expected.ContainsKey(ui))
                    continue;
                int val = rng.Next(-1, 2);
                int got, slot;
                Assert.False(cache.TryGet(ui, out got, out slot));
                cache.PutAt(ui, val, slot);
                expected[ui] = val;
            }
            Assert.True(cache.Capacity >= 256);

            foreach (var kv in expected) {
                int got, slot;
                Assert.True(cache.TryGet(kv.Key, out got, out slot));
                Assert.Equal(kv.Value, got);
            }
            // Non-present key misses
            int miss, missSlot;
            Assert.False(cache.TryGet(9999999, out miss, out missSlot));

            // Clear and reuse
            cache.Clear();
            foreach (var kv in expected) {
                int got, slot;
                Assert.False(cache.TryGet(kv.Key, out got, out slot));
            }
            cache.Put(42, -1);
            cache.Put(0, 0);
            cache.Put(7, 1);
            int s0, s1, s2, sl;
            Assert.True(cache.TryGet(42, out s0, out sl) && s0 == -1);
            Assert.True(cache.TryGet(0, out s1, out sl) && s1 == 0);
            Assert.True(cache.TryGet(7, out s2, out sl) && s2 == 1);
        }

        [Theory]
        [InlineData(Ops.Union)]
        [InlineData(Ops.Intersection)]
        [InlineData(Ops.Difference)]
        public void OpenPass_MemoAndFixedLimbs_BitIdenticalToUnmemoizedAndBigInteger(Ops op)
        {
            (DMesh3 a, DMesh3 b) = OpenShellPair();

            var fast = new ExactMeshBoolean(a, b, op) {
                AllowOpenMeshes = true,
                RecordOpenWinding = true,
                VerifyTracedOpenWinding = true,
                MemoTracedSides = true,
                DisableFilters = false
            };
            Assert.True(fast.Compute(), fast.Error);
            AssertFiniteNonEmpty(fast.Result);
            Assert.Equal(0, fast.TracedMismatches);
            Assert.True(fast.Counts["l2_traced"] + fast.Counts["l2_carried"] > 0);

            // Unmemoized + unfiltered + BigInteger-only arrangement (disables fixed-width fast paths)
            var noMemoExact = new ExactMeshBoolean(a, b, op) {
                AllowOpenMeshes = true,
                RecordOpenWinding = true,
                MemoTracedSides = false,
                DisableFilters = true
            };
            Assert.True(noMemoExact.Compute(), noMemoExact.Error);
            Assert.Equal("", Invariance.Difference(noMemoExact.Result, fast.Result));
            Assert.Equal(noMemoExact.OpenWindingPerPiece, fast.OpenWindingPerPiece);

            // Memoized + unfiltered: bit-identical and strictly fewer exact sides than unmemoized
            var memoExact = new ExactMeshBoolean(a, b, op) {
                AllowOpenMeshes = true,
                RecordOpenWinding = true,
                MemoTracedSides = true,
                DisableFilters = true
            };
            Assert.True(memoExact.Compute(), memoExact.Error);
            Assert.Equal("", Invariance.Difference(noMemoExact.Result, memoExact.Result));
            Assert.Equal(noMemoExact.OpenWindingPerPiece, memoExact.OpenWindingPerPiece);
            Assert.True(memoExact.Counts["l2_exact_sides"] < noMemoExact.Counts["l2_exact_sides"],
                $"memo {memoExact.Counts["l2_exact_sides"]} vs no-memo {noMemoExact.Counts["l2_exact_sides"]}");
        }

        [Fact]
        public void OpenPass_ExtremeScale_ExercisesBigIntegerFallback_MatchesUnfiltered()
        {
            // Far-away tiny feature forces fine grid ScaleExp so large open shell's intersection vertices exceed 255 bits
            // and fall back to BigInteger ExactPoint3 alongside fixed-width points.
            double big = 1e28, tiny = 1e-28;
            DMesh3 a = OpenBox(new Vector3d(-big, -big, -big), new Vector3d(big, big, big), omitFace: 5);
            MeshEditor.Append(a, OpenBox(
                new Vector3d(5 * big, 5 * big, 5 * big),
                new Vector3d(5 * big + tiny, 5 * big + tiny, 5 * big + 2 * tiny),
                omitFace: 4));
            DMesh3 b = OpenBox(new Vector3d(-0.4 * big, -0.3 * big, -0.5 * big), new Vector3d(1.3 * big, 1.2 * big, 1.1 * big), omitFace: 3);

            var filtered = new ExactMeshBoolean(a, b, Ops.Union) {
                AllowOpenMeshes = true,
                RecordOpenWinding = true,
                VerifyTracedOpenWinding = true
            };
            Assert.True(filtered.Compute(), filtered.Error);
            AssertFiniteNonEmpty(filtered.Result);
            Assert.Equal(0, filtered.TracedMismatches);

            var exact = new ExactMeshBoolean(a, b, Ops.Union) {
                AllowOpenMeshes = true,
                RecordOpenWinding = true,
                DisableFilters = true
            };
            Assert.True(exact.Compute(), exact.Error);
            Assert.Equal("", Invariance.Difference(exact.Result, filtered.Result));
            Assert.Equal(exact.OpenWindingPerPiece, filtered.OpenWindingPerPiece);
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void OpenPass_UnderSimilarity_InvarianceAndPowerOfTwoBitIdentity(string name)
        {
            Similarity sim = Similarity.ByName(name);
            (DMesh3 a, DMesh3 b) = OpenShellPair();
            DMesh3 ta = Invariance.Transformed(a, sim), tb = Invariance.Transformed(b, sim);

            var run = new ExactMeshBoolean(ta, tb, Ops.Difference) {
                AllowOpenMeshes = true,
                RecordOpenWinding = true,
                VerifyTracedOpenWinding = true
            };
            Assert.True(run.Compute(), run.Error);
            AssertFiniteNonEmpty(run.Result);
            Assert.Equal(0, run.TracedMismatches);

            if (sim.IsExact) {
                var plain = new ExactMeshBoolean(a, b, Ops.Difference) {
                    AllowOpenMeshes = true,
                    RecordOpenWinding = true
                };
                Assert.True(plain.Compute(), plain.Error);
                Assert.Equal("", Invariance.Difference(plain.Result, Invariance.MappedBack(run.Result, sim)));
                Assert.Equal(plain.OpenWindingPerPiece, run.OpenWindingPerPiece);
            }
        }

        [Fact]
        public void OpenPass_SerialEqualsParallel_AndReuse()
        {
            (DMesh3 a, DMesh3 b) = OpenShellPair();
            ExactMeshBoolean serial;
            gParallel.SerialOnThisThread = true;
            try {
                serial = new ExactMeshBoolean(a, b, Ops.Union) {
                    AllowOpenMeshes = true,
                    RecordOpenWinding = true
                };
                Assert.True(serial.Compute(), serial.Error);
            } finally {
                gParallel.SerialOnThisThread = false;
            }
            AssertFiniteNonEmpty(serial.Result);

            var reused = new ExactMeshBoolean(a, b, Ops.Union) {
                AllowOpenMeshes = true,
                RecordOpenWinding = true
            };
            for (int i = 0; i < 2; ++i) {
                Assert.True(reused.Compute(), reused.Error);
                Assert.Equal("", Invariance.Difference(serial.Result, reused.Result));
                Assert.Equal(serial.OpenWindingPerPiece, reused.OpenWindingPerPiece);
                foreach (string c in new[] { "l2_traced", "l2_carried", "l2_direct", "l2_exact_sides", "l2_exact_centroids" })
                    Assert.Equal(serial.Counts[c], reused.Counts[c]);
            }
        }
    }
}
