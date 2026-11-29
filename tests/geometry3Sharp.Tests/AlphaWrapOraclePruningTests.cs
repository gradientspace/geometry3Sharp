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

        [Fact]
        public void TetrahedronTouches_FacePruning_MatchesUnpruned()
        {
            var tris = Input(out var points);
            var o = new AlphaWrapOracle(tris, points);
            int touching = 0, apart = 0;
            foreach (double margin in new[] { 1e-6, 1e-3, 0.03 }) {
                foreach (var v in Tetrahedra(margin, 1500, 3)) {
                    o.FacePruning = true;
                    bool pruned = o.TetrahedronTouches(v[0], v[1], v[2], v[3], margin);
                    o.FacePruning = false;
                    bool plain = o.TetrahedronTouches(v[0], v[1], v[2], v[3], margin);
                    Assert.Equal(plain, pruned);
                    if (pruned) touching++; else apart++;
                }
            }
            Assert.True(touching > 300 && apart > 300, $"{touching} touching, {apart} apart");
        }

        // where the face test has no slack: a triangle vertex at the corner of its node box that is lowest along the face
        // normal (all components of one sign), so the box's projection is computed from the vertex's own coordinates, and the
        // tetrahedron's face just within the margin of it (or just beyond), far from the origin (rounding near 1e-9). A face
        // test that adds even 1e-8 to the box's projection skips the touching triangle
        [Fact]
        public void TetrahedronTouches_FacePruning_ExactAtTheSupportCorner()
        {
            Vector3d o0 = new Vector3d(632117.25, 5712043.5, 113.75);
            var tris = new List<Vector3d> { o0, o0 + new Vector3d(1, 0.1, 0.2), o0 + new Vector3d(0.1, 1, 0.3) };
            // (more triangles elsewhere: a hierarchy, not a single leaf)
            for (int k = 0; k < 12; ++k) {
                Vector3d p = o0 + new Vector3d(3 + 0.5 * k, 2, 1);
                tris.Add(p); tris.Add(p + new Vector3d(0.4, 0, 0)); tris.Add(p + new Vector3d(0, 0.4, 0.1));
            }
            var o = new AlphaWrapOracle(tris, new List<Vector3d>());
            var rnd = new Random(21);
            double margin = 1e-3;
            Vector3d u = new Vector3d(1, 1, 1).Normalized, e1 = new Vector3d(1, -1, 0).Normalized, e2 = u.Cross(e1);
            int touching = 0, apart = 0;
            for (int k = 0; k < 2000; ++k) {
                // the face at distance h from the corner vertex, h within 1e-9 .. 1e-7 of the margin
                double dh = margin * Math.Pow(10, -6 + 2 * rnd.NextDouble());
                double h = k % 2 == 0 ? margin - dh : margin + dh, s = 0.5 * (1 + rnd.NextDouble());
                double turn = 2 * Math.PI * rnd.NextDouble();
                Vector3d f1 = Math.Cos(turn) * e1 + Math.Sin(turn) * e2, f2 = u.Cross(f1);
                Vector3d c = o0 - h * u;
                Vector3d[] v = { c + s * f1, c - 0.5 * s * f1 + 0.87 * s * f2, c - 0.5 * s * f1 - 0.87 * s * f2, c - s * u };
                if (rnd.Next(2) == 0) { var t = v[0]; v[0] = v[1]; v[1] = t; }
                o.FacePruning = false;
                bool plain = o.TetrahedronTouches(v[0], v[1], v[2], v[3], margin);
                o.FacePruning = true;
                Assert.Equal(plain, o.TetrahedronTouches(v[0], v[1], v[2], v[3], margin));
                if (plain) touching++; else apart++;
            }
            Assert.True(touching > 500 && apart > 500, $"{touching} touching, {apart} apart");
        }

        // the face planes reject the nodes under the tetrahedron: fewer primitive tests than without them, for tetrahedra
        // just outside the sphere with a face towards it (the curved input, where the node slabs are thick)
        [Fact]
        public void TetrahedronTouches_FacePruning_SkipsPrimitives()
        {
            var tris = Input(out var points);
            var o = new AlphaWrapOracle(tris, points);
            double margin = 1e-6;
            var rnd = new Random(5);
            var tets = new List<Vector3d[]>();
            Vector3d center = new Vector3d(0.8, 0.8, 0.6);
            for (int k = 0; k < 400; ++k) {
                Vector3d u = new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, 0.2 + rnd.NextDouble()).Normalized;
                Vector3d e1 = u.Cross(Vector3d.AxisX).Normalized, e2 = u.Cross(e1);
                double s = 0.15, h = 0.37 + 0.07 * rnd.NextDouble();
                Vector3d c = center + h * u;
                tets.Add(new[] { c + s * e1, c - 0.5 * s * e1 + 0.87 * s * e2, c - 0.5 * s * e1 - 0.87 * s * e2, c + s * u });
            }
            long[] tested = new long[2];
            int touching = 0;
            for (int p = 0; p < 2; ++p) {
                o.FacePruning = p == 1;
                touching = 0;
                foreach (var v in tets) {
                    touching += o.TetrahedronTouches(v[0], v[1], v[2], v[3], margin, out int n) ? 1 : 0;
                    tested[p] += n;
                }
            }
            Assert.InRange(touching, 1, tets.Count - 1);
            Assert.True(tested[1] < 0.9 * tested[0], $"primitive tests {tested[0]} without, {tested[1]} with the face planes");
        }

        [Fact]
        public void FirstEntry_MatchesBruteForce()
        {
            var tris = Input(out var points);
            var o = new AlphaWrapOracle(tris, points);
            var rnd = new Random(7);
            int hits = 0, misses = 0;
            for (int k = 0; k < 4000; ++k) {
                double r = k % 3 == 0 ? 1e-4 : 0.005 + 0.05 * rnd.NextDouble();
                Vector3d a = new Vector3d(2 * rnd.NextDouble() - 0.1, 2 * rnd.NextDouble() - 0.1, 1.2 * rnd.NextDouble() - 0.1), b;
                if (k % 4 == 0) {
                    // grazing the patch at height r, or starting within the offset
                    a.z = r * (0.5 + rnd.NextDouble());
                    b = a + new Vector3d(0.5 * (rnd.NextDouble() - 0.5), 0.5 * (rnd.NextDouble() - 0.5), r * (rnd.NextDouble() - 0.7));
                } else {
                    b = a + 0.6 * new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5);
                }
                double t = o.FirstEntry(a, b, r);
                Assert.Equal(o.FirstEntryBruteForce(a, b, r), t);
                if (t >= 0) hits++; else misses++;
            }
            Assert.True(hits > 500 && misses > 500, $"{hits} hits, {misses} misses");
        }

        // per primitive (no minimum over neighbours that share a vertex): the entry with each vertex ball once equals the one
        // by the three capsules, for segments aimed at a corner from outside the triangle's plane and beyond its edges (where
        // the corner's ball is the first part entered), at its edges and through its face, with tmax below 1 and 0 too
        [Fact]
        public void PrimitiveEntry_BallsOnce_MatchesCapsules()
        {
            var rnd = new Random(31);
            var tris = new List<Vector3d>();
            for (int k = 0; k < 40; ++k) {
                Vector3d o = new Vector3d(3 * k, 0, 0);
                Func<Vector3d> j = () => new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble());
                tris.Add(o + j()); tris.Add(o + j() + Vector3d.AxisX); tris.Add(o + j() + Vector3d.AxisY);
            }
            var o3 = new AlphaWrapOracle(tris, new List<Vector3d>());
            Assert.Equal(40, o3.Triangles);
            int[] byCorner = new int[3];
            int hits = 0;
            for (int k = 0; k < 40; ++k) {
                Vector3d[] v = { tris[3 * k], tris[3 * k + 1], tris[3 * k + 2] };
                Vector3d c = (v[0] + v[1] + v[2]) / 3;
                for (int s = 0; s < 150; ++s) {
                    double r = 0.02 + 0.2 * rnd.NextDouble();
                    int corner = s % 3;
                    Vector3d target = s % 5 == 4 ? c + 0.3 * (v[corner] - c) : v[corner] + 0.3 * r * new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5);
                    // from beyond the corner, away from the triangle (outside both edge cylinders' spans)
                    Vector3d away = (v[corner] - c).Normalized + new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, 2 * rnd.NextDouble() - 1);
                    Vector3d a = target + (0.5 + rnd.NextDouble()) * away, b = target - (0.2 + rnd.NextDouble()) * away;
                    foreach (double tmax in new[] { 1.0, 0.6, 0.0 }) {
                        double once = o3.PrimitiveEntry(k, a, b, r, tmax, true), caps = o3.PrimitiveEntry(k, a, b, r, tmax, false);
                        Assert.True(caps == once, $"triangle {k}, corner {corner}, tmax {tmax}: {once} vs {caps}");
                        if (tmax == 1 && caps > 0) {
                            hits++;
                            // the corner's ball is the part entered first: the entry point is within r of that vertex
                            Vector3d p = a + caps * (b - a);
                            if (Math.Abs(p.Distance(v[corner]) - r) < 1e-9 * r) byCorner[corner]++;
                        }
                    }
                }
            }
            Assert.True(hits > 3000, $"{hits} entries");
            Assert.True(byCorner.All(n => n > 200), $"entries through the corner balls: {string.Join(", ", byCorner)}");
        }

        // r = 0 and a point: the expanded box is the point itself, so the segment's clip interval is a single parameter
        // (t0 == t1, a closed interval); the entry is exact (0.5)
        [Fact]
        public void FirstEntry_ZeroRadius_GrazesTheBoxExactly()
        {
            var o = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(1, 0, 0) });
            Assert.Equal(0.5, o.FirstEntry(Vector3d.Zero, new Vector3d(2, 0, 0), 0));
            Assert.Equal(0.25, o.FirstEntry(new Vector3d(-1, -2, 0), new Vector3d(7, 6, 0), 0));
            Assert.Equal(-1, o.FirstEntry(new Vector3d(0, 1e-3, 0), new Vector3d(2, 1e-3, 0), 0));
        }

        // invariance over Similarity.All(): pruned equals unpruned (and the brute force) on every transformed input; on the
        // 2^k scales every answer, and every entry parameter bit for bit, equals the untransformed one
        [Fact]
        public void Pruning_Invariance()
        {
            var tris = Input(out var points);
            double margin = 1e-3;
            var tets = Tetrahedra(margin, 300, 9);
            var rnd = new Random(13);
            var segs = Enumerable.Range(0, 300).Select(_ => {
                Vector3d a = new Vector3d(2 * rnd.NextDouble(), 2 * rnd.NextDouble(), 0.01 + 0.5 * rnd.NextDouble());
                return new[] { a, a + 0.6 * new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.9) };
            }).ToList();
            bool[] touch0 = null; double[] entry0 = null;
            foreach (Similarity s in Similarity.All()) {
                var o = new AlphaWrapOracle(tris.Select(s.Apply).ToList(), points.Select(s.Apply).ToList());
                double m = s.ApplyLength(margin), r = s.ApplyLength(0.01);
                var touch = new bool[tets.Count];
                for (int k = 0; k < tets.Count; ++k) {
                    Vector3d[] v = tets[k].Select(s.Apply).ToArray();
                    o.FacePruning = false;
                    bool plain = o.TetrahedronTouches(v[0], v[1], v[2], v[3], m);
                    o.FacePruning = true;
                    touch[k] = o.TetrahedronTouches(v[0], v[1], v[2], v[3], m);
                    Assert.True(plain == touch[k], $"{s.Name}: tetrahedron {k}");
                }
                var entry = segs.Select(g => o.FirstEntry(s.Apply(g[0]), s.Apply(g[1]), r)).ToArray();
                for (int k = 0; k < segs.Count; ++k)
                    Assert.True(o.FirstEntryBruteForce(s.Apply(segs[k][0]), s.Apply(segs[k][1]), r) == entry[k], $"{s.Name}: segment {k}");
                if (touch0 == null) {
                    touch0 = touch; entry0 = entry;
                    Assert.Contains(true, touch); Assert.Contains(false, touch);
                    Assert.Contains(entry, e => e > 0); Assert.Contains(entry, e => e < 0);
                } else if (s.IsExact) {
                    Assert.Equal(touch0, touch);
                    Assert.Equal(entry0, entry);
                }
            }
        }

        // margin^2 underflows while l2 is large (2^126 scale, margin 2^-600): margin^2 * l2 underflowed to 0 and
        // falsely separated a point at half the margin; gap_exceeds falls back to the unsquared comparison
        [Fact]
        public void TetrahedronTouches_TinyMarginAtLargeScale_DoesNotFalseSeparate()
        {
            double s = ExactPoint3.ScaleB(1.0, 126);
            double margin = ExactPoint3.ScaleB(1.0, -600);
            Assert.Equal(0.0, margin * margin);
            // Put the face on z = 0 and the point at z = -0.5 * margin (exact: no cancellation with s).
            Vector3d a = new Vector3d(0, 0, 0), b = new Vector3d(s, 0, 0), c = new Vector3d(0, s, 0), d = new Vector3d(0, 0, s);
            var inside = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0, 0, -0.5 * margin) });
            var outside = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0, 0, -2.0 * margin) });
            foreach (bool pruning in new[] { false, true }) {
                inside.FacePruning = pruning;
                outside.FacePruning = pruning;
                Assert.True(inside.TetrahedronTouches(a, b, c, d, margin));
                Assert.False(outside.TetrahedronTouches(a, b, c, d, margin));
            }
        }

        // margin^2 is subnormal while l2 is large (2^125 scale, margin ~ 2^-537): margin^2 rounds down by 33%,
        // so (margin^2) * l2 became normal positive and falsely separated a point at 0.85 * margin
        [Fact]
        public void TetrahedronTouches_SubnormalMarginSquared_DoesNotFalseSeparate()
        {
            double s = ExactPoint3.ScaleB(1.0, 125);
            double margin = Math.Sqrt(1.499) * ExactPoint3.ScaleB(1.0, -537);
            Assert.True(margin * margin > 0 && margin * margin < ExactPoint3.ScaleB(1.0, -1022));
            Vector3d a = new Vector3d(0, 0, 0), b = new Vector3d(s, 0, 0), c = new Vector3d(0, s, 0), d = new Vector3d(0, 0, s);
            var inside = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0, 0, -0.85 * margin) });
            var outside = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0, 0, -1.15 * margin) });
            foreach (bool pruning in new[] { false, true }) {
                inside.FacePruning = pruning;
                outside.FacePruning = pruning;
                Assert.True(inside.TetrahedronTouches(a, b, c, d, margin));
                Assert.False(outside.TetrahedronTouches(a, b, c, d, margin));
            }
        }

        // box_box_apart when margin^2 is subnormal: dx = dy = 0.6 * margin rounds up per axis while margin^2 rounds down
        [Fact]
        public void TetrahedronTouches_SubnormalMarginSquared_BoxCheckDoesNotFalsePrune()
        {
            double margin = Math.Sqrt(1.499) * ExactPoint3.ScaleB(1.0, -537);
            Vector3d a = Vector3d.Zero, b = -Vector3d.AxisX, c = -Vector3d.AxisY, d = -Vector3d.AxisZ;
            var inside = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0.6 * margin, 0.6 * margin, 0) });
            var outside = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0.8 * margin, 0.8 * margin, 0) });
            foreach (bool pruning in new[] { false, true }) {
                inside.FacePruning = pruning;
                outside.FacePruning = pruning;
                Assert.True(inside.TetrahedronTouches(a, b, c, d, margin));
                Assert.False(outside.TetrahedronTouches(a, b, c, d, margin));
            }
        }

        // margin^2 overflows while l2 is small (2^-126 scale, margin 2^600): place far inside the per-axis margin box
        // so AABB/slab guards pass and slanted face N0 = (s^2, s^2, s^2) decides separation (fails on base)
        [Fact]
        public void TetrahedronTouches_HugeMarginAtSmallScale_PreservesSeparation()
        {
            double s = ExactPoint3.ScaleB(1.0, -126);
            double margin = ExactPoint3.ScaleB(1.0, 600);
            Assert.True(double.IsPositiveInfinity(margin * margin));
            Vector3d a = new Vector3d(0, 0, 0), b = new Vector3d(s, 0, 0), c = new Vector3d(0, s, 0), d = new Vector3d(0, 0, s);
            var near = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0.4 * margin, 0.4 * margin, 0.4 * margin) });
            var far = new AlphaWrapOracle(new List<Vector3d>(), new List<Vector3d> { new Vector3d(0.8 * margin, 0.8 * margin, 0.8 * margin) });
            foreach (bool pruning in new[] { false, true }) {
                near.FacePruning = pruning;
                far.FacePruning = pruning;
                Assert.True(near.TetrahedronTouches(a, b, c, d, margin));
                Assert.False(far.TetrahedronTouches(a, b, c, d, margin));
            }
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
        // the magnitude-proportional slabSlack of entry_rec prevents false pruning in FirstEntry (slack 0 there fails this test).
        // The TetrahedronTouches line below is a sanity check of a shared vertex only; the tet_rec slack is killed by
        // TetrahedronTouches_UtmSlabSlack_DoesNotPruneATouchingTetrahedron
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

        // the tet_rec slab slack: a UTM triangle (plane distance ~ 1e7 coordinates, so dots carry about 1e-9 of rounding) and a tetrahedron
        // whose lowest vertex sits at the margin plus 7e-10 above the triangle's interior (within the 1e-9 rounding of the dots), the others 0.5 higher:
        // the answer must be the conservative true, and without the slack the slab test (computed dot > DMax + margin) prunes it
        [Fact]
        public void TetrahedronTouches_UtmSlabSlack_DoesNotPruneATouchingTetrahedron()
        {
            Vector3d p0 = new Vector3d(11424276.457502935, -5712274.577010933, 2.3262871905818057);
            Vector3d e1 = new Vector3d(2.4414545895724813, -0.957159157356787, -0.21934850314601723);
            Vector3d e2 = new Vector3d(0.5442736942992888, 1.0426266198245, -0.6982165000858793);
            var o = new AlphaWrapOracle(new List<Vector3d> { p0, p0 + e1, p0 + e2 }, new List<Vector3d>());
            Vector3d n = AlphaWrapOracle.Unit(e1.Cross(e2));
            Vector3d c = p0 + 0.3 * e1 + 0.3 * e2;
            double h = 0.001000000686527966;
            Vector3d lowest = c + h * n;
            Assert.True(o.TetrahedronTouches(lowest, lowest + 0.5 * n + e1, lowest + 0.5 * n + e2, lowest + 0.5 * n - e1, 1e-3));
        }
    }
}
