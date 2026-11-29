using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// AlphaWrapOracle's pruning (Alpha Wrap 3.0 lever 1): the tetrahedron query skips BVH nodes that a face plane of the
    /// tetrahedron separates from it, and the segment query tests each triangle's vertex balls once. Both must give
    /// exactly the result of the unpruned query (the wrap's output stays bit-identical), so these tests compare with
    /// the plain traversal (FacePruning off) and with a brute force over all primitives, on inputs where the face planes
    /// and the offset are near the input: flat patches with tetrahedra just above them, a soup, far from the origin.
    /// </summary>
    public class AlphaWrapOraclePruningTests
    {
        // a flat patch (many triangles in z = 0, mixed orientations), a sphere soup and a few points and segments
        static List<Vector3d> Input(out List<Vector3d> points)
        {
            var rnd = new Random(11);
            var tris = new List<Vector3d>();
            for (int i = 0; i < 16; ++i)
                for (int j = 0; j < 16; ++j) {
                    Vector3d p = new Vector3d(0.1 * i, 0.1 * j, 0), q = p + 0.1 * Vector3d.AxisX, w = p + 0.1 * Vector3d.AxisY;
                    if (rnd.Next(2) == 0) { tris.Add(p); tris.Add(q); tris.Add(w); } else { tris.Add(p); tris.Add(w); tris.Add(q); }
                    Vector3d s = p + new Vector3d(0.1, 0.1, 0);
                    tris.Add(q); tris.Add(s); tris.Add(w);
                }
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { Radius = 0.4, EdgeVertices = 8 }.Generate().MakeDMesh();
            foreach (int tid in sphere.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                sphere.GetTriVertices(tid, ref a, ref b, ref c);
                Vector3d o = new Vector3d(0.8, 0.8, 0.6);
                tris.Add(a + o); tris.Add(b + o); tris.Add(c + o);
            }
            // a degenerate triangle (a segment)
            tris.Add(new Vector3d(1.7, 0.2, 0.3)); tris.Add(new Vector3d(1.8, 0.2, 0.3)); tris.Add(new Vector3d(1.9, 0.2, 0.3));
            points = new List<Vector3d> { new Vector3d(1.7, 1.5, 0.2), new Vector3d(0.3, 1.7, 0.05) };
            return tris;
        }

        // tetrahedra near the input: a face parallel to the patch at heights around the margin, and random ones
        static List<Vector3d[]> Tetrahedra(double margin, int count, int seed)
        {
            var rnd = new Random(seed);
            var list = new List<Vector3d[]>();
            double[] heights = { 0.5 * margin, margin * (1 - 1e-9), margin, margin * (1 + 1e-9), 1.5 * margin, 3 * margin, 0.02 };
            for (int k = 0; k < count; ++k) {
                Vector3d[] v;
                if (k % 2 == 0) {
                    // above the patch: one face nearly parallel to it, at height h (tilted a little, or not at all)
                    double h = heights[rnd.Next(heights.Length)];
                    Vector3d c = new Vector3d(0.05 + 1.5 * rnd.NextDouble(), 0.05 + 1.5 * rnd.NextDouble(), h);
                    double s = 0.05 + 0.2 * rnd.NextDouble(), tilt = rnd.Next(3) == 0 ? 0 : 1e-3 * (rnd.NextDouble() - 0.5);
                    v = new[] { c, c + new Vector3d(s, 0, tilt), c + new Vector3d(0, s, tilt * rnd.NextDouble()), c + new Vector3d(0.3 * s, 0.3 * s, s) };
                    if (rnd.Next(2) == 0) v[3] = c + new Vector3d(0.3 * s, 0.3 * s, -s - h);       // reaching through the patch
                } else {
                    Vector3d c = new Vector3d(2 * rnd.NextDouble() - 0.1, 2 * rnd.NextDouble() - 0.1, 1.2 * rnd.NextDouble() - 0.1);
                    double s = 0.02 + 0.3 * rnd.NextDouble();
                    v = Enumerable.Range(0, 4).Select(_ => c + s * new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5)).ToArray();
                }
                if (ExactPredicates.Orient3d(v[0], v[1], v[2], v[3]) == 0) continue;
                if (rnd.Next(2) == 0) { var t = v[0]; v[0] = v[1]; v[1] = t; }       // both orientations
                list.Add(v);
            }
            return list;
        }

        // the oracle's decisions are the same in every 2^k frame (bit for bit: the box, slab and face tests and the entry parameter scale with the
        // frame), and in the other frames of Similarity.All() the queries run without failing and agree with the identity on the clear cases
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Queries_AreInvariant_UnderSimilarities(string name)
        {
            Similarity sim = Similarity.ByName(name);
            var tris = Input(out var points);
            var id = new AlphaWrapOracle(tris, points);
            var moved = new AlphaWrapOracle(tris.Select(sim.Apply).ToList(), points.Select(sim.Apply).ToList());
            int touches = 0, entries = 0, borderline = 0;
            foreach (double margin in new[] { 1e-3, 0.03 }) {
                foreach (var v in Tetrahedra(margin, 300, 7)) {
                    bool a = id.TetrahedronTouches(v[0], v[1], v[2], v[3], margin);
                    bool b = moved.TetrahedronTouches(sim.Apply(v[0]), sim.Apply(v[1]), sim.Apply(v[2]), sim.Apply(v[3]), sim.ApplyLength(margin));
                    if (a) ++touches;
                    if (sim.IsExact) { Assert.Equal(a, b); continue; }
                    // a decision may differ in an inexact frame only where it is not clear in the identity frame: a tetrahedron whose
                    // face sits at the margin (the answer changes when the margin moves by 1e-6 of itself)
                    if (a == b) continue;
                    bool lo = id.TetrahedronTouches(v[0], v[1], v[2], v[3], margin * (1 - 1e-6));
                    bool hi = id.TetrahedronTouches(v[0], v[1], v[2], v[3], margin * (1 + 1e-6));
                    Assert.True(lo != hi, $"{name}: the decision differs at a tetrahedron that is clear at margin +-1e-6 ({lo}, {a}, {hi}; moved {b})");
                    ++borderline;
                }
                var rnd = new Random(13);
                for (int k = 0; k < 300; ++k) {
                    Vector3d p = new Vector3d(2 * rnd.NextDouble(), 2 * rnd.NextDouble(), 0.5 * rnd.NextDouble());
                    Vector3d q = p + new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5);
                    double ta = id.FirstEntry(p, q, margin), tb = moved.FirstEntry(sim.Apply(p), sim.Apply(q), sim.ApplyLength(margin));
                    if (ta >= 0) ++entries;
                    if (sim.IsExact) { Assert.Equal(BitConverter.DoubleToInt64Bits(ta), BitConverter.DoubleToInt64Bits(tb)); continue; }
                    // a clear case: the segment's entry exists (or not) also for the radius moved by 1e-6 of itself, then both frames agree
                    bool clear = (id.FirstEntry(p, q, margin * (1 - 1e-6)) >= 0) == (ta >= 0) && (id.FirstEntry(p, q, margin * (1 + 1e-6)) >= 0) == (ta >= 0);
                    if (clear) Assert.True((ta >= 0) == (tb >= 0), $"{name}: entry {ta} vs {tb} at a clear case");
                    if (ta >= 0 && tb >= 0) Assert.InRange(Math.Abs(ta - tb), 0, 1e-3);      // (the entry is ill-conditioned near a tangent: far from the origin it moves by about 1e-6)
                }
            }
            Assert.True(touches > 100 && entries > 50, $"{touches} touching, {entries} entries");
            Assert.True(borderline <= 40, $"{borderline} borderline decisions differ in {name}");
        }

        // gap_exceeds picks its comparison from margin and l2 only, so it is monotone in gap: within a few ulps of margin * len
        // (about 2^-511 for a normal gap2 = margin^2 * l2) the squared and unsquared comparisons round differently, and a choice made
        // from gap * gap switched paths there (6 of 100000 random (margin, l2) were not monotone)
        [Fact]
        public void GapExceeds_IsMonotoneInGap_NearTheSquaredRangeEdge()
        {
            var mi = typeof(AlphaWrapOracle).GetMethod("gap_exceeds", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(mi);
            var rnd = new Random(1);
            int checkedCases = 0;
            for (int i = 0; i < 40000; ++i) {
                double l2 = Math.Pow(2, rnd.Next(-20, 20)) * (1 + rnd.NextDouble());
                double margin = ExactPoint3.ScaleB(1.0, -511) / Math.Sqrt(l2) * (1 + (rnd.NextDouble() - 0.5) * 1e-15);
                double m2 = margin * margin;
                if (!(m2 >= 2.2250738585072014e-308)) continue;
                double gap2 = m2 * l2;
                ++checkedCases;
                bool seen = false;
                double g = ExactPoint3.ScaleB(1.0, -511) * (1 - 1e-15);
                for (int s = 0; s < 40; ++s) {
                    bool r = (bool)mi.Invoke(null, new object[] { g, margin, l2, gap2 });
                    Assert.False(seen && !r, $"not monotone: margin {margin:R}, l2 {l2:R}, gap {g:R}");
                    seen |= r;
                    g = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(g) + 1);
                }
            }
            Assert.True(checkedCases > 10000, checkedCases.ToString());
        }

        // oracle hardening for coordinates and directions outside the supported range of MeshAlphaWrap (2^-1026 is subnormal): the oracle
        // itself stays sound there. Subnormal segment direction: 1 / dir overflows to +Infinity; clip must divide by dir instead of multiplying
        // by +Infinity (which turned t0 into +Infinity and missed the point at t = 0.5)
        [Fact]
        public void FirstEntry_SubnormalDirection_DoesNotMissOnReciprocalOverflow()
        {
            double h = ExactPoint3.ScaleB(1.0, -1026);
            Assert.True(double.IsPositiveInfinity(1.0 / (2 * h)));
            var o = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { Vector3d.Zero });
            Vector3d a = new Vector3d(-1, -h, 0), b = new Vector3d(1, h, 0);
            Assert.Equal(0.5, o.FirstEntryBruteForce(a, b, 0));
            Assert.Equal(0.5, o.FirstEntry(a, b, 0));
        }

        // UTM coordinate with a radius near 1 ulp: mn - r rounded upward (inward), shrinking the expanded box and
        // causing box_entry to reject a segment that enters the ball at t ~ 0.75
        [Fact]
        public void FirstEntry_UtmSmallRadius_DoesNotMissOnInwardBoxRounding()
        {
            double y0 = 5712043.5;
            double ulp = ExactPoint3.ScaleB(1.0, -30);
            double r = 1.4 * ulp;
            Assert.Equal(y0 - ulp, y0 - r);
            var o = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0.5, y0, 0) });
            Vector3d a = new Vector3d(-1, y0 - 2 * ulp, 0), b = new Vector3d(1, y0 - ulp, 0);
            double brute = o.FirstEntryBruteForce(a, b, r);
            Assert.InRange(brute, 0.74, 0.76);
            Assert.Equal(brute, o.FirstEntry(a, b, r));
        }

        // 3 combined roundings in (mn - o) * (1 / dir) can exceed 1 ulp on opposite sides across x and y;
        // enclosing every rounding step outward keeps FirstEntry equal to FirstEntryBruteForce
        [Fact]
        public void FirstEntry_OppositeRoundingInClip_MatchesBruteForce()
        {
            Vector3d p = new Vector3d(2.9800848651405232e-12, 3.265311463278164e-12, 0.0);
            double r = 6.881275750678796e-29;
            Vector3d a = new Vector3d(-752.9165473261443, -833.5095509181443, 0.0);
            Vector3d b = new Vector3d(902.686155529702, 999.3106603747793, 0.0);
            var o = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { p });
            double brute = o.FirstEntryBruteForce(a, b, r);
            Assert.InRange(brute, 0.45, 0.46);
            Assert.Equal(brute, o.FirstEntry(a, b, r));
        }

        // UTM slab dot-product cancellation near 0: dot-product error is O(M * eps), not 1 ulp of DMax;
        // the magnitude-proportional slabSlack of entry_rec prevents false pruning in FirstEntry (slack 0 there fails this test). The
        // TetrahedronTouches line below is a sanity check of a shared vertex only: no test kills a tet_rec slack of 0, because the
        // separated() test of a primitive has no slack either and rounds the same dot products, so the node test never decides alone
        [Fact]
        public void SlabPruning_UtmDotCancellation_DoesNotMissExactHit()
        {
            Vector3d p0 = new Vector3d(11424086, -5712043, 0);
            var tris = new List<Vector3d> { p0, p0 + new Vector3d(2, -1, 0), p0 + new Vector3d(3, 0, -1) };
            var o = new AlphaWrapOracle(tris, new List<Vector3d>());
            Vector3d a = new Vector3d(11683131, -5729655, -74607);
            Vector3d b = new Vector3d(11165041, -5694431, 74607);
            foreach (double r in new[] { 0.0, 1e-12 }) {
                double brute = o.FirstEntryBruteForce(a, b, r);
                Assert.InRange(brute, 0.49, 0.51);
                Assert.Equal(brute, o.FirstEntry(a, b, r));
            }
            // A tetrahedron containing p0 as a vertex must touch even with margin 0.
            Assert.True(o.TetrahedronTouches(p0, p0 + Vector3d.AxisX, p0 + Vector3d.AxisY, p0 + Vector3d.AxisZ, 0));
        }
    }
}
