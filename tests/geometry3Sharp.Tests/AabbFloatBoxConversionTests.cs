using System;
using System.Collections.Generic;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The float boxes of <see cref="DMeshAABBTree3"/> (public NextBoxF) are its double boxes rounded outwards. The
    /// rounding used BitConverter.GetBytes, two array allocations per call and about 80 B per box visit; it now reads the
    /// bits in place. The old code is copied here as the reference: the results must agree bit for bit.
    /// </summary>
    public class AabbFloatBoxConversionTests
    {
        // ---- the code before the change, verbatim ----
        static float OldRoundDown(double v) { float f = (float)v; return (f <= v) ? f : OldNextFloat(f, -1); }
        static float OldRoundUp(double v) { float f = (float)v; return (f >= v) ? f : OldNextFloat(f, 1); }
        static float OldNextFloat(float f, int dir)
        {
            if (float.IsNaN(f) || float.IsInfinity(f)) return f;
            if (f == 0) return dir * float.Epsilon;
            int bits = BitConverter.ToInt32(BitConverter.GetBytes(f), 0);
            bits += ((f > 0) == (dir > 0)) ? 1 : -1;
            return BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
        }

        static int Bits(float f) { return BitConverter.ToInt32(BitConverter.GetBytes(f), 0); }
        static float FromBits(int b) { return BitConverter.ToSingle(BitConverter.GetBytes(b), 0); }

        static void AssertSame(double v)
        {
            Assert.Equal(Bits(OldRoundDown(v)), Bits(DMeshAABBTree3.round_down(v)));
            Assert.Equal(Bits(OldRoundUp(v)), Bits(DMeshAABBTree3.round_up(v)));
        }

        // the neighbouring doubles (Math.BitIncrement does not exist on net48)
        static double Up(double d)
        {
            if (double.IsNaN(d) || d == double.PositiveInfinity) return d;
            if (d == 0) return double.Epsilon;
            long b = BitConverter.DoubleToInt64Bits(d);
            return BitConverter.Int64BitsToDouble(d > 0 ? b + 1 : b - 1);
        }
        static double Down(double d) { return -Up(-d); }

        static IEnumerable<float> SpecialFloats()
        {
            float[] basics = { 0f, -0f, float.Epsilon, -float.Epsilon, FromBits(0x007FFFFF), FromBits(unchecked((int)0x807FFFFF)),
                FromBits(0x00800000), FromBits(unchecked((int)0x80800000)), FromBits(0x00800001), 1f, -1f, 0.5f, 2f, 16777216f, 16777217f,
                float.MaxValue, -float.MaxValue, FromBits(0x7F7FFFFE), FromBits(unchecked((int)0xFF7FFFFE)),
                float.PositiveInfinity, float.NegativeInfinity, float.NaN, FromBits(0x7FC00001), FromBits(unchecked((int)0xFFC00000)),
                FromBits(0x7F800001), 5e5f, 5e6f, 6e6f, 0.1f, 3.4e38f };
            foreach (float f in basics) yield return f;
        }

        [Fact]
        public void NextFloat_SpecialValues_MatchOldBitForBit()
        {
            foreach (float f in SpecialFloats())
                foreach (int dir in new[] { -1, 1, -5, 7 })
                    Assert.Equal(Bits(OldNextFloat(f, dir)), Bits(DMeshAABBTree3.next_float(f, dir)));
        }

        [Fact]
        public void NextFloat_BinadeBoundaries_MatchOldBitForBit()
        {
            // every exponent, with the mantissa at 0, 1, 2, max-1, max, both signs
            foreach (int sign in new[] { 0, int.MinValue })
                for (int e = 0; e < 256; ++e)
                    foreach (int m in new[] { 0, 1, 2, 0x7FFFFE, 0x7FFFFF }) {
                        float f = FromBits(sign | (e << 23) | m);
                        foreach (int dir in new[] { -1, 1 })
                            Assert.Equal(Bits(OldNextFloat(f, dir)), Bits(DMeshAABBTree3.next_float(f, dir)));
                    }
        }

        [Fact]
        public void RoundDownUp_SpecialDoubles_MatchOld()
        {
            var values = new List<double> { 0, -0.0, double.Epsilon, -double.Epsilon, double.MaxValue, -double.MaxValue,
                double.PositiveInfinity, double.NegativeInfinity, double.NaN, 1e-46, 1e-45, 1.4e-45, 1.5e-45, 7e-46,
                3.4028234663852886e38, 3.4028235677973366e38, 3.4028236e38, 1e39, 5e5 + 0.1, 5e6 + 0.123456789, 6e6 + 0.987654321,
                5642000.5, 5642000.5000000001, 500000.25, -5e6 - 0.3, 1.0 / 3, -1.0 / 3, 0.1, -0.1 };
            foreach (float f in SpecialFloats()) {
                double d = f;
                values.Add(d);
                values.Add(Up(d));
                values.Add(Down(d));
                values.Add(d * (1 + 1e-9));
                values.Add(d * (1 - 1e-9));
            }
            foreach (double v in values) AssertSame(v);
        }

        [Fact]
        public void RoundDownUp_RandomDoubles_MatchOld()
        {
            var rnd = new Random(20261129);
            var buf = new byte[8];
            for (int i = 0; i < 1500000; ++i) {
                double v;
                switch (i % 4) {
                    case 0:     // any bit pattern (every exponent, NaN, infinity)
                        rnd.NextBytes(buf); v = BitConverter.ToDouble(buf, 0); break;
                    case 1:     // between 2^-160 and 2^130 on a log scale, both signs
                        v = Math.Pow(2, rnd.NextDouble() * 290 - 160) * (rnd.Next(2) == 0 ? -1 : 1); break;
                    case 2: {   // a float and its neighbours in double
                        float f = FromBits(rnd.Next());
                        if (rnd.Next(2) == 0) f = -f;
                        double d = f;
                        int k = rnd.Next(3);
                        v = k == 0 ? d : (k == 1 ? Up(d) : Down(d)); break; }
                    default:    // UTM-like coordinates with fractions
                        v = (rnd.Next(2) == 0 ? 1 : -1) * (5e5 + rnd.NextDouble() * 5.5e6); break;
                }
                AssertSame(v);
            }
        }

        // all boxes in traversal order, as float (public NextBoxF) and as double (NextBoxDF)
        static void CollectBoxes(DMeshAABBTree3 tree, out List<AxisAlignedBox3f> floatBoxes, out List<AxisAlignedBox3d> doubleBoxes)
        {
            var fb = new List<AxisAlignedBox3f>();
            var db = new List<AxisAlignedBox3d>();
            tree.DoTraversal(new DMeshAABBTree3.TreeTraversal() { NextBoxF = (b, d) => { fb.Add(b); return true; }, NextTriangleF = t => { } });
            tree.DoTraversal(new DMeshAABBTree3.TreeTraversal() { NextBoxDF = (b, d) => { db.Add(b); return true; }, NextTriangleF = t => { } });
            floatBoxes = fb; doubleBoxes = db;
        }

        [Theory]
        [InlineData(0, 0, 0)]
        [InlineData(500000.25, 5642000.5, 340)]
        [InlineData(-6e6, 5e6 + 0.123, 1e3)]
        public void TreeFloatBoxes_EqualOldConversionOfDoubleBoxes(double x, double y, double z)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 3.7, EdgeVertices = 10 }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, new Vector3d(x, y, z));
            var tree = new DMeshAABBTree3(m, true);
            CollectBoxes(tree, out var fb, out var db);
            Assert.True(fb.Count > 100);
            Assert.Equal(db.Count, fb.Count);
            for (int i = 0; i < fb.Count; ++i) {
                Assert.Equal(Bits(OldRoundDown(db[i].Min.x)), Bits(fb[i].Min.x));
                Assert.Equal(Bits(OldRoundDown(db[i].Min.y)), Bits(fb[i].Min.y));
                Assert.Equal(Bits(OldRoundDown(db[i].Min.z)), Bits(fb[i].Min.z));
                Assert.Equal(Bits(OldRoundUp(db[i].Max.x)), Bits(fb[i].Max.x));
                Assert.Equal(Bits(OldRoundUp(db[i].Max.y)), Bits(fb[i].Max.y));
                Assert.Equal(Bits(OldRoundUp(db[i].Max.z)), Bits(fb[i].Max.z));
                // and the float box contains the double box
                Assert.True(fb[i].Min.x <= db[i].Min.x && fb[i].Max.x >= db[i].Max.x);
            }
        }

        // fails on the old code: about 80 B per box visit
        [Fact]
        public void NextBoxF_Traversal_DoesNotAllocatePerBox()
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 20 }.Generate().MakeDMesh();
            var tree = new DMeshAABBTree3(m, true);
            int boxes = 0;
            var traversal = new DMeshAABBTree3.TreeTraversal() { NextBoxF = (b, d) => { ++boxes; return true; }, NextTriangleF = t => { } };
            tree.DoTraversal(traversal);        // warm-up (JIT)
            int perTraversal = boxes;
            Assert.True(perTraversal > 1000);
            boxes = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int k = 0; k < 20; ++k) tree.DoTraversal(traversal);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(20 * perTraversal, boxes);
            Assert.True(allocated < 4096, $"allocated {allocated} bytes for {boxes} box visits");
        }
    }
}
