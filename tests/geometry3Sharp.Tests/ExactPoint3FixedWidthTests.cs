using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The exact points of ExactMeshArrangement in fixed width (FixedPoint3, FixedArith;
    /// docs/design/FIXED_WIDTH_EXACT_POINTS.md): the conversions at every bit length and at the admission limit
    /// 2^255 - 1, the portable paths of netstandard2.0, the predicates against their BigInteger formulas up to the
    /// limit, and whole booleans that must be bit-identical with the fixed width switched off, also where fixed and
    /// BigInteger points are mixed.
    /// </summary>
    public unsafe class ExactPoint3FixedWidthTests
    {
        static readonly BigInteger Limit = (BigInteger.One << 255) - 1;

        static BigInteger RandomBits(Random rand, int bits)
        {
            if (bits <= 0) return BigInteger.Zero;
            var bytes = new byte[(bits + 7) / 8 + 1];
            rand.NextBytes(bytes);
            bytes[bytes.Length - 1] = 0;
            BigInteger v = new BigInteger(bytes) & ((BigInteger.One << bits) - 1);
            return v | (BigInteger.One << (bits - 1));      // exactly `bits` bits
        }

        // a random value of a random bit length up to maxBits, either sign; sometimes an extreme value
        static BigInteger RandomValue(Random rand, int maxBits, bool extremes = true)
        {
            int kind = extremes ? rand.Next(20) : 20;
            BigInteger v;
            if (kind == 0) v = Limit;
            else if (kind == 1) v = BigInteger.Zero;
            else if (kind == 2) v = BigInteger.One;
            else if (kind == 3) v = (BigInteger.One << (64 * rand.Next(1, 4))) - 1;     // full limbs
            else if (kind == 4) v = BigInteger.One << (64 * rand.Next(1, 4));
            else v = RandomBits(rand, rand.Next(1, maxBits + 1));
            if (v > Limit) v = Limit;
            return (rand.Next(2) == 0) ? v : -v;
        }

        static BigInteger RandomPositive(Random rand, int maxBits, bool extremes = true)
        {
            BigInteger w = BigInteger.Abs(RandomValue(rand, maxBits, extremes));
            return w.IsZero ? BigInteger.One : w;
        }

        static FixedPoint3 Fixed(ExactPoint3 p)
        {
            FixedPoint3 f;
            Assert.True(FixedPoint3.TryCreate(p, out f));
            return f;
        }

        [Fact]
        public void RoundTrip_EveryBitLength_AndTheLimit()
        {
            var rand = new Random(1);
            var values = new List<BigInteger> { 0, 1, -1, Limit, -Limit, Limit + 1, -(Limit + 1), BigInteger.One << 256, -(BigInteger.One << 256) };
            for (int bits = 1; bits <= 300; ++bits)
                for (int r = 0; r < 4; ++r) {
                    BigInteger v = RandomBits(rand, bits);
                    values.Add(v); values.Add(-v);
                }
            for (int k = 1; k <= 5; ++k) {
                values.Add(BigInteger.One << (64 * k)); values.Add(-(BigInteger.One << (64 * k)));
                values.Add((BigInteger.One << (64 * k)) - 1); values.Add(-((BigInteger.One << (64 * k)) - 1));
            }
            foreach (BigInteger v in values) {
                bool fits = BigInteger.Abs(v) <= Limit;
                // in each component, W positive
                foreach (int k in new[] { 0, 1, 2, 3 }) {
                    BigInteger x = (k == 0) ? v : 3, y = (k == 1) ? v : -5, z = (k == 2) ? v : 0, w = (k == 3) ? BigInteger.Abs(v) : 7;
                    if (w.IsZero) continue;
                    ExactPoint3 p = ExactPoint3.CreateUnreduced(x, y, z, w);
                    FixedPoint3 f;
                    Assert.Equal(fits, FixedPoint3.TryCreate(p, out f));
                    if (fits) {
                        ExactPoint3 back = f.ToExact();
                        Assert.Equal(p.X, back.X); Assert.Equal(p.Y, back.Y); Assert.Equal(p.Z, back.Z); Assert.Equal(p.W, back.W);
                        Assert.Equal(p.W.IsOne, f.WIsOne);
                    }
                }
                // the portable paths give the same limbs and values
                ulong* a = stackalloc ulong[4], b = stackalloc ulong[4];
                for (int i = 0; i < 4; ++i) a[i] = b[i] = 0;
                byte ma, mb;
                bool fa = FixedPoint3.Load(v, a, out ma), fb = FixedPoint3.LoadPortable(v, b, out mb);
                Assert.Equal(fits, fa);
                Assert.Equal(fits, fb);
                if (fits) {
                    Assert.Equal(ma, mb);
                    for (int i = 0; i < 4; ++i) Assert.Equal(a[i], b[i]);
                    Assert.Equal(v, FixedPoint3.ToBig(a, ma));
                    int len = ma & 7;
                    if (len > 0)
                        Assert.Equal(BigInteger.Abs(v), FixedPoint3.ToBigPortable(a, len));
                    Assert.Equal(v.IsZero ? 0 : (int)((ExactPoint3.BitLength(v) + 63) / 64), len);
                }
            }
        }

        [Fact]
        public void UsedLimbs_AreTheMinimum()
        {
            var rand = new Random(2);
            for (int bits = 0; bits <= 255; ++bits) {
                BigInteger v = RandomBits(rand, bits);
                if (rand.Next(2) == 0) v = -v;
                ulong* a = stackalloc ulong[4];
                for (int i = 0; i < 4; ++i) a[i] = 0;
                byte m;
                Assert.True(FixedPoint3.Load(v, a, out m));
                int len = m & 7;
                Assert.Equal((bits + 63) / 64, len);
                Assert.Equal(v.Sign < 0, (m & 0x80) != 0);
                for (int i = len; i < 4; ++i) Assert.Equal(0UL, a[i]);
            }
        }

        [Fact]
        public void SameValueAndHash_MatchExactPoint3Equality()
        {
            var rand = new Random(3);
            var points = new List<ExactPoint3>();
            for (int k = 0; k < 400; ++k)
                points.Add(ExactPoint3.Create(RandomValue(rand, 254, false), RandomValue(rand, 254, false), RandomValue(rand, 254, false), RandomPositive(rand, 254, false)));
            // and near-equal ones: one component off by one, or the sign
            for (int k = 0; k < 200; ++k) {
                ExactPoint3 p = points[k];
                points.Add(ExactPoint3.CreateUnreduced(p.X, p.Y, p.Z + 1, p.W));
                points.Add(ExactPoint3.CreateUnreduced(-p.X, p.Y, p.Z, p.W));
                points.Add(ExactPoint3.CreateUnreduced(p.X, p.Y, p.Z, p.W));
            }
            var fixeds = points.Select(Fixed).ToArray();
            for (int i = 0; i < points.Count; ++i)
                for (int j = i; j < Math.Min(points.Count, i + 50); ++j) {
                    bool eq = points[i].Equals(points[j]);
                    Assert.Equal(eq, FixedPoint3.SameValue(ref fixeds[i], ref fixeds[j]));
                    if (eq) Assert.Equal(fixeds[i].Hash(), fixeds[j].Hash());
                }
            for (int i = 0; i < 200; ++i) {
                int j = 400 + 3 * i + 2;        // the copy of point i
                Assert.True(FixedPoint3.SameValue(ref fixeds[i], ref fixeds[j]));
                Assert.Equal(fixeds[i].Hash(), fixeds[j].Hash());
            }
        }

        [Fact]
        public void MulHighPortable_MatchesBigInteger()
        {
            var rand = new Random(4);
            var values = new List<ulong> { 0, 1, 2, uint.MaxValue, (ulong)uint.MaxValue + 1, ulong.MaxValue, ulong.MaxValue - 1, 1UL << 63 };
            var buf = new byte[8];
            for (int k = 0; k < 2000; ++k) { rand.NextBytes(buf); values.Add(BitConverter.ToUInt64(buf, 0)); }
            for (int i = 0; i < values.Count; i += (i < 8) ? 1 : 3)
                for (int j = 0; j < values.Count; j += 37) {
                    ulong a = values[i], b = values[j];
                    BigInteger exact = new BigInteger(a) * new BigInteger(b);
                    ulong lo, hi = FixedArith.MulHighPortable(a, b, out lo);
                    Assert.Equal(exact, (new BigInteger(hi) << 64) + new BigInteger(lo));
                    ulong lo2, hi2 = FixedArith.MulHigh(a, b, out lo2);
                    Assert.Equal(hi, hi2);
                    Assert.Equal(lo, lo2);
                }
        }

        // ---- the predicates against their BigInteger formulas (as in ExactMeshArrangement) ----

        static BigInteger Det3(BigInteger a, BigInteger b, BigInteger c, BigInteger d, BigInteger e, BigInteger f, BigInteger g, BigInteger h, BigInteger i)
        {
            return a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        }

        static int OrientBig(ExactPoint3 a, ExactPoint3 b, ExactPoint3 c, int i, int j)
        {
            return Det3(a[i], a[j], a.W, b[i], b[j], b.W, c[i], c[j], c.W).Sign;
        }

        static void Row(ExactPoint3 v, ExactPoint3 d, int i, int j, out BigInteger x, out BigInteger y, out BigInteger l)
        {
            BigInteger A, B;
            if (v.W.IsOne && d.W.IsOne) {
                A = v[i] - d[i]; B = v[j] - d[j];
                x = A; y = B;
            } else {
                A = v[i] * d.W - d[i] * v.W; B = v[j] * d.W - d[j] * v.W;
                BigInteger s = v.W * d.W;
                x = A * s; y = B * s;
            }
            l = A * A + B * B;
        }

        static int InCircleBig(ExactPoint3 a, ExactPoint3 b, ExactPoint3 c, ExactPoint3 d, int i, int j)
        {
            BigInteger ax, ay, al, bx, by, bl, cx, cy, cl;
            Row(a, d, i, j, out ax, out ay, out al);
            Row(b, d, i, j, out bx, out by, out bl);
            Row(c, d, i, j, out cx, out cy, out cl);
            return Det3(ax, ay, al, bx, by, bl, cx, cy, cl).Sign;
        }

        static readonly BigInteger[] AlphaBig = ExactMeshArrangement.Alpha.Select(a => new BigInteger(a * 9007199254740992.0)).ToArray();     // a 2^53

        static int CompareBig(ExactPoint3 pa, ExactPoint3 pb)
        {
            BigInteger fa = (AlphaBig[0] * pa.X + AlphaBig[1] * pa.Y + AlphaBig[2] * pa.Z) * pb.W;
            BigInteger fb = (AlphaBig[0] * pb.X + AlphaBig[1] * pb.Y + AlphaBig[2] * pb.Z) * pa.W;
            int c = fa.CompareTo(fb);
            if (c != 0) return c;
            for (int k = 0; k < 3; ++k) {
                c = (pa[k] * pb.W).CompareTo(pb[k] * pa.W);
                if (c != 0) return c;
            }
            return 0;
        }

        static ulong[] AlphaLimbs { get { return AlphaBig.Select(a => (ulong)a).ToArray(); } }

        static ExactPoint3 RandomPoint(Random rand, int maxBits, bool integer)
        {
            return ExactPoint3.CreateUnreduced(RandomValue(rand, maxBits), RandomValue(rand, maxBits), RandomValue(rand, maxBits),
                integer ? BigInteger.One : RandomPositive(rand, maxBits));
        }

        // the extreme cases: every component at +-(2^255 - 1), which reaches the largest values of the bound table
        static ExactPoint3 ExtremePoint(Random rand)
        {
            Func<BigInteger> c = () => (rand.Next(2) == 0) ? Limit : -Limit;
            return ExactPoint3.CreateUnreduced(c(), c(), c(), Limit);
        }

        [Fact]
        public void Kernels_MatchBigInteger_AtAllSizes()
        {
            var rand = new Random(5);
            ulong[] alpha = AlphaLimbs;
            for (int k = 0; k < 6000; ++k) {
                int maxBits = new[] { 8, 60, 64, 110, 128, 200, 255 }[k % 7];
                bool integer = (k % 5 == 0);
                ExactPoint3 a, b, c, d;
                if (k % 11 == 0) { a = ExtremePoint(rand); b = ExtremePoint(rand); c = ExtremePoint(rand); d = ExtremePoint(rand); }
                else { a = RandomPoint(rand, maxBits, integer); b = RandomPoint(rand, maxBits, integer); c = RandomPoint(rand, maxBits, integer); d = RandomPoint(rand, maxBits, integer); }
                if (k % 13 == 0) c = a;                     // degenerate: zero determinants
                if (k % 17 == 0) d = b;
                int i = k % 3, j = (i + 1 + (k / 3) % 2) % 3;
                if (i == j) j = (i + 1) % 3;
                FixedPoint3 fa = Fixed(a), fb = Fixed(b), fc = Fixed(c), fd = Fixed(d);
                Assert.Equal(OrientBig(a, b, c, i, j), FixedArith.Orient(ref fa, ref fb, ref fc, i, j));
                Assert.Equal(InCircleBig(a, b, c, d, i, j), FixedArith.InCircle(ref fa, ref fb, ref fc, ref fd, i, j));
                Assert.Equal(CompareBig(a, b), FixedArith.ComparePoints(ref fa, ref fb, alpha[0], alpha[1], alpha[2]));
                Assert.Equal(CompareBig(a, c), FixedArith.ComparePoints(ref fa, ref fc, alpha[0], alpha[1], alpha[2]));
            }
        }

        [Fact]
        public void Kernels_ExactZeros_CollinearCocircularEqualKeys()
        {
            var rand = new Random(6);
            ulong[] alpha = AlphaLimbs;
            for (int k = 0; k < 500; ++k) {
                // collinear: c = a + t (b - a) in homogeneous coordinates, with large weights
                BigInteger w = RandomPositive(rand, 60, false);
                ExactPoint3 a = ExactPoint3.CreateUnreduced(RandomValue(rand, 120, false), RandomValue(rand, 120, false), RandomValue(rand, 120, false), w);
                ExactPoint3 b = ExactPoint3.CreateUnreduced(RandomValue(rand, 120, false), RandomValue(rand, 120, false), RandomValue(rand, 120, false), w);
                BigInteger t = RandomValue(rand, 30, false);
                ExactPoint3 c = ExactPoint3.CreateUnreduced(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), a.Z + t * (b.Z - a.Z), w);
                FixedPoint3 fa = Fixed(a), fb = Fixed(b), fc = Fixed(c);
                for (int i = 0; i < 3; ++i) {
                    int j = (i + 1) % 3;
                    Assert.Equal(0, OrientBig(a, b, c, i, j));
                    Assert.Equal(0, FixedArith.Orient(ref fa, ref fb, ref fc, i, j));
                }
                // cocircular: points of the circle x^2 + y^2 = 25 scaled by s, over a common weight
                var circle = new[] { (3, 4), (5, 0), (0, 5), (-3, -4), (-4, 3), (4, -3) }.OrderBy(_ => rand.Next()).Take(4).ToArray();
                BigInteger s = RandomPositive(rand, 150, false), ww = RandomPositive(rand, 50, false), ox = RandomValue(rand, 150, false), oy = RandomValue(rand, 150, false);
                var pts = circle.Select(q => ExactPoint3.CreateUnreduced(ox + s * q.Item1, oy + s * q.Item2, RandomValue(rand, 100, false), ww)).ToArray();
                var f = pts.Select(Fixed).ToArray();
                Assert.Equal(0, InCircleBig(pts[0], pts[1], pts[2], pts[3], 0, 1));
                Assert.Equal(0, FixedArith.InCircle(ref f[0], ref f[1], ref f[2], ref f[3], 0, 1));
                // equal order keys: alpha . (a - b) = 0 with a != b is impossible for the irrational-like alpha only in
                // the limit; test equal points and points differing in one coordinate
                ExactPoint3 e = ExactPoint3.CreateUnreduced(a.X * 3, a.Y * 3, a.Z * 3, a.W * 3);     // the same point, other weight
                FixedPoint3 fe = Fixed(e);
                Assert.Equal(0, CompareBig(a, e));
                Assert.Equal(0, FixedArith.ComparePoints(ref fa, ref fe, alpha[0], alpha[1], alpha[2]));
            }
        }

        [Fact]
        public void ComparePoints_EqualOrderKeys_DecidedByTheCoordinates()
        {
            // alpha . (b - a) = 0 for b - a = (0, alpha2, -alpha1) / g (and for (alpha1, -alpha0, 0) / g): the order key
            // ties, the coordinates decide, in y (resp. x) after an equal x (resp. none)
            ulong[] alpha = AlphaLimbs;
            BigInteger a0 = AlphaBig[0], a1 = AlphaBig[1], a2 = AlphaBig[2];
            BigInteger g12 = BigInteger.GreatestCommonDivisor(a1, a2), g01 = BigInteger.GreatestCommonDivisor(a0, a1);
            var rand = new Random(8);
            for (int k = 0; k < 200; ++k) {
                BigInteger w = (k % 2 == 0) ? BigInteger.One : RandomPositive(rand, 60, false);
                ExactPoint3 a = ExactPoint3.CreateUnreduced(RandomValue(rand, 150, false), RandomValue(rand, 150, false), RandomValue(rand, 150, false), w);
                BigInteger t = RandomValue(rand, 20, false);
                if (t.IsZero) t = 1;
                var others = new[] {
                    ExactPoint3.CreateUnreduced(a.X, a.Y + t * w * a2 / g12, a.Z - t * w * a1 / g12, w),
                    ExactPoint3.CreateUnreduced(a.X + t * w * a1 / g01, a.Y - t * w * a0 / g01, a.Z, w),
                };
                foreach (ExactPoint3 b in others) {
                    FixedPoint3 fa = Fixed(a), fb = Fixed(b);
                    int expected = CompareBig(a, b);
                    Assert.NotEqual(0, expected);
                    Assert.Equal(expected, FixedArith.ComparePoints(ref fa, ref fb, alpha[0], alpha[1], alpha[2]));
                    Assert.Equal(-expected, FixedArith.ComparePoints(ref fb, ref fa, alpha[0], alpha[1], alpha[2]));
                }
            }
        }

        [Fact]
        public void LoadN_EveryWidth_AndItsLimit()
        {
            var rand = new Random(10);
            for (int limbs = 1; limbs <= 8; ++limbs) {
                BigInteger limit = (BigInteger.One << (64 * limbs - 1)) - 1;
                var values = new List<BigInteger> { 0, 1, limit, limit + 1, BigInteger.One << (64 * limbs), (BigInteger.One << (64 * limbs + 8)) + 5 };
                for (int bits = 1; bits <= 64 * limbs + 70; bits += 3) values.Add(RandomBits(rand, bits));
                foreach (BigInteger u in values)
                    foreach (BigInteger v in new[] { u, -u }) {
                        ulong* l = stackalloc ulong[8];
                        int len; bool neg;
                        bool fits = BigInteger.Abs(v) <= limit;
                        Assert.Equal(fits, FixedPoint3.LoadN(v, l, limbs, out len, out neg));
                        if (fits) {
                            Assert.True(len <= limbs);
                            // (ToBig packs the length into 3 bits, for the 4-limb components)
                            BigInteger mag = (len == 0) ? BigInteger.Zero : FixedPoint3.ToBigPortable(l, len);
                            Assert.Equal(v, (neg && len > 0) ? -mag : mag);
                            if (len > 0) Assert.NotEqual(0UL, l[len - 1]);
                        }
                    }
            }
        }

        [Fact]
        public void CompareAlong_MatchesBigInteger()
        {
            var rand = new Random(11);
            for (int k = 0; k < 3000; ++k) {
                int maxBits = new[] { 30, 120, 255 }[k % 3];
                ExactPoint3 a = RandomPoint(rand, maxBits, k % 4 == 0), b = (k % 7 == 0) ? a : RandomPoint(rand, maxBits, k % 4 == 0);
                int dBits = new[] { 1, 64, 200, 450, 511 }[k % 5];
                BigInteger dx = RandomValue(rand, dBits, false), dy = RandomValue(rand, dBits, false), dz = RandomValue(rand, dBits, false);
                if (k % 11 == 0) {
                    // d . (a - b) = 0 for integer points: d = (a - b) x e
                    dx = (a.Y - b.Y) * 3 - (a.Z - b.Z) * 5; dy = (a.Z - b.Z) * 2 - (a.X - b.X) * 3; dz = (a.X - b.X) * 5 - (a.Y - b.Y) * 2;
                }
                if (k % 13 == 0) { dx = (BigInteger.One << 511) - 1; dy = -dx; }      // at the 8-limb limit
                if (BigInteger.Abs(dx) >= (BigInteger.One << 511) || BigInteger.Abs(dy) >= (BigInteger.One << 511) || BigInteger.Abs(dz) >= (BigInteger.One << 511))
                    continue;
                BigInteger ka = (dx * a.X + dy * a.Y + dz * a.Z) * b.W, kb = (dx * b.X + dy * b.Y + dz * b.Z) * a.W;
                FixedPoint3 fa = Fixed(a), fb = Fixed(b);
                ulong* l = stackalloc ulong[24];
                int nx, ny, nz; bool sx, sy, sz;
                Assert.True(FixedPoint3.LoadN(dx, l, 8, out nx, out sx));
                Assert.True(FixedPoint3.LoadN(dy, l + 8, 8, out ny, out sy));
                Assert.True(FixedPoint3.LoadN(dz, l + 16, 8, out nz, out sz));
                Assert.Equal(ka.CompareTo(kb), FixedArith.CompareAlong(ref fa, ref fb, new FixedInt(l, nx, sx), new FixedInt(l + 8, ny, sy), new FixedInt(l + 16, nz, sz)));
            }
        }

        [Fact]
        public void DoubleOf_OnlyExactlyRepresentableIntegerPoints()
        {
            BigInteger two60 = BigInteger.One << 60;
            var cases = new List<(ExactPoint3 p, bool isDouble)> {
                (ExactPoint3.FromInteger(1, -2, 3), true),
                (ExactPoint3.FromInteger(0, 0, 0), true),
                (ExactPoint3.FromInteger(two60, -two60, (BigInteger.One << 200)), true),      // large, but doubles
                (ExactPoint3.FromInteger(two60 + 1, 0, 0), false),                           // 61 significant bits
                (ExactPoint3.FromInteger(0, -(two60 + 1), 0), false),
                (ExactPoint3.FromInteger(0, 0, two60 + 1), false),
                (ExactPoint3.FromInteger(5, two60 + 1, two60 + 1), false),
                (ExactPoint3.FromInteger(BigInteger.One << 1100, 0, 0), false),              // beyond the double range
                (ExactPoint3.FromInteger(0, -(BigInteger.One << 1100), 0), false),
                (ExactPoint3.FromInteger(0, 0, BigInteger.One << 1100), false),
                (ExactPoint3.Create(1, 2, 3, 2), false),                                     // W != 1
            };
            foreach (var (p, isDouble) in cases) {
                Vector3d d;
                Assert.Equal(isDouble, FixedPoint3.DoubleOf(p, out d));
                if (isDouble) {
                    Assert.Equal(p.X, new BigInteger(d.x)); Assert.Equal(p.Y, new BigInteger(d.y)); Assert.Equal(p.Z, new BigInteger(d.z));
                }
                FixedPoint3 f;
                if (FixedPoint3.TryCreate(p, out f)) {
                    Assert.Equal(isDouble, f.IsDouble);
                    if (isDouble) Assert.Equal(d, f.D);
                }
            }
        }

        [Fact]
        public void Hash_SpreadsDistinctPoints()
        {
            // (a weak hash only costs time, so the other tests cannot see it): distinct points of every size, and points
            // differing in one limb, one sign or one component, rarely share a hash
            var rand = new Random(12);
            var hashes = new HashSet<int>();
            int n = 0;
            for (int k = 0; k < 3000; ++k) {
                ExactPoint3 p = ExactPoint3.CreateUnreduced(RandomValue(rand, 254, false), RandomValue(rand, 254, false), RandomValue(rand, 254, false), RandomPositive(rand, 254, false));
                var variants = new[] { p, ExactPoint3.CreateUnreduced(-p.X, p.Y, p.Z, p.W), ExactPoint3.CreateUnreduced(p.X, p.Y, p.Z + (BigInteger.One << 128), p.W),
                    ExactPoint3.CreateUnreduced(p.Y, p.X, p.Z, p.W) };
                foreach (ExactPoint3 v in variants) {
                    FixedPoint3 f;
                    if (FixedPoint3.TryCreate(v, out f) == false) continue;
                    hashes.Add(f.Hash());
                    n++;
                }
            }
            // small integer points too (one limb, the common case)
            for (int x = -20; x <= 20; ++x)
                for (int y = -20; y <= 20; ++y) {
                    FixedPoint3 f = Fixed(ExactPoint3.FromInteger(x, y, 7));
                    hashes.Add(f.Hash());
                    n++;
                }
            Assert.True(hashes.Count >= n - n / 100, $"{n - hashes.Count} collisions in {n} points");
        }

        [Fact]
        public void Hash_SpreadsOverTheIndexShards()
        {
            // AddPoint picks one of 64 shards by the low bits of the hash: points whose coordinates are all multiples of
            // a large power of two (integer vertices on a fine grid) must not all land in one shard
            var shards = new HashSet<int>();
            for (int k = 1; k <= 400; ++k) {
                BigInteger s = BigInteger.One << 40;
                FixedPoint3 f = Fixed(ExactPoint3.FromInteger(k * s, (k % 7) * s, (k % 11) * s));
                shards.Add((f.Hash() & 0x7FFFFFFF) % 64);
            }
            Assert.True(shards.Count >= 48, $"only {shards.Count} of 64 shards used");
        }

        [Fact]
        public void FixedWidthPoints_CannotChangeAfterPoints()
        {
            var mesh = new DMesh3();
            mesh.AppendVertex(new Vector3d(0, 0, 0)); mesh.AppendVertex(new Vector3d(1, 0, 0)); mesh.AppendVertex(new Vector3d(0, 1, 0));
            mesh.AppendTriangle(0, 1, 2);
            var arr = new ExactMeshArrangement(new List<DMesh3>() { mesh });
            arr.Compute();
            Assert.Throws<InvalidOperationException>(() => arr.FixedWidthPoints = false);
            arr.FixedWidthPoints = true;        // (unchanged: allowed)
        }

        [Fact]
        public void FixedPointStore_GrowsBeyondItsFirstChunks_InParallel()
        {
            // 64 chunks of 256 at first: 100k points need the chunk array to grow, while other threads add and read
            var store = new FixedPointStore();
            const int N = 100000;
            var slots = new int[N];
            System.Threading.Tasks.Parallel.For(0, N, k => {
                FixedPoint3 f = Fixed(ExactPoint3.FromInteger(k, -k, 3 * (BigInteger)k + (BigInteger.One << 100)));
                slots[k] = store.Add(ref f);
            });
            Assert.Equal(N, store.Count);
            Assert.Equal(N, slots.Distinct().Count());
            Assert.True(slots.All(sl => sl >= 0 && sl < N));
            for (int k = 0; k < N; k += 7) {
                ExactPoint3 p = store[slots[k]].ToExact();
                Assert.Equal(new BigInteger(k), p.X);
                Assert.Equal(new BigInteger(-k), p.Y);
                Assert.Equal(3 * (BigInteger)k + (BigInteger.One << 100), p.Z);
            }
        }

        [Fact]
        public void ExactEquals_FixedAndBigInteger_NeverEqual()
        {
            var mesh = new DMesh3();
            mesh.AppendVertex(new Vector3d(0, 0, 0)); mesh.AppendVertex(new Vector3d(1, 0, 0)); mesh.AppendVertex(new Vector3d(0, 1, 0));
            mesh.AppendTriangle(0, 1, 2);
            var arr = new ExactMeshArrangement(new List<DMesh3>() { mesh });
            arr.Compute();
            BigInteger huge = BigInteger.One << 300;
            int small = arr.AddPoint(ExactPoint3.FromInteger(1, 2, 3));
            int big = arr.AddPoint(ExactPoint3.FromInteger(huge, 2, 3));
            int big2 = arr.AddPoint(ExactPoint3.FromInteger(huge + 1, 2, 3));
            int small2 = arr.AddPoint(ExactPoint3.Create(2, 4, 6, 2));       // the same point as small
            Assert.True(arr.IsExactFixed(small));
            Assert.False(arr.IsExactFixed(big));
            Assert.Equal(small, small2);
            Assert.False(arr.ExactEquals(small, big));
            Assert.False(arr.ExactEquals(big, small));
            Assert.False(arr.ExactEquals(big, big2));
            Assert.True(arr.ExactEquals(big, big));
            var hasher = new ExactMeshArrangement.ExactIdComparer(arr);
            Assert.Equal(hasher.GetHashCode(small), hasher.GetHashCode(small2));
        }

        [Fact]
        public void BitLength_MatchesPortable()
        {
            var rand = new Random(9);
            var values = new List<BigInteger> { 0, 1, -1, 2, 255, 256, -256, BigInteger.One << 64, (BigInteger.One << 64) - 1 };
            for (int bits = 1; bits <= 1100; bits += (bits < 300) ? 1 : 17)
                values.Add(RandomBits(rand, bits));
            foreach (BigInteger v in values) {
                long expected = 0;
                for (BigInteger a = BigInteger.Abs(v); a.IsZero == false; a >>= 1) expected++;
                Assert.Equal(ExactPoint3.BitLengthPortable(BigInteger.Abs(v)), ExactPoint3.BitLength(v));
                Assert.Equal(expected, ExactPoint3.BitLength(v));
                Assert.Equal(expected, ExactPoint3.BitLength(-v));
            }
        }

        [Fact]
        public void TryExactDouble_IsTheConversionOfTheExactPoint()
        {
            // front_winding takes the corners' doubles from the arrangement (ExactMeshBoolean.corner_double) instead of
            // converting their exact points: the same doubles, bit for bit, for both representations
            DMesh3 box = Box(new Vector3d(-1.2, -1.1, -0.9), new Vector3d(0.3, 0.6, 1.1));
            DMesh3 sphere = Sphere(new Vector3d(-0.6, -0.5, 0.2), 0.7, 6);
            foreach (bool fixedWidth in new[] { true, false }) {
                var arr = new ExactMeshArrangement(new List<DMesh3>() { box, sphere }) { FixedWidthPoints = fixedWidth };
                arr.Compute();
                int doubles = 0;
                for (int id = 0; id < arr.PointCount; ++id) {
                    Vector3d d;
                    ExactPoint3 p = arr.Exact(id);
                    if (arr.TryExactDouble(id, out d) == false)
                        continue;
                    doubles++;
                    Assert.True(p.W.IsOne);
                    Assert.Equal(BitConverter.DoubleToInt64Bits((double)p.X), BitConverter.DoubleToInt64Bits(d.x));
                    Assert.Equal(BitConverter.DoubleToInt64Bits((double)p.Y), BitConverter.DoubleToInt64Bits(d.y));
                    Assert.Equal(BitConverter.DoubleToInt64Bits((double)p.Z), BitConverter.DoubleToInt64Bits(d.z));
                    Assert.Equal(p.X, new BigInteger(d.x)); Assert.Equal(p.Y, new BigInteger(d.y)); Assert.Equal(p.Z, new BigInteger(d.z));
                }
                Assert.True(doubles > 0);
            }
        }

        // ---- whole booleans: bit-identical with and without the fixed-width points ----

        static DMesh3 Box(Vector3d lo, Vector3d hi)
        {
            return new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(lo, hi)) }.Generate().MakeDMesh();
        }

        static DMesh3 Sphere(Vector3d center, double radius, int edgeVertices)
        {
            DMesh3 s = new Sphere3Generator_NormalizedCube() { Radius = radius, EdgeVertices = edgeVertices }.Generate().MakeDMesh();
            MeshTransforms.Translate(s, center);
            return s;
        }

        static string Fingerprint(ExactMeshBoolean b)
        {
            var sb = new StringBuilder();
            DMesh3 m = b.Result;
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                sb.Append(v).Append(':').Append(BitConverter.DoubleToInt64Bits(p.x)).Append(',')
                    .Append(BitConverter.DoubleToInt64Bits(p.y)).Append(',').Append(BitConverter.DoubleToInt64Bits(p.z)).Append(';');
            }
            foreach (int t in m.TriangleIndices()) {
                Index3i f = m.GetTriangle(t);
                sb.Append(t).Append(':').Append(f.a).Append(',').Append(f.b).Append(',').Append(f.c).Append(';');
            }
            if (b.ResultExactVertices != null)
                sb.Append('|').Append(string.Join(";", b.ResultExactVertices.Select(p => $"{p.X},{p.Y},{p.Z},{p.W}")));
            return sb.ToString();
        }

        // the boolean with fixed-width points equals the one without (bit for bit); returns the fixed-width one
        static ExactMeshBoolean AssertSameWithoutFixedWidth(Func<ExactMeshBoolean> make, bool disableFilters = false)
        {
            ExactMeshBoolean on = make(), off = make();
            on.ComputeExactVertices = off.ComputeExactVertices = true;
            on.DisableFilters = off.DisableFilters = disableFilters;
            off.FixedWidthPoints = false;
            Assert.True(on.Compute(), on.Error);
            Assert.True(off.Compute(), off.Error);
            Assert.Equal(Fingerprint(off), Fingerprint(on));
            ResultChecks.AssertClosed(on.Result);
            Assert.True(Invariance.AllFinite(on.Result));
            return on;
        }

        // how many of the arrangement's computed exact points are in fixed width, and how many are not
        static (int fixedCount, int bigCount) Representations(ExactMeshArrangement arr)
        {
            int f = 0, b = 0;
            for (int id = 0; id < arr.PointCount; ++id) {
                if (arr.IsExactFixed(id)) f++; else b++;
            }
            return (f, b);
        }

        [Theory]
        [InlineData(ExactMeshBoolean.Operations.Union, false)]
        [InlineData(ExactMeshBoolean.Operations.Intersection, false)]
        [InlineData(ExactMeshBoolean.Operations.Difference, false)]
        [InlineData(ExactMeshBoolean.Operations.Difference, true)]
        public void BoxAndSphere_SameWithoutFixedWidth(ExactMeshBoolean.Operations op, bool disableFilters)
        {
            DMesh3 box = Box(new Vector3d(-1.2, -1.1, -0.9), new Vector3d(0.3, 0.6, 1.1));
            DMesh3 sphere = Sphere(new Vector3d(-0.6, -0.5, 0.2), 0.7, 6);
            var b = AssertSameWithoutFixedWidth(() => new ExactMeshBoolean(box, sphere, op), disableFilters);
            var (f, big) = Representations(b.Arrangement);
            Assert.True(f > 0);
            Assert.Equal(0, big);       // small coordinates: every point fits
        }

        [Fact]
        public void CoplanarBoxGrid_SameWithoutFixedWidth()
        {
            // n-ary, coplanar faces: merged points, cocircular points (InCircle exact stages), stacks
            var boxes = new List<DMesh3>();
            for (int i = 0; i < 2; ++i)
                for (int j = 0; j < 2; ++j)
                    for (int k = 0; k < 2; ++k) {
                        boxes.Add(Box(new Vector3d(0.9 * i, 0.9 * j, 0.9 * k), new Vector3d(0.9 * i + 1, 0.9 * j + 1, 0.9 * k + 1)));
                        boxes.Add(Box(new Vector3d(0.9 * i + 0.25, 0.9 * j + 0.25, 0.9 * k + 0.25), new Vector3d(0.9 * i + 0.75, 0.9 * j + 0.75, 0.9 * k + 0.75)));
                    }
            Func<int[], bool> outerMinusInner = (w) => w.Where((x, m) => m % 2 == 0 && x > 0).Any() && w.Where((x, m) => m % 2 == 1 && x > 0).Any() == false;
            AssertSameWithoutFixedWidth(() => new ExactMeshBoolean(boxes, outerMinusInner));
            AssertSameWithoutFixedWidth(() => new ExactMeshBoolean(boxes, outerMinusInner), true);
        }

        [Fact]
        public void MixedRepresentations_SameWithoutFixedWidth()
        {
            // a far-away tiny box makes the grid fine (ScaleExp small): the coordinates of the large meshes become
            // integers of about 2^200, so their constructed points exceed 2^255 and stay BigInteger, while the input
            // points and the points of the tiny box are fixed
            double big = 1e30, tiny = 1e-30;
            DMesh3 a = Box(new Vector3d(-big, -1.1 * big, -0.9 * big), new Vector3d(0.3 * big, 0.6 * big, 1.1 * big));
            MeshEditor.Append(a, Box(new Vector3d(5 * big, 5 * big, 5 * big), new Vector3d(5 * big + tiny, 5 * big + tiny, 5 * big + 2 * tiny)));
            DMesh3 b = Sphere(new Vector3d(-0.6 * big, -0.5 * big, 0.2 * big), 0.7 * big, 6);
            foreach (var op in new[] { ExactMeshBoolean.Operations.Union, ExactMeshBoolean.Operations.Difference }) {
                var r = AssertSameWithoutFixedWidth(() => new ExactMeshBoolean(a, b, op));
                var (f, bigCount) = Representations(r.Arrangement);
                Assert.True(f > 0, "no point in fixed width");
                Assert.True(bigCount > 0, "no point beyond the fixed width");
            }
        }

        [Fact]
        public void ExactPoints_ComputedConcurrently_AreComplete()
        {
            // many threads compute the exact points of the same ids at once: every reader sees the whole value
            DMesh3 box = Box(new Vector3d(-1.2, -1.1, -0.9), new Vector3d(0.3, 0.6, 1.1));
            DMesh3 sphere = Sphere(new Vector3d(-0.6, -0.5, 0.2), 0.7, 8);
            for (int run = 0; run < 5; ++run) {
                // (both computed on one thread: the same point ids)
                ExactMeshArrangement reference, arr;
                gParallel.SerialOnThisThread = true;
                try {
                    reference = new ExactMeshArrangement(new List<DMesh3>() { box, sphere }) { FixedWidthPoints = false };
                    reference.Compute();
                    arr = new ExactMeshArrangement(new List<DMesh3>() { box, sphere });
                    arr.Compute();
                } finally {
                    gParallel.SerialOnThisThread = false;
                }
                Assert.Equal(reference.PointCount, arr.PointCount);
                int n = arr.PointCount;
                // (most implicit points have not been computed by Compute: the filters decided without them)
                var ids = Enumerable.Range(0, n).SelectMany(id => Enumerable.Repeat(id, 4)).OrderBy(id => (id * 7919L + run) % 104729).ToArray();
                var got = new ExactPoint3[ids.Length];
                System.Threading.Tasks.Parallel.For(0, ids.Length, k => got[k] = arr.Exact(ids[k]));
                for (int k = 0; k < ids.Length; ++k)
                    Assert.Equal(reference.Exact(ids[k]), got[k]);
            }
        }

        [Fact]
        public unsafe void Div128By64_MatchesBigIntegerDivRem()
        {
            var r = new Random(1047);
            // Boundary cases exercising q1/q0 >= 2^32, q*d0 correction loops, and r+d1 >= 2^32 carry breaks
            (ulong hi, ulong lo, ulong d)[] edgeCases = {
                (0UL, 0UL, 1UL << 63),
                (0UL, ulong.MaxValue, 1UL << 63),
                ((1UL << 63) - 1, ulong.MaxValue, 1UL << 63),
                (ulong.MaxValue - 1, ulong.MaxValue, ulong.MaxValue),
                (0x80000000FFFFFFFFUL - 1, ulong.MaxValue, 0x80000000FFFFFFFFUL),
                (0x8000000000000000UL, 0xFFFFFFFFFFFFFFFFUL, 0x80000000FFFFFFFFUL),
                (0x8000000100000000UL, 0x0000000000000000UL, 0x80000001FFFFFFFFUL),
                (0xFFFFFFFF00000000UL, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL),
                (0x7FFFFFFFFFFFFFFFUL, 0x8000000000000000UL, 0x8000000000000001UL),
            };
            foreach (var c in edgeCases) {
                ulong rem;
                ulong q = FixedArith.Div128By64(c.hi, c.lo, c.d, out rem);
                BigInteger n = ((BigInteger)c.hi << 64) | c.lo;
                BigInteger expRem;
                BigInteger expQ = BigInteger.DivRem(n, c.d, out expRem);
                Assert.Equal((ulong)expQ, q);
                Assert.Equal((ulong)expRem, rem);
            }
            byte[] buf = new byte[24];
            for (int i = 0; i < 10000; ++i) {
                r.NextBytes(buf);
                ulong d = BitConverter.ToUInt64(buf, 0) | (1UL << 63);
                ulong hi = BitConverter.ToUInt64(buf, 8) % d;
                ulong lo = BitConverter.ToUInt64(buf, 16);
                ulong rem;
                ulong q = FixedArith.Div128By64(hi, lo, d, out rem);
                BigInteger n = ((BigInteger)hi << 64) | lo;
                BigInteger expRem;
                BigInteger expQ = BigInteger.DivRem(n, d, out expRem);
                Assert.Equal((ulong)expQ, q);
                Assert.Equal((ulong)expRem, rem);
            }
        }

        [Fact]
        public unsafe void ToDoubleRounded_BitIdenticalToExactPoint3()
        {
            var r = new Random(1048);
            ulong* nBuf = stackalloc ulong[10];
            ulong* dBuf = stackalloc ulong[6];
            Action<BigInteger, BigInteger, int, string> check = (num, den, scaleExp, label) => {
                int nLen, dLen;
                bool nNeg, dNeg;
                Assert.True(FixedPoint3.LoadN(num, nBuf, 9, out nLen, out nNeg), label);
                Assert.True(FixedPoint3.LoadN(den, dBuf, 5, out dLen, out dNeg), label);
                double got = FixedArith.ToDoubleRounded(new FixedInt(nBuf, nLen, nNeg), new FixedInt(dBuf, dLen, dNeg), scaleExp);
                double exp = ExactPoint3.ToDoubleRounded(num, den, scaleExp);
                Assert.Equal(BitConverter.DoubleToInt64Bits(exp), BitConverter.DoubleToInt64Bits(got));
            };

            // Zero, exact powers of 2, exact halfway ties (even & odd mantissas), 1-ulp above/below ties,
            // subnormals, underflow to +/-0.0, overflow to +/-Infinity, 1-limb and multi-limb denominators
            check(BigInteger.Zero, BigInteger.One, 0, "zero");
            check(BigInteger.One, BigInteger.One, 0, "one");
            check(-BigInteger.One, BigInteger.One, 0, "neg one");
            // Exact halfway ties: (2^53 + 1) / 2 -> ties to even (2^53), (2^53 + 3) / 2 -> ties to even (2^53 + 4)
            BigInteger baseM = BigInteger.One << 53;
            for (int k = -4; k <= 4; ++k) {
                BigInteger odd = baseM + 2 * k + 1;
                check(odd, 2, 0, $"tie {k}");
                check(-odd, 2, 0, $"neg tie {k}");
                // Multi-limb denominator with exact tie vs +1 sticky bit
                BigInteger d2 = (BigInteger.One << 130) + 17;
                check(odd * d2, 2 * d2, 0, $"multi-limb exact tie {k}");
                check(odd * d2 + 1, 2 * d2, 0, $"multi-limb sticky+1 {k}");
                check(odd * d2 - 1, 2 * d2, 0, $"multi-limb sticky-1 {k}");
                check(-(odd * d2 + 1), 2 * d2, 0, $"neg multi-limb sticky+1 {k}");
            }
            // Subnormal, underflow, and overflow via scaleExp
            foreach (int se in new[] { -1200, -1076, -1075, -1074, -1073, -1022, 0, 1023, 1024, 1100 }) {
                check(BigInteger.One, BigInteger.One, se, $"scale {se}");
                check(-BigInteger.One, BigInteger.One, se, $"neg scale {se}");
                check(BigInteger.One, 2, se, $"half scale {se}");
                check(3, 2, se, $"3/2 scale {se}");
                check((BigInteger.One << 130) + 1, BigInteger.One << 130, se, $"near 1 scale {se}");
            }
            // Force nb > 119 with 1-limb denominator (zero and non-zero dropped low bits, including limb 0 only)
            check(BigInteger.One << 180, 3, 0, "1-limb den, nb>119 zero low");
            check((BigInteger.One << 180) + 1, 3, 0, "1-limb den, nb>119 nonzero low");
            check((BigInteger.One << 180) + (BigInteger.One << 61), (1UL << 63) - 1, 0, "1-limb den, large d");
            // low_bits_zero off-by-one (limb 0 nonzero, higher dropped limbs zero, exact halfway tie otherwise):
            // 3 * (2^53 + 1) * 2^200 + 1 / 3 must round up to (2^53 + 2) * 2^200 rather than tie-to-even 2^53 * 2^200
            check(3 * ((BigInteger.One << 53) + 1) * (BigInteger.One << 200) + 1, 3, 0, "low_bits_zero limb-0 sticky");
            check(3 * ((BigInteger.One << 53) + 1) * (BigInteger.One << 200) + (BigInteger.One << 63), 3, 0, "low_bits_zero limb-0 high bit");
            // mul_limb carry propagation (dropped carry changes q * den comparison across the rounding boundary)
            check(
                BigInteger.Parse("00EC4CB726EDFF200365733793518275D10A1A0E200A748288B085F61362568000000000000", System.Globalization.NumberStyles.HexNumber),
                BigInteger.Parse("0096891856E5A7319D1CD63D7064ACFB087D5E6CA711B40BD", System.Globalization.NumberStyles.HexNumber),
                0, "mul_limb carry");
            // Force q_est - 1 adjustment: dTop = 2^63, dLow = 2^s - 1, nTop just divisible by dTop
            BigInteger dAdj = (BigInteger.One << 127) + ((BigInteger.One << 64) - 1);
            BigInteger nAdj = ((BigInteger.One << 55) - 1) * (BigInteger.One << 127);
            check(nAdj, dAdj, 0, "q_est adjustment");
            check(nAdj - 1, dAdj, 0, "q_est adjustment - 1");

            // Near-integer and halfway-tie quotients with multi-limb denominators: (T << sh) * den +- k and q * den +- 1
            for (int i = 0; i < 600; ++i) {
                int dBits = 65 + r.Next(190); // 2..4 limbs
                BigInteger den = RandBig(r, dBits);
                if (den.IsZero) den = BigInteger.One;
                // (T << sh) * den +- k around ties (odd T near 2^53..2^55)
                BigInteger tBase = (BigInteger.One << (53 + (i % 3))) + (2 * (r.Next(1 << 20)) + 1);
                int sh = (i % 5 == 0) ? 0 : r.Next(1, 180);
                BigInteger exactProd = (tBase << sh) * den;
                if (ExactPoint3.BitLength(exactProd) <= 560) {
                    foreach (int k in new[] { -2, -1, 0, 1, 2 }) {
                        BigInteger n = exactProd + k;
                        if (n.Sign > 0) check(n, den, 0, $"near-tie {i} k={k}");
                    }
                }
                // q * den +- 1 with q near 2^54..2^55 (exercises q vs q-1 and mul_limb carries)
                BigInteger qNear = (BigInteger.One << 54) + ((ulong)r.Next() << 22) + (ulong)r.Next();
                BigInteger qProd = qNear * den;
                if (ExactPoint3.BitLength(qProd) <= 560) {
                    check(qProd - 1, den, 0, $"q*den-1 {i}");
                    check(qProd, den, 0, $"q*den {i}");
                    check(qProd + 1, den, 0, $"q*den+1 {i}");
                }
            }

            // Random multi-limb stress across all limb counts (num 1..9 limbs, den 1..4 limbs)
            for (int i = 0; i < 4000; ++i) {
                int nBits = r.Next(1, 560);
                int dBits = r.Next(1, 255);
                BigInteger num = RandBig(r, nBits);
                if (r.Next(2) == 0) num = -num;
                BigInteger den = RandBig(r, dBits);
                if (den.IsZero) den = BigInteger.One;
                int se = (i % 10 == 0) ? r.Next(-1100, 1100) : 0;
                check(num, den, se, $"rand {i}");
            }

            // Invalid denominator throws
            Assert.Throws<ArgumentException>(() => {
                ulong z = 0;
                FixedArith.ToDoubleRounded(new FixedInt(&z, 0, false), new FixedInt(null, 0, false), 0);
            });
        }

        static BigInteger RandBig(Random r, int bits)
        {
            int bytes = (bits + 7) / 8;
            byte[] b = new byte[bytes + 1];
            r.NextBytes(b);
            b[bytes] = 0;
            int topBits = bits - 8 * (bytes - 1);
            if (topBits < 8)
                b[bytes - 1] &= (byte)((1 << topBits) - 1);
            return new BigInteger(b);
        }

        [Fact]
        public void LocalCoord_BitIdenticalToExactPoint3()
        {
            var r = new Random(1049);
            for (int i = 0; i < 1000; ++i) {
                bool cancelX = (i % 7 == 0);
                int obits = cancelX ? r.Next(1, 120) : (i % 10 == 0) ? 250 : r.Next(1, 120);
                BigInteger ox = (r.Next(2) == 0 ? 1 : -1) * RandBig(r, obits);
                BigInteger oy = (r.Next(2) == 0 ? 1 : -1) * RandBig(r, obits);
                BigInteger oz = (r.Next(2) == 0 ? 1 : -1) * RandBig(r, obits);
                ExactPoint3 o = ExactPoint3.FromInteger(ox, oy, oz);
                FixedPoint3 fo;
                Assert.True(FixedPoint3.TryCreate(o, out fo));

                bool wOne = (i % 5 == 0);
                int pbits = (i % 10 == 1) ? 250 : r.Next(1, 240);
                int wbits = cancelX ? r.Next(2, 120) : r.Next(2, 240);
                BigInteger pw = wOne ? BigInteger.One : RandBig(r, wbits) + 2;
                BigInteger px = cancelX ? ox * pw : (r.Next(2) == 0 ? 1 : -1) * RandBig(r, pbits);
                BigInteger py = (r.Next(2) == 0 ? 1 : -1) * RandBig(r, pbits);
                BigInteger pz = (r.Next(2) == 0 ? 1 : -1) * RandBig(r, pbits);
                ExactPoint3 p = ExactPoint3.Create(px, py, pz, pw);
                FixedPoint3 fp;
                Assert.True(FixedPoint3.TryCreate(p, out fp));

                double lx, ly, lz;
                FixedArith.LocalCoord(ref fp, ref fo, out lx, out ly, out lz);
                Assert.Equal(BitConverter.DoubleToInt64Bits(ExactPoint3.ToDouble(p.X - ox * p.W, p.W, 0)), BitConverter.DoubleToInt64Bits(lx));
                Assert.Equal(BitConverter.DoubleToInt64Bits(ExactPoint3.ToDouble(p.Y - oy * p.W, p.W, 0)), BitConverter.DoubleToInt64Bits(ly));
                Assert.Equal(BitConverter.DoubleToInt64Bits(ExactPoint3.ToDouble(p.Z - oz * p.W, p.W, 0)), BitConverter.DoubleToInt64Bits(lz));
            }
        }
    }
}
