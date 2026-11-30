using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using g3;
using Xunit;
using Xunit.Abstractions;
using Ops = g3.ExactMeshBoolean.Operations;
using Fx = geometry3Sharp.Tests.ExactBooleanGradientTests;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Volumetric moments (M1 / CenterOfMass, M2 / CentralSecondMoment / InertiaTensor, linear weighted integrals)
    /// and SE(3) / parametric pullbacks on BooleanVolumeGradient (mesh_ops/BooleanVolumeGradient.Moments.cs):
    /// analytical integrals within certified bounds, central finite-difference verification across frames including UTM,
    /// Similarity.All() invariance (bit-identical 2^k scaling), reuse, determinism, edge cases, and an end-to-end
    /// SE(3) inverse-design optimization across a topology-changing boundary crossing.
    /// </summary>
    public class BooleanVolumetricGradientTests
    {
        readonly ITestOutputHelper output;
        public BooleanVolumetricGradientTests(ITestOutputHelper output) { this.output = output; }

        public static IEnumerable<object[]> SimilarityNames() => Similarity.Names();

        static BooleanVolumeGradient RunMoments(
            DMesh3 a, DMesh3 b, Ops op,
            bool m1 = true, bool m2 = true, bool weighted = false,
            double wConst = 0, Vector3d wLin = default(Vector3d))
        {
            var boolean = new ExactMeshBoolean(a, b, op) { RetainClassification = true };
            Assert.True(boolean.Compute(), boolean.Error);
            var g = new BooleanVolumeGradient(boolean) {
                ComputeFirstMoment = m1,
                ComputeSecondMoment = m2,
                ComputeWeightedIntegral = weighted,
                WeightConstant = wConst,
                WeightLinear = wLin,
            };
            Assert.True(g.Compute(), g.Error);
            return g;
        }

        static DMesh3 RigidTransform(DMesh3 src, Vector3d pivot, Vector3d translation, Vector3d rotVec)
        {
            var dst = new DMesh3(src);
            double ang = rotVec.Length;
            Matrix3d R = ang > 0 ? Quaterniond.AxisAngleR(rotVec / ang, ang).ToRotationMatrix() : Matrix3d.Identity;
            foreach (int v in dst.VertexIndices()) {
                Vector3d p = dst.GetVertex(v);
                dst.SetVertex(v, pivot + R * (p - pivot) + translation);
            }
            return dst;
        }

        static DMesh3 Perturb(DMesh3 src, Vector3d[] dir, double h)
        {
            var dst = new DMesh3(src);
            foreach (int v in dst.VertexIndices())
                dst.SetVertex(v, dst.GetVertex(v) + h * dir[v]);
            return dst;
        }

        static double Directional(Vector3d[][] grad, Vector3d[][] dir)
        {
            double s = 0;
            for (int m = 0; m < dir.Length; ++m)
                if (dir[m] != null)
                    for (int v = 0; v < dir[m].Length; ++v)
                        s += grad[m][v].Dot(dir[m][v]);
            return s;
        }

        static void AssertRelClose(double analytic, double fd, double tol, string label, double unitScale = 1.0)
        {
            double scale = Math.Max(unitScale, Math.Max(Math.Abs(analytic), Math.Abs(fd)));
            double err = Math.Abs(analytic - fd) / scale;
            Assert.True(err < tol, $"{label}: analytic={analytic:R}, fd={fd:R}, relErr={err:E3} >= {tol:E2} (scale={scale:E2})");
        }

        static void AssertWithinBound(double value, double bound, double exact, double maxAbsBound, string label)
        {
            Assert.True(!double.IsNaN(value) && !double.IsInfinity(value), $"{label} non-finite value");
            Assert.True(!double.IsNaN(bound) && !double.IsInfinity(bound) && bound >= 0, $"{label} invalid bound {bound}");
            double diff = Math.Abs(value - exact);
            Assert.True(diff <= bound + 1e-15 * Math.Max(1.0, Math.Abs(exact)),
                $"{label}: |{value:R} - {exact:R}| = {diff:E3} > bound {bound:E3}");
            Assert.True(bound <= maxAbsBound,
                $"{label}: bound {bound:E3} > maxAbsBound {maxAbsBound:E3}");
        }

        static void BoxMomentsExact(
            double x0, double x1, double y0, double y1, double z0, double z1,
            out double V, out Vector3d M1, out BooleanVolumeGradient.Symmetric3 M2)
        {
            double dx = x1 - x0, dy = y1 - y0, dz = z1 - z0;
            V = dx * dy * dz;
            double sx = 0.5 * (x0 + x1), sy = 0.5 * (y0 + y1), sz = 0.5 * (z0 + z1);
            M1 = new Vector3d(V * sx, V * sy, V * sz);
            double ix2 = (x1 * x1 * x1 - x0 * x0 * x0) / 3.0;
            double iy2 = (y1 * y1 * y1 - y0 * y0 * y0) / 3.0;
            double iz2 = (z1 * z1 * z1 - z0 * z0 * z0) / 3.0;
            M2 = new BooleanVolumeGradient.Symmetric3(
                ix2 * dy * dz,
                dx * iy2 * dz,
                dx * dy * iz2,
                V * sx * sy,
                V * sx * sz,
                V * sy * sz);
        }

        /// <summary> Exact rational number (BigInteger num / BigInteger den, den > 0) for zero-slack certified-bound verification. </summary>
        readonly struct Q : IComparable<Q>
        {
            public readonly BigInteger Num;
            public readonly BigInteger Den;

            public Q(BigInteger num, BigInteger den)
            {
                if (den.Sign == 0) throw new DivideByZeroException();
                if (den.Sign < 0) { num = -num; den = -den; }
                if (num.Sign == 0) { Num = BigInteger.Zero; Den = BigInteger.One; return; }
                BigInteger g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(num), den);
                Num = num / g;
                Den = den / g;
            }

            public static readonly Q Zero = new Q(BigInteger.Zero, BigInteger.One);
            public static readonly Q One = new Q(BigInteger.One, BigInteger.One);
            public static Q FromInt(long n) => new Q(new BigInteger(n), BigInteger.One);

            /// <summary> Converts any finite IEEE-754 double to its exact dyadic rational value. </summary>
            public static Q FromDouble(double x)
            {
                if (double.IsNaN(x) || double.IsInfinity(x))
                    throw new ArgumentOutOfRangeException(nameof(x), "non-finite double");
                if (x == 0.0) return Zero;
                long bits = BitConverter.DoubleToInt64Bits(x);
                bool neg = bits < 0;
                int rawExp = (int)((bits >> 52) & 0x7FFL);
                long frac = bits & 0xFFFFFFFFFFFFFL;
                long sig;
                int exp;
                if (rawExp == 0) {
                    sig = frac;
                    exp = -1074;
                } else {
                    sig = (1L << 52) | frac;
                    exp = rawExp - 1075;
                }
                while ((sig & 1L) == 0 && exp < 0) { sig >>= 1; exp++; }
                BigInteger n = neg ? -new BigInteger(sig) : new BigInteger(sig);
                if (exp >= 0) return new Q(n << exp, BigInteger.One);
                return new Q(n, BigInteger.One << (-exp));
            }

            public static Q operator -(Q a) => new Q(-a.Num, a.Den);
            public static Q operator +(Q a, Q b) => new Q(a.Num * b.Den + b.Num * a.Den, a.Den * b.Den);
            public static Q operator -(Q a, Q b) => new Q(a.Num * b.Den - b.Num * a.Den, a.Den * b.Den);
            public static Q operator *(Q a, Q b) => new Q(a.Num * b.Num, a.Den * b.Den);
            public static Q operator /(Q a, Q b) => new Q(a.Num * b.Den, a.Den * b.Num);
            public int CompareTo(Q other) => (Num * other.Den).CompareTo(other.Num * Den);
            public static bool operator <=(Q a, Q b) => a.CompareTo(b) <= 0;
            public static bool operator >=(Q a, Q b) => a.CompareTo(b) >= 0;
            public static bool operator <(Q a, Q b) => a.CompareTo(b) < 0;
            public static bool operator >(Q a, Q b) => a.CompareTo(b) > 0;
            public double ToApproxDouble() => (double)Num / (double)Den;
            public override string ToString() => $"{ToApproxDouble():R} ({Num}/{Den})";
        }

        readonly struct QVec3
        {
            public readonly Q X, Y, Z;
            public QVec3(Q x, Q y, Q z) { X = x; Y = y; Z = z; }
            public static QVec3 Zero => new QVec3(Q.Zero, Q.Zero, Q.Zero);
            public static QVec3 From(Vector3d v) => new QVec3(Q.FromDouble(v.x), Q.FromDouble(v.y), Q.FromDouble(v.z));
            public Q this[int i] => i == 0 ? X : (i == 1 ? Y : Z);
            public static QVec3 operator +(QVec3 a, QVec3 b) => new QVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static QVec3 operator -(QVec3 a, QVec3 b) => new QVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static QVec3 operator *(Q s, QVec3 v) => new QVec3(s * v.X, s * v.Y, s * v.Z);
            public static Q Dot(QVec3 a, QVec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
            public static QVec3 Cross(QVec3 a, QVec3 b) => new QVec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }

        /// <summary>
        /// Zero-slack certified-bound check: exact rational value must satisfy
        /// [Q(value) - Q(bound)] <= exact <= [Q(value) + Q(bound)] with zero tolerance.
        /// </summary>
        static void AssertEnclosedExact(double value, double bound, Q exact, double maxAbsBound, string label)
        {
            Assert.True(!double.IsNaN(value) && !double.IsInfinity(value), $"{label}: non-finite value {value}");
            Assert.True(!double.IsNaN(bound) && !double.IsInfinity(bound) && bound >= 0, $"{label}: invalid bound {bound}");
            Q qv = Q.FromDouble(value);
            Q qb = Q.FromDouble(bound);
            Q lo = qv - qb;
            Q hi = qv + qb;
            Assert.True(lo <= exact && exact <= hi,
                $"{label}: exact {exact.ToApproxDouble():R} outside [{value:R} - {bound:E3}, {value:R} + {bound:E3}] (err={(exact - qv).ToApproxDouble():E6}, bound={bound:E6})");
            Assert.True(bound <= maxAbsBound,
                $"{label}: bound {bound:E3} > maxAbsBound {maxAbsBound:E3}");
        }

        static void BoxMomentsExactQ(
            double x0d, double x1d, double y0d, double y1d, double z0d, double z1d,
            out Q V, out QVec3 M1, out Q[] M2)
        {
            Q x0 = Q.FromDouble(x0d), x1 = Q.FromDouble(x1d);
            Q y0 = Q.FromDouble(y0d), y1 = Q.FromDouble(y1d);
            Q z0 = Q.FromDouble(z0d), z1 = Q.FromDouble(z1d);
            Q dx = x1 - x0, dy = y1 - y0, dz = z1 - z0;
            V = dx * dy * dz;
            Q half = new Q(BigInteger.One, new BigInteger(2));
            Q third = new Q(BigInteger.One, new BigInteger(3));
            Q sx = half * (x0 + x1), sy = half * (y0 + y1), sz = half * (z0 + z1);
            M1 = new QVec3(V * sx, V * sy, V * sz);
            Q ix2 = third * (x1 * x1 * x1 - x0 * x0 * x0);
            Q iy2 = third * (y1 * y1 * y1 - y0 * y0 * y0);
            Q iz2 = third * (z1 * z1 * z1 - z0 * z0 * z0);
            M2 = new[] {
                ix2 * dy * dz,
                dx * iy2 * dz,
                dx * dy * iz2,
                V * sx * sy,
                V * sx * sz,
                V * sy * sz
            };
        }

        static string AllBits(BooleanVolumeGradient g)
        {
            var sb = new StringBuilder();
            void A(double x) => sb.Append(BitConverter.DoubleToInt64Bits(x)).Append(',');
            void AV(Vector3d v) { A(v.x); A(v.y); A(v.z); }
            void AS(BooleanVolumeGradient.Symmetric3 s) { for (int i = 0; i < 6; ++i) A(s[i]); }
            void AG(Vector3d[][] a)
            {
                if (a == null) { sb.Append("null|"); return; }
                for (int m = 0; m < a.Length; ++m)
                    for (int v = 0; v < a[m].Length; ++v)
                        AV(a[m][v]);
                sb.Append('|');
            }
            A(g.Volume); A(g.VolumeBound);
            AG(g.Gradient); AG(g.GradientBound);
            AV(g.MomentOrigin);
            AV(g.ShiftedFirstMoment); AV(g.ShiftedFirstMomentBound);
            AV(g.FirstMoment); AV(g.FirstMomentBound);
            AV(g.CenterOfMass); AV(g.CenterOfMassBound);
            AS(g.ShiftedSecondMoment); AS(g.ShiftedSecondMomentBound);
            AS(g.SecondMoment); AS(g.SecondMomentBound);
            AS(g.CentralSecondMoment); AS(g.CentralSecondMomentBound);
            AS(g.InertiaTensor); AS(g.InertiaTensorBound);
            A(g.WeightedIntegral); A(g.WeightedIntegralBound);
            if (g.ShiftedFirstMomentGradient != null)
                for (int k = 0; k < 3; ++k) { AG(g.ShiftedFirstMomentGradient[k]); AG(g.ShiftedFirstMomentGradientBound[k]); }
            if (g.FirstMomentGradient != null)
                for (int k = 0; k < 3; ++k) { AG(g.FirstMomentGradient[k]); AG(g.FirstMomentGradientBound[k]); }
            if (g.ShiftedSecondMomentGradient != null)
                for (int k = 0; k < 6; ++k) { AG(g.ShiftedSecondMomentGradient[k]); AG(g.ShiftedSecondMomentGradientBound[k]); }
            if (g.SecondMomentGradient != null)
                for (int k = 0; k < 6; ++k) { AG(g.SecondMomentGradient[k]); AG(g.SecondMomentGradientBound[k]); }
            AG(g.WeightedGradient); AG(g.WeightedGradientBound);
            return sb.ToString();
        }

        [Fact]
        public void DefaultOff_HasZeroMomentFields_AndVolumeMatchesMomentsOnWithinBounds()
        {
            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                DMesh3 a = Fx.Unit(), b = Fx.RotatedBox();
                var boolean = new ExactMeshBoolean(a, b, op) { RetainClassification = true };
                Assert.True(boolean.Compute(), boolean.Error);

                var off = new BooleanVolumeGradient(boolean);
                Assert.True(off.Compute(), off.Error);
                Assert.Null(off.ShiftedFirstMomentGradient);
                Assert.Null(off.FirstMomentGradient);
                Assert.Null(off.ShiftedSecondMomentGradient);
                Assert.Null(off.SecondMomentGradient);
                Assert.Null(off.WeightedGradient);
                Assert.Equal(Vector3d.Zero, off.MomentOrigin);
                Assert.Equal(Vector3d.Zero, off.FirstMoment);
                Assert.Equal(Vector3d.Zero, off.CenterOfMass);
                Assert.Equal(0.0, off.SecondMoment.MaxAbs);
                Assert.Equal(0.0, off.InertiaTensor.MaxAbs);
                Assert.Equal(0.0, off.WeightedIntegral);

                var on = new BooleanVolumeGradient(boolean) { ComputeFirstMoment = true, ComputeSecondMoment = true };
                Assert.True(on.Compute(), on.Error);
                Assert.True(Math.Abs(off.Volume - on.Volume) <= off.VolumeBound + on.VolumeBound);
                for (int m = 0; m < 2; ++m)
                    for (int v = 0; v < off.Gradient[m].Length; ++v)
                        for (int k = 0; k < 3; ++k)
                            Assert.True(Math.Abs(off.Gradient[m][v][k] - on.Gradient[m][v][k]) <= off.GradientBound[m][v][k] + on.GradientBound[m][v][k]);
            }
        }

        [Fact]
        public void Analytical_AxisAlignedBooleans_MatchExactClosedFormWithinCertifiedBounds()
        {
            // Case 1: Difference [0,2]x[-1,3]x[0.5,2.5] \ [0.25,-0.5,0.75..1.25,1.5,1.75] (off-center so off-diagonal M2cm & I are non-zero)
            DMesh3 outer = BooleanFuzzShapes.Box(0, -1, 0.5, 2, 3, 2.5);
            DMesh3 inner = BooleanFuzzShapes.Box(0.25, -0.5, 0.75, 1.25, 1.5, 1.75);
            double wC = 2.5;
            Vector3d wL = new Vector3d(1.5, -0.75, 0.25);

            BooleanVolumeGradient g = RunMoments(outer, inner, Ops.Difference, true, true, true, wC, wL);
            BoxMomentsExact(0, 2, -1, 3, 0.5, 2.5, out double vA, out Vector3d m1A, out var m2A);
            BoxMomentsExact(0.25, 1.25, -0.5, 1.5, 0.75, 1.75, out double vB, out Vector3d m1B, out var m2B);

            double V = vA - vB;
            Vector3d M1 = m1A - m1B;
            Vector3d CoM = M1 / V;
            var M2 = new BooleanVolumeGradient.Symmetric3(
                m2A.XX - m2B.XX, m2A.YY - m2B.YY, m2A.ZZ - m2B.ZZ,
                m2A.XY - m2B.XY, m2A.XZ - m2B.XZ, m2A.YZ - m2B.YZ);
            var M2cm = new BooleanVolumeGradient.Symmetric3(
                M2.XX - V * CoM.x * CoM.x, M2.YY - V * CoM.y * CoM.y, M2.ZZ - V * CoM.z * CoM.z,
                M2.XY - V * CoM.x * CoM.y, M2.XZ - V * CoM.x * CoM.z, M2.YZ - V * CoM.y * CoM.z);
            var I = new BooleanVolumeGradient.Symmetric3(
                M2cm.YY + M2cm.ZZ, M2cm.XX + M2cm.ZZ, M2cm.XX + M2cm.YY,
                -M2cm.XY, -M2cm.XZ, -M2cm.YZ);
            double W = wC * V + wL.Dot(M1);
            // Confirm off-diagonal central moments and inertia entries are genuinely non-zero
            Assert.True(Math.Abs(M2cm.XY) > 1e-2 && Math.Abs(M2cm.XZ) > 1e-2 && Math.Abs(M2cm.YZ) > 1e-2);
            Assert.True(Math.Abs(I.XY) > 1e-2 && Math.Abs(I.XZ) > 1e-2 && Math.Abs(I.YZ) > 1e-2);

            double m1Scale = Math.Max(1.0, M1.Length);
            double comScale = Math.Max(1.0, CoM.Length);
            double m2Scale = Math.Max(1.0, M2.MaxAbs);
            double cmScale = Math.Max(1.0, M2cm.MaxAbs);
            double iScale = Math.Max(1.0, I.MaxAbs);
            AssertWithinBound(g.Volume, g.VolumeBound, V, 1e-13 * Math.Max(1.0, V), "V");
            for (int k = 0; k < 3; ++k) {
                AssertWithinBound(g.FirstMoment[k], g.FirstMomentBound[k], M1[k], 1e-13 * m1Scale, $"M1[{k}]");
                AssertWithinBound(g.CenterOfMass[k], g.CenterOfMassBound[k], CoM[k], 1e-13 * comScale, $"CoM[{k}]");
            }
            for (int c = 0; c < 6; ++c) {
                AssertWithinBound(g.SecondMoment[c], g.SecondMomentBound[c], M2[c], 1e-13 * m2Scale, $"M2[{c}]");
                AssertWithinBound(g.CentralSecondMoment[c], g.CentralSecondMomentBound[c], M2cm[c], 1e-13 * cmScale, $"M2cm[{c}]");
                AssertWithinBound(g.InertiaTensor[c], g.InertiaTensorBound[c], I[c], 1e-13 * iScale, $"I[{c}]");
            }
            AssertWithinBound(g.WeightedIntegral, g.WeightedIntegralBound, W, 1e-13 * Math.Max(1.0, Math.Abs(W)), "W");

            // Check Symmetric3 helpers
            Assert.Equal(g.CentralSecondMoment.XX + g.CentralSecondMoment.YY + g.CentralSecondMoment.ZZ, g.CentralSecondMoment.Trace, 15);
            Assert.Equal(2.0 * g.CentralSecondMoment.Trace, g.InertiaTensor.Trace, 12);
            Matrix3d im = g.InertiaTensor.ToMatrix3d();
            Assert.Equal(g.InertiaTensor.XX, im[0, 0]);
            Assert.Equal(g.InertiaTensor.XY, im[0, 1]);
            Assert.Equal(g.InertiaTensor.XY, im[1, 0]);
            Assert.Equal(g.InertiaTensor.YZ, im[1, 2]);
            Assert.Equal(g.InertiaTensor.YZ, im[2, 1]);
            Assert.True(g.InertiaTensor.MaxAbs >= Math.Abs(g.InertiaTensor.XX));
        }

        public static IEnumerable<object[]> FiniteDifferenceCases()
        {
            foreach (string frame in new[] { "identity", "rotated", "pow2_down", "pow2_up", "utm_rot" })
                foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference })
                    yield return new object[] { frame, op };
        }

        static Similarity FrameByName(string name)
        {
            switch (name) {
                case "identity": return Similarity.ByName("identity");
                case "rotated": return Similarity.ByName("rotated");
                case "pow2_down": return Similarity.ByName("scale 2^-10");
                case "pow2_up": return Similarity.ByName("scale 2^10");
                case "utm_rot":
                    return new Similarity("UTM_1e7_rot", 1.0,
                        Matrix3d.AxisAngleD(Vector3d.AxisZ, 31) * Matrix3d.AxisAngleD(Vector3d.AxisX, 17),
                        new Vector3d(5.5e6, 5.7e6, 1.1e6));
                default: throw new ArgumentException(name);
            }
        }

        [Theory]
        [MemberData(nameof(FiniteDifferenceCases))]
        public void CentralFiniteDifferences_MatchAllMomentAndSE3Gradients(string frameName, Ops op)
        {
            Similarity s = FrameByName(frameName);
            DMesh3 a = Invariance.Transformed(Fx.Unit(), s);
            DMesh3 b = Invariance.Transformed(Fx.RotatedBox(), s);
            double wC = 1.25;
            Vector3d wL = new Vector3d(0.5, -1.5, 2.0) / s.Scale;

            BooleanVolumeGradient g = RunMoments(a, b, op, true, true, true, wC, wL);
            Assert.Empty(g.Contacts);

            bool isUtm = frameName == "utm_rot";
            double s1 = s.Scale, s2 = s1 * s1, s3 = s2 * s1, s4 = s2 * s2, s5 = s4 * s1;
            double h = isUtm ? 1e-3 * s1 : (1.0 / 262144.0) * s1; // 2^-18 * scale (~3.81e-6 * scale)
            double hAng = isUtm ? 1e-3 : 1.0 / 262144.0;
            double tol = isUtm ? 1e-4 : 1e-8;

            // Deterministic vertex perturbation directions on both meshes (smooth, non-degenerate)
            var rng = new Random(12345);
            Vector3d[][] dir = new Vector3d[2][];
            for (int m = 0; m < 2; ++m) {
                DMesh3 mesh = m == 0 ? a : b;
                dir[m] = new Vector3d[mesh.MaxVertexID];
                foreach (int v in mesh.VertexIndices())
                    dir[m][v] = new Vector3d(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5);
            }

            BooleanVolumeGradient gp = RunMoments(Perturb(a, dir[0], h), Perturb(b, dir[1], h), op, true, true, true, wC, wL);
            BooleanVolumeGradient gm = RunMoments(Perturb(a, dir[0], -h), Perturb(b, dir[1], -h), op, true, true, true, wC, wL);
            double inv2h = 0.5 / h;

            // 1. Per-vertex directional derivatives
            AssertRelClose(Directional(g.Gradient, dir), (gp.Volume - gm.Volume) * inv2h, tol, $"{frameName}/{op} dV", s2);
            AssertRelClose(Directional(g.WeightedGradient, dir), (gp.WeightedIntegral - gm.WeightedIntegral) * inv2h, tol, $"{frameName}/{op} dW", s2);
            for (int k = 0; k < 3; ++k) {
                double dM1 = Directional(g.FirstMomentGradient[k], dir);
                double fdM1 = (gp.FirstMoment[k] - gm.FirstMoment[k]) * inv2h;
                if (!isUtm)
                    AssertRelClose(dM1, fdM1, tol, $"{frameName}/{op} dM1[{k}]", s3);

                Vector3d[][] comG = g.CenterOfMassGradient(k, out Vector3d[][] comB);
                AssertRelClose(Directional(comG, dir), (gp.CenterOfMass[k] - gm.CenterOfMass[k]) * inv2h, tol, $"{frameName}/{op} dCoM[{k}]", 1.0);
                Assert.True(comB[0].Concat(comB[1]).Max(v => v.MaxAbs) < 1e-11, $"{frameName}/{op} dCoM bound tight");
            }
            for (int c = 0; c < 6; ++c) {
                if (!isUtm)
                    AssertRelClose(Directional(g.SecondMomentGradient[c], dir), (gp.SecondMoment[c] - gm.SecondMoment[c]) * inv2h, tol, $"{frameName}/{op} dM2[{c}]", s4);
                Vector3d[][] cmG = g.CentralSecondMomentGradient(c, out Vector3d[][] cmB);
                AssertRelClose(Directional(cmG, dir), (gp.CentralSecondMoment[c] - gm.CentralSecondMoment[c]) * inv2h, tol, $"{frameName}/{op} dM2cm[{c}]", s4);
                Vector3d[][] inG = g.InertiaTensorGradient(c, out Vector3d[][] inB);
                AssertRelClose(Directional(inG, dir), (gp.InertiaTensor[c] - gm.InertiaTensor[c]) * inv2h, tol, $"{frameName}/{op} dI[{c}]", s4);
                Assert.True(inB[0].Concat(inB[1]).Max(v => v.MaxAbs) < 1e-11 * s4, $"{frameName}/{op} dI bound tight");
            }

            // 2. SE(3) rigid-body pullback on mesh 1 about a local pivot (mesh 1's center — zero UTM cancellation)
            Vector3d pivot = b.CachedBounds.Center;
            var se3V = BooleanVolumeGradient.PullbackSE3(g.Gradient[1], b, pivot, g.GradientBound[1]);
            var se3Com0 = BooleanVolumeGradient.PullbackSE3(g.CenterOfMassGradient(0, out var c0b)[1], b, pivot, c0b[1]);
            var se3I3 = BooleanVolumeGradient.PullbackSE3(g.InertiaTensorGradient(3, out var i3b)[1], b, pivot, i3b[1]);
            var se3W = BooleanVolumeGradient.PullbackSE3(g.WeightedGradient[1], b, pivot, g.WeightedGradientBound[1]);

            // Check translation (x, y, z) and rotation (wx, wy, wz) of mesh 1
            for (int axis = 0; axis < 3; ++axis) {
                Vector3d eAxis = Vector3d.Zero;
                eAxis[axis] = 1.0;

                // Translation FD
                BooleanVolumeGradient tp = RunMoments(a, RigidTransform(b, pivot, h * eAxis, Vector3d.Zero), op, true, true, true, wC, wL);
                BooleanVolumeGradient tm = RunMoments(a, RigidTransform(b, pivot, -h * eAxis, Vector3d.Zero), op, true, true, true, wC, wL);
                AssertRelClose(se3V.Translation[axis], (tp.Volume - tm.Volume) * inv2h, tol, $"{frameName}/{op} SE3 t[{axis}] V", s2);
                AssertRelClose(se3Com0.Translation[axis], (tp.CenterOfMass.x - tm.CenterOfMass.x) * inv2h, tol, $"{frameName}/{op} SE3 t[{axis}] CoM.x", 1.0);
                AssertRelClose(se3I3.Translation[axis], (tp.InertiaTensor.XY - tm.InertiaTensor.XY) * inv2h, tol, $"{frameName}/{op} SE3 t[{axis}] I.xy", s4);
                AssertRelClose(se3W.Translation[axis], (tp.WeightedIntegral - tm.WeightedIntegral) * inv2h, tol, $"{frameName}/{op} SE3 t[{axis}] W", s2);

                // Rotation FD
                BooleanVolumeGradient rp = RunMoments(a, RigidTransform(b, pivot, Vector3d.Zero, hAng * eAxis), op, true, true, true, wC, wL);
                BooleanVolumeGradient rm = RunMoments(a, RigidTransform(b, pivot, Vector3d.Zero, -hAng * eAxis), op, true, true, true, wC, wL);
                double inv2ha = 0.5 / hAng;
                AssertRelClose(se3V.Rotation[axis], (rp.Volume - rm.Volume) * inv2ha, tol, $"{frameName}/{op} SE3 w[{axis}] V", s3);
                AssertRelClose(se3Com0.Rotation[axis], (rp.CenterOfMass.x - rm.CenterOfMass.x) * inv2ha, tol, $"{frameName}/{op} SE3 w[{axis}] CoM.x", s1);
                AssertRelClose(se3I3.Rotation[axis], (rp.InertiaTensor.XY - rm.InertiaTensor.XY) * inv2ha, tol, $"{frameName}/{op} SE3 w[{axis}] I.xy", s5);
                AssertRelClose(se3W.Rotation[axis], (rp.WeightedIntegral - rm.WeightedIntegral) * inv2ha, tol, $"{frameName}/{op} SE3 w[{axis}] W", s3);
            }

            // 3. PullbackParameters: 2-parameter family (theta0 = uniform scale about pivot, theta1 = +y translation)
            if (!isUtm) {
                double[] dParamsV = BooleanVolumeGradient.PullbackParameters(
                    g.Gradient[1],
                    v => new[] { b.GetVertex(v) - pivot, new Vector3d(0, 1, 0) },
                    2);
                double h0 = 1.0 / 262144.0;
                DMesh3 ScaleAbout(DMesh3 src, double factor)
                {
                    var d = new DMesh3(src);
                    foreach (int v in d.VertexIndices())
                        d.SetVertex(v, pivot + factor * (d.GetVertex(v) - pivot));
                    return d;
                }
                BooleanVolumeGradient sp = RunMoments(a, ScaleAbout(b, 1.0 + h0), op, false, false, false);
                BooleanVolumeGradient sm = RunMoments(a, ScaleAbout(b, 1.0 - h0), op, false, false, false);
                AssertRelClose(dParamsV[0], (sp.Volume - sm.Volume) / (2.0 * h0), tol, $"{frameName}/{op} PullbackParameters[0]", s3);
                AssertRelClose(dParamsV[1], se3V.Translation.y, 1e-13, $"{frameName}/{op} PullbackParameters[1]", s2);
            }

            // On UTM specifically, verify local certified bounds stayed tiny (CoM bound is ~1 ulp of 5.5e6; shift-invariant bounds < 1e-11)
            if (isUtm) {
                Assert.True(g.CenterOfMassBound.MaxAbs < 1e-14 * g.CenterOfMass.MaxAbs, $"UTM CoM bound {g.CenterOfMassBound}");
                Assert.True(g.CentralSecondMomentBound.MaxAbs < 1e-11, $"UTM M2cm bound {g.CentralSecondMomentBound.MaxAbs}");
                Assert.True(g.InertiaTensorBound.MaxAbs < 1e-11, $"UTM I bound {g.InertiaTensorBound.MaxAbs}");
                Assert.True(se3V.TranslationBound.MaxAbs < 1e-11, $"UTM SE3 t bound {se3V.TranslationBound}");
                Assert.True(se3V.RotationBound.MaxAbs < 1e-11, $"UTM SE3 w bound {se3V.RotationBound}");
                output.WriteLine($"UTM {op}: CoM bound={g.CenterOfMassBound.MaxAbs:E2}, I bound={g.InertiaTensorBound.MaxAbs:E2}, SE3 w bound={se3V.RotationBound.MaxAbs:E2}");
            }
        }

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Similarities_All_PowersOfTwoAreBitIdentical_OthersEquivariantWithinTolerance(string simName)
        {
            Similarity s = Similarity.ByName(simName);
            DMesh3 a = Fx.Unit(), b = Fx.RotatedBox();
            DMesh3 aT = Invariance.Transformed(a, s), bT = Invariance.Transformed(b, s);

            double wC = 1.5;
            Vector3d wL = new Vector3d(0.5, -1.25, 0.75);
            Vector3d wLT = s.IsExact ? (wL / s.Scale) : ((s.Rotation * wL) / s.Scale);
            double wCT = s.IsExact ? wC : (wC - wLT.Dot(s.Translation));

            foreach (Ops op in new[] { Ops.Union, Ops.Difference }) {
                BooleanVolumeGradient g = RunMoments(a, b, op, true, true, true, wC, wL);
                BooleanVolumeGradient gs = RunMoments(aT, bT, op, true, true, true, wCT, wLT);

                double s1 = s.Scale;
                double s2 = s1 * s1;
                double s3 = s2 * s1;
                double s4 = s2 * s2;
                double s5 = s4 * s1;

                Vector3d pivot = new Vector3d(0.5, 0.5, 0.5);
                Vector3d pivotT = s.Apply(pivot);

                if (s.IsExact) {
                    // Exact 2^k scaling: bit-identical across every moment, tensor, weighted integral, gradient, pullback, and bound
                    Assert.Equal(g.Volume * s3, gs.Volume);
                    Assert.Equal(g.VolumeBound * s3, gs.VolumeBound);
                    Assert.Equal(g.WeightedIntegral * s3, gs.WeightedIntegral);
                    Assert.Equal(g.WeightedIntegralBound * s3, gs.WeightedIntegralBound);
                    for (int m = 0; m < 2; ++m)
                        for (int v = 0; v < g.WeightedGradient[m].Length; ++v)
                            for (int j = 0; j < 3; ++j) {
                                Assert.Equal(g.WeightedGradient[m][v][j] * s2, gs.WeightedGradient[m][v][j]);
                                Assert.Equal(g.WeightedGradientBound[m][v][j] * s2, gs.WeightedGradientBound[m][v][j]);
                            }
                    for (int k = 0; k < 3; ++k) {
                        Assert.Equal(g.ShiftedFirstMoment[k] * s4, gs.ShiftedFirstMoment[k]);
                        Assert.Equal(g.ShiftedFirstMomentBound[k] * s4, gs.ShiftedFirstMomentBound[k]);
                        Assert.Equal(g.FirstMoment[k] * s4, gs.FirstMoment[k]);
                        Assert.Equal(g.FirstMomentBound[k] * s4, gs.FirstMomentBound[k]);
                        Assert.Equal(g.CenterOfMass[k] * s1, gs.CenterOfMass[k]);
                        Assert.Equal(g.CenterOfMassBound[k] * s1, gs.CenterOfMassBound[k]);
                    }
                    for (int c = 0; c < 6; ++c) {
                        Assert.Equal(g.ShiftedSecondMoment[c] * s5, gs.ShiftedSecondMoment[c]);
                        Assert.Equal(g.ShiftedSecondMomentBound[c] * s5, gs.ShiftedSecondMomentBound[c]);
                        Assert.Equal(g.SecondMoment[c] * s5, gs.SecondMoment[c]);
                        Assert.Equal(g.SecondMomentBound[c] * s5, gs.SecondMomentBound[c]);
                        Assert.Equal(g.CentralSecondMoment[c] * s5, gs.CentralSecondMoment[c]);
                        Assert.Equal(g.CentralSecondMomentBound[c] * s5, gs.CentralSecondMomentBound[c]);
                        Assert.Equal(g.InertiaTensor[c] * s5, gs.InertiaTensor[c]);
                        Assert.Equal(g.InertiaTensorBound[c] * s5, gs.InertiaTensorBound[c]);
                    }
                    for (int k = 0; k < 3; ++k) {
                        Vector3d[][] cG = g.CenterOfMassGradient(k, out var cB);
                        Vector3d[][] cGs = gs.CenterOfMassGradient(k, out var cBs);
                        for (int m = 0; m < 2; ++m)
                            for (int v = 0; v < cG[m].Length; ++v)
                                for (int j = 0; j < 3; ++j) {
                                    Assert.Equal(g.ShiftedFirstMomentGradient[k][m][v][j] * s3, gs.ShiftedFirstMomentGradient[k][m][v][j]);
                                    Assert.Equal(g.ShiftedFirstMomentGradientBound[k][m][v][j] * s3, gs.ShiftedFirstMomentGradientBound[k][m][v][j]);
                                    Assert.Equal(g.FirstMomentGradient[k][m][v][j] * s3, gs.FirstMomentGradient[k][m][v][j]);
                                    Assert.Equal(g.FirstMomentGradientBound[k][m][v][j] * s3, gs.FirstMomentGradientBound[k][m][v][j]);
                                    Assert.Equal(cG[m][v][j], cGs[m][v][j]);
                                    Assert.Equal(cB[m][v][j], cBs[m][v][j]);
                                }
                    }
                    for (int c = 0; c < 6; ++c) {
                        Vector3d[][] iG = g.InertiaTensorGradient(c, out var iB);
                        Vector3d[][] iGs = gs.InertiaTensorGradient(c, out var iBs);
                        for (int m = 0; m < 2; ++m)
                            for (int v = 0; v < iG[m].Length; ++v)
                                for (int j = 0; j < 3; ++j) {
                                    Assert.Equal(g.ShiftedSecondMomentGradient[c][m][v][j] * s4, gs.ShiftedSecondMomentGradient[c][m][v][j]);
                                    Assert.Equal(g.ShiftedSecondMomentGradientBound[c][m][v][j] * s4, gs.ShiftedSecondMomentGradientBound[c][m][v][j]);
                                    Assert.Equal(iG[m][v][j] * s4, iGs[m][v][j]);
                                    Assert.Equal(iB[m][v][j] * s4, iBs[m][v][j]);
                                }
                    }
                    var r0 = BooleanVolumeGradient.PullbackSE3(g.Gradient[1], b, pivot, g.GradientBound[1]);
                    var rS = BooleanVolumeGradient.PullbackSE3(gs.Gradient[1], bT, pivotT, gs.GradientBound[1]);
                    for (int k = 0; k < 3; ++k) {
                        Assert.Equal(r0.Translation[k] * s2, rS.Translation[k]);
                        Assert.Equal(r0.TranslationBound[k] * s2, rS.TranslationBound[k]);
                        Assert.Equal(r0.Rotation[k] * s3, rS.Rotation[k]);
                        Assert.Equal(r0.RotationBound[k] * s3, rS.RotationBound[k]);
                    }
                } else {
                    // Equivariance under arbitrary similarity (rotation, translation, UTM offset, decimal scale)
                    Vector3d expectedCom = s.Apply(g.CenterOfMass);
                    double comErr = (gs.CenterOfMass - expectedCom).Length / Math.Max(s1, expectedCom.Length);
                    Assert.True(comErr < 1e-6, $"{simName}/{op}: CoM rel err {comErr:E3}");
                    Assert.True(gs.CenterOfMassBound.MaxAbs <= 1e-11 * Math.Max(s1, expectedCom.Length));

                    double wErr = Math.Abs(gs.WeightedIntegral / s3 - g.WeightedIntegral) / Math.Max(1.0, Math.Abs(g.WeightedIntegral));
                    Assert.True(wErr < 1e-6, $"{simName}/{op}: WeightedIntegral rel err {wErr:E3}");
                    double wBoundScale = Math.Max(1.0, Math.Abs(wCT)) * s3;
                    Assert.True(gs.WeightedIntegralBound <= 1e-11 * wBoundScale,
                        $"{simName}/{op}: WeightedIntegralBound {gs.WeightedIntegralBound:E3} > {1e-11 * wBoundScale:E3}");

                    Matrix3d R = s.Rotation;
                    for (int m = 0; m < 2; ++m)
                        for (int v = 0; v < g.WeightedGradient[m].Length; ++v) {
                            Vector3d wgBack = R.Transpose() * gs.WeightedGradient[m][v] / s2;
                            Assert.True((wgBack - g.WeightedGradient[m][v]).Length < 1e-6,
                                $"{simName}/{op}: WeightedGradient[{m}][{v}] err {(wgBack - g.WeightedGradient[m][v]).Length:E3}");
                        }

                    Matrix3d expectedM2cm = R * g.CentralSecondMoment.ToMatrix3d() * R.Transpose() * s5;
                    Matrix3d actualM2cm = gs.CentralSecondMoment.ToMatrix3d();
                    Matrix3d expectedI = R * g.InertiaTensor.ToMatrix3d() * R.Transpose() * s5;
                    Matrix3d actualI = gs.InertiaTensor.ToMatrix3d();
                    for (int i = 0; i < 3; ++i)
                        for (int j = 0; j < 3; ++j) {
                            Assert.True(Math.Abs(actualM2cm[i, j] - expectedM2cm[i, j]) <= 1e-6 * s5, $"{simName}/{op}: M2cm[{i},{j}]");
                            Assert.True(Math.Abs(actualI[i, j] - expectedI[i, j]) <= 1e-6 * s5, $"{simName}/{op}: I[{i},{j}]");
                        }
                    Assert.True(gs.CentralSecondMomentBound.MaxAbs <= 1e-11 * s5);
                    Assert.True(gs.InertiaTensorBound.MaxAbs <= 1e-11 * s5);

                    var r0 = BooleanVolumeGradient.PullbackSE3(g.Gradient[1], b, pivot, g.GradientBound[1]);
                    var rS = BooleanVolumeGradient.PullbackSE3(gs.Gradient[1], bT, pivotT, gs.GradientBound[1]);
                    Vector3d tBack = R.Transpose() * rS.Translation / s2;
                    Vector3d wBack = R.Transpose() * rS.Rotation / s3;
                    Assert.True((tBack - r0.Translation).Length < 1e-6, $"{simName}/{op}: SE3 t err {(tBack - r0.Translation).Length:E3}");
                    Assert.True((wBack - r0.Rotation).Length < 1e-6, $"{simName}/{op}: SE3 w err {(wBack - r0.Rotation).Length:E3}");
                    Assert.True(rS.TranslationBound.MaxAbs <= 1e-11 * s2);
                    Assert.True(rS.RotationBound.MaxAbs <= 1e-11 * s3);
                }
            }
        }

        [Fact]
        public void Reuse_TogglingMomentFlagsOnOneInstance_ResetsCleanlyAndMatchesBits()
        {
            DMesh3 a = Fx.Unit(), b = Fx.RotatedBox();
            var boolean = new ExactMeshBoolean(a, b, Ops.Union) { RetainClassification = true };
            Assert.True(boolean.Compute(), boolean.Error);

            var g = new BooleanVolumeGradient(boolean);
            Assert.True(g.Compute(), g.Error);
            string off1 = AllBits(g);

            g.ComputeFirstMoment = true;
            Assert.True(g.Compute(), g.Error);
            Assert.NotNull(g.FirstMomentGradient);
            Assert.Null(g.SecondMomentGradient);
            Assert.Null(g.WeightedGradient);
            string m1Only = AllBits(g);

            g.ComputeSecondMoment = true;
            g.ComputeWeightedIntegral = true;
            g.WeightConstant = 1.5;
            g.WeightLinear = new Vector3d(0.25, -0.5, 1.0);
            Assert.True(g.Compute(), g.Error);
            Assert.NotNull(g.SecondMomentGradient);
            Assert.NotNull(g.WeightedGradient);
            string all1 = AllBits(g);

            // Turn all moment flags back off: every moment field must reset and volume bits must match off1 identically
            g.ComputeFirstMoment = false;
            g.ComputeSecondMoment = false;
            g.ComputeWeightedIntegral = false;
            Assert.True(g.Compute(), g.Error);
            Assert.Equal(off1, AllBits(g));

            // Turn all back on: bit-identical to all1
            g.ComputeFirstMoment = true;
            g.ComputeSecondMoment = true;
            g.ComputeWeightedIntegral = true;
            Assert.True(g.Compute(), g.Error);
            Assert.Equal(all1, AllBits(g));
            Assert.NotEqual(m1Only, all1);
        }

        [Fact]
        public void Determinism_RepeatedRuns_GiveIdenticalBits()
        {
            foreach (bool flush in new[] { false, true }) {
                DMesh3 a = Fx.Unit();
                DMesh3 b = flush ? BooleanFuzzShapes.Box(0.5, 0.25, 0.5, 1.5, 0.75, 1) : Fx.RotatedBox();
                string first = AllBits(RunMoments(a, b, Ops.Difference, true, true, true, 0.5, new Vector3d(1, -2, 3)));
                for (int r = 0; r < 3; ++r)
                    Assert.Equal(first, AllBits(RunMoments(a, b, Ops.Difference, true, true, true, 0.5, new Vector3d(1, -2, 3))));
            }
        }

        [Fact]
        public void EdgeCases_EmptyResult_FlushContacts_ReorientedUncut_FallbackPath_AndGuards()
        {
            // 1. Disjoint intersection -> zero moments, zero bounds, zero gradient helpers without exception
            DMesh3 a = Fx.Unit(), far = BooleanFuzzShapes.Box(10, 10, 10, 11, 11, 11);
            BooleanVolumeGradient empty = RunMoments(a, far, Ops.Intersection, true, true, true, 1.0, new Vector3d(1, 2, 3));
            Assert.Equal(0.0, empty.Volume);
            Assert.Equal(0.0, empty.VolumeBound);
            Assert.Equal(Vector3d.Zero, empty.FirstMoment);
            Assert.Equal(Vector3d.Zero, empty.CenterOfMass);
            Assert.Equal(0.0, empty.SecondMoment.MaxAbs);
            Assert.Equal(0.0, empty.CentralSecondMoment.MaxAbs);
            Assert.Equal(0.0, empty.InertiaTensor.MaxAbs);
            Assert.Equal(0.0, empty.WeightedIntegral);
            Vector3d[][] zCom = empty.CenterOfMassGradient(0, out var zComB);
            Vector3d[][] zIn = empty.InertiaTensorGradient(0, out var zInB);
            Assert.All(zCom[0], v => Assert.Equal(Vector3d.Zero, v));
            Assert.All(zComB[0], v => Assert.Equal(Vector3d.Zero, v));
            Assert.All(zIn[0], v => Assert.Equal(Vector3d.Zero, v));
            Assert.All(zInB[0], v => Assert.Equal(Vector3d.Zero, v));

            // 2. Flush contacts preserved with moments enabled
            DMesh3 flushB = BooleanFuzzShapes.Box(0.5, 0.25, 0.5, 1.5, 0.75, 1);
            BooleanVolumeGradient flushG = RunMoments(a, flushB, Ops.Union, true, true, false);
            Assert.NotEmpty(flushG.Contacts);
            Assert.True(flushG.Volume > 1.0);

            // 3. Cyclically permuted triangle corners on input mesh (cyclic corner-order invariance of uncut moment gradients)
            DMesh3 permA = new DMesh3();
            foreach (int v in a.VertexIndices())
                permA.AppendVertex(a.GetVertex(v));
            foreach (int tid in a.TriangleIndices()) {
                Index3i t = a.GetTriangle(tid);
                permA.AppendTriangle(t.b, t.c, t.a); // cyclic shift preserves outward orientation
            }
            BooleanVolumeGradient gCanon = RunMoments(a, Fx.RotatedBox(), Ops.Difference, true, true, false);
            BooleanVolumeGradient gPerm = RunMoments(permA, Fx.RotatedBox(), Ops.Difference, true, true, false);
            Assert.Equal(gCanon.Volume, gPerm.Volume, 13);
            for (int k = 0; k < 3; ++k)
                for (int v = 0; v < gCanon.FirstMomentGradient[k][0].Length; ++v)
                    Assert.True((gCanon.FirstMomentGradient[k][0][v] - gPerm.FirstMomentGradient[k][0][v]).Length < 1e-12,
                        $"permuted uncut M1 grad mismatch at k={k} v={v}");
            for (int c = 0; c < 6; ++c)
                for (int v = 0; v < gCanon.SecondMomentGradient[c][0].Length; ++v)
                    Assert.True((gCanon.SecondMomentGradient[c][0][v] - gPerm.SecondMomentGradient[c][0][v]).Length < 1e-12,
                        $"permuted uncut M2 grad mismatch at c={c} v={v}");

            // 4a. Fallback !FastVolumeUsed path at subnormal scale (~ 2^-1030 forces try_two_diff -> false)
            double tiny = ExactPoint3.ScaleB(1.0, -1030);
            DMesh3 tinyA = BooleanFuzzShapes.Box(0, 0, 0, 16 * tiny, 16 * tiny, 16 * tiny);
            DMesh3 tinyB = BooleanFuzzShapes.Box(8 * tiny, 0, 0, 24 * tiny, 16 * tiny, 16 * tiny);
            var tinyBool = new ExactMeshBoolean(tinyA, tinyB, Ops.Union) { RetainClassification = true };
            Assert.True(tinyBool.Compute(), tinyBool.Error);
            var tinyG = new BooleanVolumeGradient(tinyBool) { ComputeFirstMoment = true, ComputeSecondMoment = true };
            Assert.True(tinyG.Compute(), tinyG.Error);
            Assert.False(tinyG.FastVolumeUsed);
            Vector3d exactTinyCom = new Vector3d(12 * tiny, 8 * tiny, 8 * tiny);
            for (int k = 0; k < 3; ++k) {
                Assert.True(Math.Abs(tinyG.CenterOfMass[k] - exactTinyCom[k]) <= tinyG.CenterOfMassBound[k],
                    $"subnormal CoM[{k}]: {tinyG.CenterOfMass[k]:R} +- {tinyG.CenterOfMassBound[k]:E2}, expected {exactTinyCom[k]:R}");
                Assert.True(tinyG.CenterOfMassBound[k] <= 1e-12 * exactTinyCom[k]);
            }

            // 4b. Fallback !FastVolumeUsed path at O(1) scale: intersection of two crossing bars where EVERY output vertex
            // is a constructed intersection point (hasOrigin == false -> FastVolumeUsed == false), checking M1, M2, W & FD gradients!
            DMesh3 barX = BooleanFuzzShapes.Box(-2, 0.1, 0.2, 3, 1.1, 0.9);
            DMesh3 barY = BooleanFuzzShapes.Box(0.3, -2, 0.0, 1.5, 3, 1.2);
            double wCBar = 1.5;
            Vector3d wLBar = new Vector3d(0.75, -0.5, 1.25);
            BooleanVolumeGradient fbG = RunMoments(barX, barY, Ops.Intersection, true, true, true, wCBar, wLBar);
            Assert.False(fbG.FastVolumeUsed);
            BoxMomentsExact(0.3, 1.5, 0.1, 1.1, 0.2, 0.9, out double fbV, out Vector3d fbM1, out var fbM2);
            Vector3d fbCom = fbM1 / fbV;
            var fbM2cm = new BooleanVolumeGradient.Symmetric3(
                fbM2.XX - fbV * fbCom.x * fbCom.x, fbM2.YY - fbV * fbCom.y * fbCom.y, fbM2.ZZ - fbV * fbCom.z * fbCom.z,
                fbM2.XY - fbV * fbCom.x * fbCom.y, fbM2.XZ - fbV * fbCom.x * fbCom.z, fbM2.YZ - fbV * fbCom.y * fbCom.z);
            var fbI = new BooleanVolumeGradient.Symmetric3(
                fbM2cm.YY + fbM2cm.ZZ, fbM2cm.XX + fbM2cm.ZZ, fbM2cm.XX + fbM2cm.YY,
                -fbM2cm.XY, -fbM2cm.XZ, -fbM2cm.YZ);
            AssertWithinBound(fbG.Volume, fbG.VolumeBound, fbV, 1e-13, "fb V");
            for (int k = 0; k < 3; ++k) {
                AssertWithinBound(fbG.FirstMoment[k], fbG.FirstMomentBound[k], fbM1[k], 1e-13 * Math.Max(1, fbM1.Length), $"fb M1[{k}]");
                AssertWithinBound(fbG.CenterOfMass[k], fbG.CenterOfMassBound[k], fbCom[k], 1e-13 * Math.Max(1, fbCom.Length), $"fb CoM[{k}]");
            }
            for (int c = 0; c < 6; ++c) {
                AssertWithinBound(fbG.SecondMoment[c], fbG.SecondMomentBound[c], fbM2[c], 1e-13 * Math.Max(1, fbM2.MaxAbs), $"fb M2[{c}]");
                AssertWithinBound(fbG.CentralSecondMoment[c], fbG.CentralSecondMomentBound[c], fbM2cm[c], 1e-13 * Math.Max(1, fbM2cm.MaxAbs), $"fb M2cm[{c}]");
                AssertWithinBound(fbG.InertiaTensor[c], fbG.InertiaTensorBound[c], fbI[c], 1e-13 * Math.Max(1, fbI.MaxAbs), $"fb I[{c}]");
            }
            AssertWithinBound(fbG.WeightedIntegral, fbG.WeightedIntegralBound, wCBar * fbV + wLBar.Dot(fbM1), 1e-12, "fb W");
            // Verify !FastVolumeUsed gradients against central FD (moving barY rigidly along x and z)
            double hFb = 1.0 / 262144.0;
            Vector3d fbPivot = barY.CachedBounds.Center;
            BooleanVolumeGradient fbXp = RunMoments(barX, RigidTransform(barY, fbPivot, new Vector3d(hFb, 0, 0), Vector3d.Zero), Ops.Intersection, true, true, true, wCBar, wLBar);
            BooleanVolumeGradient fbXm = RunMoments(barX, RigidTransform(barY, fbPivot, new Vector3d(-hFb, 0, 0), Vector3d.Zero), Ops.Intersection, true, true, true, wCBar, wLBar);
            var fbSe3M1x = BooleanVolumeGradient.PullbackSE3(fbG.FirstMomentGradient[0][1], barY, fbPivot, fbG.FirstMomentGradientBound[0][1]);
            var fbSe3M2xy = BooleanVolumeGradient.PullbackSE3(fbG.SecondMomentGradient[3][1], barY, fbPivot, fbG.SecondMomentGradientBound[3][1]);
            var fbSe3W = BooleanVolumeGradient.PullbackSE3(fbG.WeightedGradient[1], barY, fbPivot, fbG.WeightedGradientBound[1]);
            AssertRelClose(fbSe3M1x.Translation.x, (fbXp.FirstMoment.x - fbXm.FirstMoment.x) / (2 * hFb), 1e-8, "fb SE3 M1.x");
            AssertRelClose(fbSe3M2xy.Translation.x, (fbXp.SecondMoment.XY - fbXm.SecondMoment.XY) / (2 * hFb), 1e-8, "fb SE3 M2.xy");
            AssertRelClose(fbSe3W.Translation.x, (fbXp.WeightedIntegral - fbXm.WeightedIntegral) / (2 * hFb), 1e-8, "fb SE3 W");

            // 4c. Extreme subnormal scales (2^-300, 2^-360, 2^-400): ShiftedFirstMoment (~ 2^-1600) and even
            // ShiftedFirstMomentGradient (~ 2^-1200) underflow to 0, while normalized accumulators keep O(1)
            // CenterOfMassGradient bit-identical to scale 1 with tight bounds!
            BooleanVolumeGradient gUnit = RunMoments(a, Fx.RotatedBox(), Ops.Union, true, true, false);
            foreach (int exp in new[] { -300, -360, -400 }) {
                double sSmall = ExactPoint3.ScaleB(1.0, exp);
                DMesh3 aSmall = BooleanFuzzShapes.Map(a, p => p * sSmall);
                DMesh3 bSmall = BooleanFuzzShapes.Map(Fx.RotatedBox(), p => p * sSmall);
                BooleanVolumeGradient gSmall = RunMoments(aSmall, bSmall, Ops.Union, true, false, false);
                for (int k = 0; k < 3; ++k) {
                    Vector3d[][] cUnit = gUnit.CenterOfMassGradient(k, out var cbUnit);
                    Vector3d[][] cSmall = gSmall.CenterOfMassGradient(k, out var cbSmall);
                    for (int m = 0; m < 2; ++m)
                        for (int v = 0; v < cUnit[m].Length; ++v)
                            for (int j = 0; j < 3; ++j) {
                                Assert.Equal(cUnit[m][v][j], cSmall[m][v][j]);
                                Assert.Equal(cbUnit[m][v][j], cbSmall[m][v][j]);
                                Assert.True(cbSmall[m][v][j] < 1e-12, $"2^{exp} CoM grad bound too loose: {cbSmall[m][v][j]:E3}");
                            }
                }
            }
            // Also check CentralSecondMomentGradient and InertiaTensorGradient at 2^-220 (s^4 = 2^-880 keeps ~1e-21*s^4 bounds strictly normal while M2 ~ 2^-1100 underflows to 0!)
            double s220 = ExactPoint3.ScaleB(1.0, -220);
            double s220_4 = ExactPoint3.ScaleB(1.0, -880);
            BooleanVolumeGradient g220 = RunMoments(BooleanFuzzShapes.Map(a, p => p * s220), BooleanFuzzShapes.Map(Fx.RotatedBox(), p => p * s220), Ops.Union, true, true, false);
            for (int c = 0; c < 6; ++c) {
                Vector3d[][] cmUnit = gUnit.CentralSecondMomentGradient(c, out var cmbUnit);
                Vector3d[][] cm220 = g220.CentralSecondMomentGradient(c, out var cmb220);
                Vector3d[][] inUnit = gUnit.InertiaTensorGradient(c, out var inbUnit);
                Vector3d[][] in220 = g220.InertiaTensorGradient(c, out var inb220);
                for (int m = 0; m < 2; ++m)
                    for (int v = 0; v < cmUnit[m].Length; ++v)
                        for (int j = 0; j < 3; ++j) {
                            Assert.Equal(cmUnit[m][v][j] * s220_4, cm220[m][v][j]);
                            Assert.Equal(cmbUnit[m][v][j] * s220_4, cmb220[m][v][j]);
                            Assert.Equal(inUnit[m][v][j] * s220_4, in220[m][v][j]);
                            Assert.Equal(inbUnit[m][v][j] * s220_4, inb220[m][v][j]);
                        }
            }

            // 4d. Moment overflow while Volume and Gradient remain finite (scale 2^260: V ~ 2^780 ok, M1 ~ 2^1040 overflows)
            double sBig = ExactPoint3.ScaleB(1.0, 260);
            DMesh3 aBig = BooleanFuzzShapes.Map(a, p => p * sBig);
            DMesh3 bBig = BooleanFuzzShapes.Map(Fx.ShiftedBox(), p => p * sBig);
            var bigBool = new ExactMeshBoolean(aBig, bBig, Ops.Union) { RetainClassification = true };
            Assert.True(bigBool.Compute(), bigBool.Error);
            var bigVolOnly = new BooleanVolumeGradient(bigBool);
            Assert.True(bigVolOnly.Compute(), bigVolOnly.Error);
            var bigM1 = new BooleanVolumeGradient(bigBool) { ComputeFirstMoment = true };
            Assert.False(bigM1.Compute());
            Assert.Contains("double range", bigM1.Error);

            // 5. Non-finite weights fail cleanly
            var okBool = new ExactMeshBoolean(a, Fx.RotatedBox(), Ops.Union) { RetainClassification = true };
            Assert.True(okBool.Compute());
            var badW1 = new BooleanVolumeGradient(okBool) { ComputeWeightedIntegral = true, WeightConstant = double.NaN };
            Assert.False(badW1.Compute());
            Assert.Contains("finite", badW1.Error);
            var badW2 = new BooleanVolumeGradient(okBool) { ComputeWeightedIntegral = true, WeightLinear = new Vector3d(0, double.PositiveInfinity, 0) };
            Assert.False(badW2.Compute());
            Assert.Contains("finite", badW2.Error);

            // 6. API guard exceptions
            var plain = new BooleanVolumeGradient(okBool);
            Assert.True(plain.Compute());
            Assert.Throws<InvalidOperationException>(() => plain.CenterOfMassGradient(0, out _));
            Assert.Throws<InvalidOperationException>(() => plain.CentralSecondMomentGradient(0, out _));
            Assert.Throws<InvalidOperationException>(() => plain.InertiaTensorGradient(0, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => plain.CenterOfMassGradient(-1, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => plain.CenterOfMassGradient(3, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => plain.CentralSecondMomentGradient(6, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => plain.InertiaTensorGradient(-1, out _));
            var sym = new BooleanVolumeGradient.Symmetric3(1, 2, 3, 4, 5, 6);
            Assert.Throws<ArgumentOutOfRangeException>(() => { double _ = sym[-1]; });
            Assert.Throws<ArgumentOutOfRangeException>(() => { double _ = sym[6]; });
            Assert.Throws<ArgumentNullException>(() => BooleanVolumeGradient.PullbackSE3(null, a, Vector3d.Zero));
            Assert.Throws<ArgumentNullException>(() => BooleanVolumeGradient.PullbackSE3(plain.Gradient[0], null, Vector3d.Zero));
            Assert.Throws<ArgumentException>(() => BooleanVolumeGradient.PullbackSE3(new Vector3d[1], a, Vector3d.Zero));
            Assert.Throws<ArgumentException>(() => BooleanVolumeGradient.PullbackSE3(plain.Gradient[0], a, Vector3d.Zero, new Vector3d[1]));
            Assert.Throws<ArgumentNullException>(() => BooleanVolumeGradient.PullbackParameters(null, _ => null, 1));
            Assert.Throws<ArgumentNullException>(() => BooleanVolumeGradient.PullbackParameters(plain.Gradient[0], null, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => BooleanVolumeGradient.PullbackParameters(plain.Gradient[0], _ => new Vector3d[0], -1));
            Assert.Throws<ArgumentException>(() => BooleanVolumeGradient.PullbackParameters(plain.Gradient[0], _ => new Vector3d[1], 2));

            var nonFinitePivot = BooleanVolumeGradient.PullbackSE3(plain.Gradient[0], a, new Vector3d(double.NaN, 0, 0));
            Assert.True(double.IsPositiveInfinity(nonFinitePivot.TranslationBound.x));
            Assert.True(double.IsPositiveInfinity(nonFinitePivot.RotationBound.z));
        }

        [Fact]
        public void ZeroStraddlingVolumeSliver_SucceedsWithInfiniteCentralBoundsAndNoNaNs()
        {
            // Rotated unit box intersected with a copy shifted by (1 - 3e-16) along its local +x normal:
            // exact volume is ~3e-16 while the interval enclosure on O(1) coordinates straddles 0.
            Matrix3d R = Matrix3d.AxisAngleD(Vector3d.AxisZ, 31) * Matrix3d.AxisAngleD(Vector3d.AxisX, 17);
            DMesh3 boxA = BooleanFuzzShapes.Map(Fx.Unit(), p => R * p);
            Vector3d n = R * Vector3d.AxisX;
            Vector3d shift = (1.0 - 3e-16) * n;
            DMesh3 boxB = BooleanFuzzShapes.Map(boxA, p => p + shift);

            var boolean = new ExactMeshBoolean(boxA, boxB, Ops.Intersection) { RetainClassification = true };
            Assert.True(boolean.Compute(), boolean.Error);

            var volOnly = new BooleanVolumeGradient(boolean);
            Assert.True(volOnly.Compute(), volOnly.Error);
            // Confirm this sliver actually straddles 0 (not empty, and VolumeBound >= |Volume|)
            Assert.True(volOnly.VolumeBound > 0.0 && volOnly.VolumeBound >= Math.Abs(volOnly.Volume),
                $"expected zero-straddling volume, got V={volOnly.Volume:E3} +- {volOnly.VolumeBound:E3}");

            var withMoments = new BooleanVolumeGradient(boolean) { ComputeFirstMoment = true, ComputeSecondMoment = true };
            Assert.True(withMoments.Compute(), withMoments.Error);

            // Volume and VolumeBound stay identical to volume-only (never failed or altered)
            Assert.Equal(volOnly.Volume, withMoments.Volume);
            Assert.Equal(volOnly.VolumeBound, withMoments.VolumeBound);

            // Central quantities degrade cleanly to 0 +- PositiveInfinity with zero NaNs
            Assert.Equal(Vector3d.Zero, withMoments.CenterOfMass);
            Assert.Equal(BooleanVolumeGradient.Symmetric3.Zero, withMoments.CentralSecondMoment);
            Assert.Equal(BooleanVolumeGradient.Symmetric3.Zero, withMoments.InertiaTensor);
            for (int k = 0; k < 3; ++k) {
                Assert.True(double.IsPositiveInfinity(withMoments.CenterOfMassBound[k]));
                Assert.False(double.IsNaN(withMoments.FirstMoment[k]) || double.IsNaN(withMoments.FirstMomentBound[k]));
            }
            for (int c = 0; c < 6; ++c) {
                Assert.True(double.IsPositiveInfinity(withMoments.CentralSecondMomentBound[c]));
                Assert.True(double.IsPositiveInfinity(withMoments.InertiaTensorBound[c]));
                Assert.False(double.IsNaN(withMoments.SecondMoment[c]) || double.IsNaN(withMoments.SecondMomentBound[c]));
            }

            // Helper gradients return (0, +inf) on active vertices and (0, 0) on inactive vertices, with zero NaNs
            bool sawComInf = false, sawCmInf = false, sawInInf = false;
            for (int k = 0; k < 3; ++k) {
                Vector3d[][] cg = withMoments.CenterOfMassGradient(k, out Vector3d[][] cb);
                for (int m = 0; m < 2; ++m)
                    for (int v = 0; v < cg[m].Length; ++v)
                        for (int j = 0; j < 3; ++j) {
                            Assert.Equal(0.0, cg[m][v][j]);
                            Assert.False(double.IsNaN(cb[m][v][j]));
                            if (double.IsPositiveInfinity(cb[m][v][j])) sawComInf = true;
                        }
            }
            for (int c = 0; c < 6; ++c) {
                Vector3d[][] cmg = withMoments.CentralSecondMomentGradient(c, out Vector3d[][] cmb);
                Vector3d[][] ig = withMoments.InertiaTensorGradient(c, out Vector3d[][] ib);
                for (int m = 0; m < 2; ++m)
                    for (int v = 0; v < cmg[m].Length; ++v)
                        for (int j = 0; j < 3; ++j) {
                            Assert.Equal(0.0, cmg[m][v][j]);
                            Assert.Equal(0.0, ig[m][v][j]);
                            Assert.False(double.IsNaN(cmb[m][v][j]) || double.IsNaN(ib[m][v][j]));
                            if (double.IsPositiveInfinity(cmb[m][v][j])) sawCmInf = true;
                            if (double.IsPositiveInfinity(ib[m][v][j])) sawInInf = true;
                        }
            }
            Assert.True(sawComInf, "expected PositiveInfinity CoM gradient bound on active sliver vertices");
            Assert.True(sawCmInf, "expected PositiveInfinity CentralSecondMoment gradient bound on active sliver vertices");
            Assert.True(sawInInf, "expected PositiveInfinity InertiaTensor gradient bound on active sliver vertices");

            // Reuse: turning moments off on the same instance clears infinite bounds and cachedVolStraddlesZero cleanly
            withMoments.ComputeFirstMoment = false;
            withMoments.ComputeSecondMoment = false;
            Assert.True(withMoments.Compute(), withMoments.Error);
            Assert.Equal(Vector3d.Zero, withMoments.CenterOfMassBound);
            Assert.Equal(BooleanVolumeGradient.Symmetric3.Zero, withMoments.CentralSecondMomentBound);
            Assert.Equal(BooleanVolumeGradient.Symmetric3.Zero, withMoments.InertiaTensorBound);
        }

        [Fact]
        public void ExactRationalZeroSlack_FastPathCutPiecesAndFarPivotSE3()
        {
            // Case 1: Overlapping axis-aligned boxes at 1e7 offset on the fast path (with cut pieces).
            // Non-dyadic dimensions produce non-dyadic CoM so rounding error is non-zero (kills halving CenterOfMassBound).
            double O = 10_000_000.0;
            double ax0 = O + 0.1, ax1 = O + 2.4;
            double ay0 = O - 0.7, ay1 = O + 1.6;
            double az0 = O + 0.3, az1 = O + 2.2;
            double bx0 = O + 0.8, bx1 = O + 3.1;
            double by0 = O + 0.2, by1 = O + 2.5;
            double bz0 = O + 0.9, bz1 = O + 2.8;

            DMesh3 boxA = BooleanFuzzShapes.Box(ax0, ay0, az0, ax1, ay1, az1);
            DMesh3 boxB = BooleanFuzzShapes.Box(bx0, by0, bz0, bx1, by1, bz1);
            double wC = 1.3;
            Vector3d wL = new Vector3d(0.7, -0.3, 1.1);

            BoxMomentsExactQ(ax0, ax1, ay0, ay1, az0, az1, out Q vA, out QVec3 m1A, out Q[] m2A);
            BoxMomentsExactQ(bx0, bx1, by0, by1, bz0, bz1, out Q vB, out QVec3 m1B, out Q[] m2B);
            BoxMomentsExactQ(bx0, ax1, by0, ay1, bz0, az1, out Q vI, out QVec3 m1I, out Q[] m2I);

            foreach (Ops op in new[] { Ops.Intersection, Ops.Difference, Ops.Union }) {
                BooleanVolumeGradient g = RunMoments(boxA, boxB, op, true, true, true, wC, wL);
                Assert.True(g.FastVolumeUsed, $"{op} should use fast path with cut pieces");

                Q V = op == Ops.Intersection ? vI : (op == Ops.Difference ? vA - vI : vA + vB - vI);
                QVec3 M1 = op == Ops.Intersection ? m1I : (op == Ops.Difference ? m1A - m1I : m1A + m1B - m1I);
                var M2 = new Q[6];
                for (int c = 0; c < 6; ++c)
                    M2[c] = op == Ops.Intersection ? m2I[c] : (op == Ops.Difference ? m2A[c] - m2I[c] : m2A[c] + m2B[c] - m2I[c]);

                QVec3 CoM = new QVec3(M1.X / V, M1.Y / V, M1.Z / V);
                QVec3 Oq = QVec3.From(g.MomentOrigin);
                QVec3 M1s = M1 - V * Oq;
                Q[] M2s = {
                    M2[0] - Q.FromInt(2) * Oq.X * M1.X + V * Oq.X * Oq.X,
                    M2[1] - Q.FromInt(2) * Oq.Y * M1.Y + V * Oq.Y * Oq.Y,
                    M2[2] - Q.FromInt(2) * Oq.Z * M1.Z + V * Oq.Z * Oq.Z,
                    M2[3] - Oq.X * M1.Y - Oq.Y * M1.X + V * Oq.X * Oq.Y,
                    M2[4] - Oq.X * M1.Z - Oq.Z * M1.X + V * Oq.X * Oq.Z,
                    M2[5] - Oq.Y * M1.Z - Oq.Z * M1.Y + V * Oq.Y * Oq.Z,
                };
                Q[] M2cm = {
                    M2[0] - V * CoM.X * CoM.X,
                    M2[1] - V * CoM.Y * CoM.Y,
                    M2[2] - V * CoM.Z * CoM.Z,
                    M2[3] - V * CoM.X * CoM.Y,
                    M2[4] - V * CoM.X * CoM.Z,
                    M2[5] - V * CoM.Y * CoM.Z,
                };
                Q[] I = {
                    M2cm[1] + M2cm[2], M2cm[0] + M2cm[2], M2cm[0] + M2cm[1],
                    -M2cm[3], -M2cm[4], -M2cm[5]
                };
                Q W = Q.FromDouble(wC) * V + QVec3.Dot(QVec3.From(wL), M1);

                AssertEnclosedExact(g.Volume, g.VolumeBound, V, 1e-12, $"{op} V");
                for (int k = 0; k < 3; ++k) {
                    AssertEnclosedExact(g.ShiftedFirstMoment[k], g.ShiftedFirstMomentBound[k], M1s[k], 1e-11, $"{op} M1s[{k}]");
                    AssertEnclosedExact(g.FirstMoment[k], g.FirstMomentBound[k], M1[k], 1e-5, $"{op} M1[{k}]");
                    AssertEnclosedExact(g.CenterOfMass[k], g.CenterOfMassBound[k], CoM[k], 1e-8, $"{op} CoM[{k}]");
                }
                for (int c = 0; c < 6; ++c) {
                    AssertEnclosedExact(g.ShiftedSecondMoment[c], g.ShiftedSecondMomentBound[c], M2s[c], 1e-10, $"{op} M2s[{c}]");
                    AssertEnclosedExact(g.SecondMoment[c], g.SecondMomentBound[c], M2[c], 1e3, $"{op} M2[{c}]");
                    AssertEnclosedExact(g.CentralSecondMoment[c], g.CentralSecondMomentBound[c], M2cm[c], 1e-10, $"{op} M2cm[{c}]");
                    AssertEnclosedExact(g.InertiaTensor[c], g.InertiaTensorBound[c], I[c], 1e-10, $"{op} I[{c}]");
                }
                AssertEnclosedExact(g.WeightedIntegral, g.WeightedIntegralBound, W, 1e-4, $"{op} W");
            }

            // Tight non-dyadic CoM check at unit scale + thin crossing-bar slab where exact V is positive
            // (~5e-15) and V_hi / V_lo > 3, so 1/V convexity places exact CoM past 0.5 * CenterOfMassBound
            // (deterministically kills halving CenterOfMassBound).
            for (int n = 3; n <= 13; n += 2) {
                double cut = 1.0 / n;
                DMesh3 u = BooleanFuzzShapes.Box(0, 0, 0, 1, 1, 1);
                DMesh3 cBox = BooleanFuzzShapes.Box(0, 0, 0, cut, cut, cut);
                BooleanVolumeGradient gc = RunMoments(u, cBox, Ops.Difference, true, false, false);
                BoxMomentsExactQ(0, 1, 0, 1, 0, 1, out Q vU, out QVec3 m1U, out _);
                BoxMomentsExactQ(0, cut, 0, cut, 0, cut, out Q vC, out QVec3 m1C, out _);
                Q vDiff = vU - vC;
                QVec3 m1Diff = m1U - m1C;
                for (int k = 0; k < 3; ++k)
                    AssertEnclosedExact(gc.CenterOfMass[k], gc.CenterOfMassBound[k], m1Diff[k] / vDiff, 1e-13, $"cut 1/{n} CoM[{k}]");
            }
            bool sawConvexitySlab = false;
            foreach (double t in new[] { 5e-15, 1e-14, 2e-14, 3e-14, 5e-14, 1e-13, 2e-13 }) {
                double zTop = 1.1;
                double zBot = zTop - t;
                DMesh3 slabA = BooleanFuzzShapes.Box(-1.0, 0.2, -50.0, 2.0, 1.2, zTop);
                DMesh3 slabB = BooleanFuzzShapes.Box(0.3, -1.0, zBot, 1.3, 2.0, 2.1);
                BooleanVolumeGradient gs = RunMoments(slabA, slabB, Ops.Intersection, true, false, false);
                if (double.IsInfinity(gs.CenterOfMassBound.z))
                    continue;
                BoxMomentsExactQ(0.3, 1.3, 0.2, 1.2, zBot, zTop, out Q vSlab, out QVec3 m1Slab, out _);
                AssertEnclosedExact(gs.Volume, gs.VolumeBound, vSlab, 1e-11, $"thin slab t={t:E1} V");
                for (int k = 0; k < 3; ++k)
                    AssertEnclosedExact(gs.CenterOfMass[k], gs.CenterOfMassBound[k], m1Slab[k] / vSlab, 1e4, $"thin slab t={t:E1} CoM[{k}]");
                if (gs.VolumeBound > 0.55 * gs.Volume)
                    sawConvexitySlab = true;
            }
            Assert.True(sawConvexitySlab, "expected at least one positive thin slab with VolumeBound > 0.55 * Volume");

            // Case 2: Far-pivot PullbackSE3 (vertices near 1e7 + 0.1, pivot at (0.3, 0.3, 0.3))
            // Verified against exact rational sum((x_v - p) x g_v) with zero slack!
            // 2a. Zero vertexBounds: isolates TwoDiff vs naive (p - pivot) rounding (kills Mutant B).
            // 2b. Non-zero vertexBounds where g_in is perturbed away from g_exact within vertexBounds (kills Mutant A).
            Vector3d farPivot = new Vector3d(0.3, 0.3, 0.3);
            QVec3 qPivot = QVec3.From(farPivot);
            int nVerts = boxA.MaxVertexID;
            var gExact = new Vector3d[nVerts];
            var gPerturbed = new Vector3d[nVerts];
            var gBounds = new Vector3d[nVerts];
            QVec3 exactT = QVec3.Zero, exactW = QVec3.Zero;
            var rng = new Random(777);
            foreach (int v in boxA.VertexIndices()) {
                // Non-zero, asymmetric gradient so exact sum((x-p) x g) does not cancel the low bits of pivot
                Vector3d ge = new Vector3d(
                    1.0 + 0.13 * (v + 1),
                    -0.7 + 0.19 * (v + 1),
                    0.5 - 0.11 * (v + 1));
                gExact[v] = ge;
                Vector3d delta = new Vector3d(
                    (rng.NextDouble() - 0.5) * 2e-7,
                    (rng.NextDouble() - 0.5) * 2e-7,
                    (rng.NextDouble() - 0.5) * 2e-7);
                gPerturbed[v] = ge + delta;
                gBounds[v] = new Vector3d(Math.Abs(delta.x) * 1.25 + 1e-9, Math.Abs(delta.y) * 1.25 + 1e-9, Math.Abs(delta.z) * 1.25 + 1e-9);

                QVec3 qg = QVec3.From(ge);
                QVec3 qr = QVec3.From(boxA.GetVertex(v)) - qPivot;
                exactT = exactT + qg;
                exactW = exactW + QVec3.Cross(qr, qg);
            }

            var se3Exact = BooleanVolumeGradient.PullbackSE3(gExact, boxA, farPivot);
            var se3Bounded = BooleanVolumeGradient.PullbackSE3(gPerturbed, boxA, farPivot, gBounds);
            for (int k = 0; k < 3; ++k) {
                AssertEnclosedExact(se3Exact.Translation[k], se3Exact.TranslationBound[k], exactT[k], 1e-12, $"far SE3 exact t[{k}]");
                AssertEnclosedExact(se3Exact.Rotation[k], se3Exact.RotationBound[k], exactW[k], 1e-6, $"far SE3 exact w[{k}]");
                AssertEnclosedExact(se3Bounded.Translation[k], se3Bounded.TranslationBound[k], exactT[k], 1e-5, $"far SE3 bounded t[{k}]");
                AssertEnclosedExact(se3Bounded.Rotation[k], se3Bounded.RotationBound[k], exactW[k], 1e2, $"far SE3 bounded w[{k}]");
            }

            // 2c. Sharp TwoDiff-critical case: fl(px - pivX) == px loses 0.5 ulp(r), then multiplying by gy = 1.99999
            // amplifies that error to ~1.0 ulp(r*g) plus product rounding (~1.07 ulp total > 1.0 ulp Up/Down).
            // Deterministically kills replacing exact_diff_interval(p, pivot) with ExactInterval.Of(p - pivot) (Mutant B).
            var singleMesh = new DMesh3();
            double px = 16777216.00444445;
            double pivX = -ExactPoint3.ScaleB(1.0, -29); // -0.5 ulp(2^24): fl(px - pivX) == px
            singleMesh.AppendVertex(new Vector3d(px, 0.0, 0.0));
            Vector3d sharpPivot = new Vector3d(pivX, 0.0, 0.0);
            double gy = 1.99999;
            var gOne = new[] { new Vector3d(0.0, gy, 0.0) };
            var se3Sharp = BooleanVolumeGradient.PullbackSE3(gOne, singleMesh, sharpPivot);
            Q exactWz = (Q.FromDouble(px) - Q.FromDouble(pivX)) * Q.FromDouble(gy);
            AssertEnclosedExact(se3Sharp.Rotation.z, se3Sharp.RotationBound.z, exactWz, 1e-7, "sharp TwoDiff SE3");
        }

        [Fact]
        public void ExactRationalZeroSlack_HelperGradientBounds_UncutPolyhedron()
        {
            // Case 3: Exact rational per-vertex gradient oracle for a closed triangulated box (uncut via Difference
            // with a disjoint far box), checking CenterOfMassGradient, CentralSecondMomentGradient, and
            // InertiaTensorGradient bounds with ZERO slack at both unit and 1e7-shifted coordinates!
            foreach (double offset in new[] { 0.0, 10_000_000.0 }) {
                DMesh3 box = BooleanFuzzShapes.Box(offset + 0.1, offset + 0.2, offset + 0.3, offset + 1.4, offset + 1.9, offset + 1.6);
                DMesh3 disjoint = BooleanFuzzShapes.Box(offset + 50, offset + 50, offset + 50, offset + 51, offset + 51, offset + 51);
                BooleanVolumeGradient g = RunMoments(box, disjoint, Ops.Difference, true, true, false);
                Assert.True(g.FastVolumeUsed);

                // Compute exact rational V, M1, M2 and exact rational vertex gradients from the exact triangle mesh
                int nv = box.MaxVertexID;
                Q V = Q.Zero;
                QVec3 M1 = QVec3.Zero;
                var M2 = new Q[6];
                for (int c = 0; c < 6; ++c) M2[c] = Q.Zero;

                var dV = new QVec3[nv];
                var dM1 = new QVec3[3][];
                for (int k = 0; k < 3; ++k) dM1[k] = new QVec3[nv];
                var dM2 = new QVec3[6][];
                for (int c = 0; c < 6; ++c) dM2[c] = new QVec3[nv];
                for (int v = 0; v < nv; ++v) {
                    dV[v] = QVec3.Zero;
                    for (int k = 0; k < 3; ++k) dM1[k][v] = QVec3.Zero;
                    for (int c = 0; c < 6; ++c) dM2[c][v] = QVec3.Zero;
                }

                // Shift exact integration by MomentOrigin to keep BigInteger bit-lengths tiny while remaining 100% exact
                QVec3 Oq = QVec3.From(g.MomentOrigin);
                Q inv6 = new Q(BigInteger.One, new BigInteger(6));
                Q inv24 = new Q(BigInteger.One, new BigInteger(24));
                Q inv120 = new Q(BigInteger.One, new BigInteger(120));
                int[] pIdx = { 0, 1, 2, 0, 0, 1 };
                int[] qIdx = { 0, 1, 2, 1, 2, 2 };
                QVec3[] basis = {
                    new QVec3(Q.One, Q.Zero, Q.Zero),
                    new QVec3(Q.Zero, Q.One, Q.Zero),
                    new QVec3(Q.Zero, Q.Zero, Q.One),
                };

                foreach (int tid in box.TriangleIndices()) {
                    Index3i tri = box.GetTriangle(tid);
                    int[] vids = { tri.a, tri.b, tri.c };
                    QVec3[] pts = {
                        QVec3.From(box.GetVertex(tri.a)) - Oq,
                        QVec3.From(box.GetVertex(tri.b)) - Oq,
                        QVec3.From(box.GetVertex(tri.c)) - Oq,
                    };
                    QVec3[] crosses = {
                        QVec3.Cross(pts[1], pts[2]),
                        QVec3.Cross(pts[2], pts[0]),
                        QVec3.Cross(pts[0], pts[1]),
                    };
                    Q det = QVec3.Dot(pts[0], crosses[0]);
                    QVec3 sum = pts[0] + pts[1] + pts[2];

                    V = V + inv6 * det;
                    M1 = M1 + (inv24 * det) * sum;
                    for (int i = 0; i < 3; ++i)
                        dV[vids[i]] = dV[vids[i]] + inv6 * crosses[i];
                    for (int k = 0; k < 3; ++k)
                        for (int i = 0; i < 3; ++i)
                            dM1[k][vids[i]] = dM1[k][vids[i]] + inv24 * (det * basis[k] + sum[k] * crosses[i]);
                    for (int c = 0; c < 6; ++c) {
                        int p = pIdx[c], q = qIdx[c];
                        Q twoQ = sum[p] * sum[q] + pts[0][p] * pts[0][q] + pts[1][p] * pts[1][q] + pts[2][p] * pts[2][q];
                        M2[c] = M2[c] + inv120 * twoQ * det;
                        for (int i = 0; i < 3; ++i) {
                            QVec3 dTwoQ = (pts[i][q] + sum[q]) * basis[p] + (pts[i][p] + sum[p]) * basis[q];
                            dM2[c][vids[i]] = dM2[c][vids[i]] + inv120 * (det * dTwoQ + twoQ * crosses[i]);
                        }
                    }
                }

                // Shift-invariant exact rational CoM relative to MomentOrigin: dCoM = M1 / V
                QVec3 dCoM = new QVec3(M1.X / V, M1.Y / V, M1.Z / V);
                for (int k = 0; k < 3; ++k) {
                    Vector3d[][] comG = g.CenterOfMassGradient(k, out Vector3d[][] comB);
                    foreach (int v in box.VertexIndices()) {
                        QVec3 exactG = (Q.One / V) * (dM1[k][v] - dCoM[k] * dV[v]);
                        for (int j = 0; j < 3; ++j)
                            AssertEnclosedExact(comG[0][v][j], comB[0][v][j], exactG[j], 1e-12, $"off={offset} dCoM[{k}][{v}][{j}]");
                    }
                }

                var exactDCm = new QVec3[6][];
                for (int c = 0; c < 6; ++c) {
                    int p = pIdx[c], q = qIdx[c];
                    exactDCm[c] = new QVec3[nv];
                    Vector3d[][] cmG = g.CentralSecondMomentGradient(c, out Vector3d[][] cmB);
                    foreach (int v in box.VertexIndices()) {
                        QVec3 ex = dM2[c][v] - dCoM[p] * dM1[q][v] - dCoM[q] * dM1[p][v] + (dCoM[p] * dCoM[q]) * dV[v];
                        exactDCm[c][v] = ex;
                        for (int j = 0; j < 3; ++j)
                            AssertEnclosedExact(cmG[0][v][j], cmB[0][v][j], ex[j], 1e-11, $"off={offset} dM2cm[{c}][{v}][{j}]");
                    }
                }

                for (int c = 0; c < 6; ++c) {
                    Vector3d[][] inG = g.InertiaTensorGradient(c, out Vector3d[][] inB);
                    foreach (int v in box.VertexIndices()) {
                        QVec3 ex = c == 0 ? (exactDCm[1][v] + exactDCm[2][v])
                                 : c == 1 ? (exactDCm[0][v] + exactDCm[2][v])
                                 : c == 2 ? (exactDCm[0][v] + exactDCm[1][v])
                                 : (Q.FromInt(-1) * exactDCm[c][v]);
                        for (int j = 0; j < 3; ++j)
                            AssertEnclosedExact(inG[0][v][j], inB[0][v][j], ex[j], 1e-11, $"off={offset} dI[{c}][{v}][{j}]");
                    }
                }
            }
        }

        [Fact]
        public void InverseDesign_SE3CutoutOptimization_CrossesTopologyBoundaryAndConverges()
        {
            // Housing [0, 2] x [0, 1] x [0, 1] minus a tilted rectangular cutout box (0.5 x 0.4 x 0.6).
            // Target pose has the cutout partially protruding through the +z face (so volume, CoM, and off-diagonal
            // inertia I_xy all depend smoothly on translation AND rotation).
            // Start pose starts farther out across the +x/+z corner, crossing the x=2 boundary edge into the
            // interior during optimization (changing the intersection loop topology cleanly!).
            DMesh3 housing = BooleanFuzzShapes.Box(0, 0, 0, 2, 1, 1);
            DMesh3 cutoutBase = BooleanFuzzShapes.Box(-0.35, -0.14, -0.30, 0.35, 0.14, 0.30);

            DMesh3 PoseMesh(Vector3d t, Vector3d w)
                => RigidTransform(cutoutBase, Vector3d.Zero, t, w);

            // Compute feasible target (Volume, CenterOfMass, InertiaTensor.XY) at a known interior/protruding pose
            Vector3d targetT = new Vector3d(1.42, 0.55, 0.90);
            Vector3d targetW = new Vector3d(0.0, 0.0, 0.40);
            BooleanVolumeGradient targetG = RunMoments(housing, PoseMesh(targetT, targetW), Ops.Difference, true, true, false);
            double targetV = targetG.Volume;
            Vector3d targetCom = targetG.CenterOfMass;
            double targetIxy = targetG.InertiaTensor.XY;

            // Start pose: cutout sticks across the +x=2 edge too (different intersection topology: cuts both x=2 and z=1 faces!)
            Vector3d curT = new Vector3d(1.85, 0.42, 0.84);
            double curRotZ = 0.05;

            // Verify topology actually differs between start and target (cutout vertices outside x=2 at start vs inside at target)
            Assert.True(PoseMesh(curT, new Vector3d(0, 0, curRotZ)).CachedBounds.Max.x > 2.0, "start cutout should cross x=2 face");
            Assert.True(PoseMesh(targetT, targetW).CachedBounds.Max.x < 2.0, "target cutout should be inside x=2 face");

            double EvalResidualAndJacobian(Vector3d t, double rotZ, out double[] r, out double[,] J, out DMesh3 resultMesh)
            {
                DMesh3 posed = PoseMesh(t, new Vector3d(0, 0, rotZ));
                var b = new ExactMeshBoolean(housing, posed, Ops.Difference) { RetainClassification = true };
                Assert.True(b.Compute(), b.Error);
                resultMesh = b.Result;
                var g = new BooleanVolumeGradient(b) { ComputeFirstMoment = true, ComputeSecondMoment = true };
                Assert.True(g.Compute(), g.Error);

                double[] weights = { 1.0, 4.0, 4.0, 4.0, 8.0 };
                r = new[] {
                    weights[0] * (g.Volume - targetV),
                    weights[1] * (g.CenterOfMass.x - targetCom.x),
                    weights[2] * (g.CenterOfMass.y - targetCom.y),
                    weights[3] * (g.CenterOfMass.z - targetCom.z),
                    weights[4] * (g.InertiaTensor.XY - targetIxy),
                };

                // Exact SE(3) Jacobian rows via PullbackSE3 about the cutout's current center t
                var rows = new[] {
                    BooleanVolumeGradient.PullbackSE3(g.Gradient[1], posed, t),
                    BooleanVolumeGradient.PullbackSE3(g.CenterOfMassGradient(0, out _)[1], posed, t),
                    BooleanVolumeGradient.PullbackSE3(g.CenterOfMassGradient(1, out _)[1], posed, t),
                    BooleanVolumeGradient.PullbackSE3(g.CenterOfMassGradient(2, out _)[1], posed, t),
                    BooleanVolumeGradient.PullbackSE3(g.InertiaTensorGradient(3, out _)[1], posed, t),
                };
                J = new double[5, 4];
                for (int i = 0; i < 5; ++i) {
                    J[i, 0] = weights[i] * rows[i].Translation.x;
                    J[i, 1] = weights[i] * rows[i].Translation.y;
                    J[i, 2] = weights[i] * rows[i].Translation.z;
                    J[i, 3] = weights[i] * rows[i].Rotation.z;
                }
                double lossVal = 0;
                for (int i = 0; i < 5; ++i) lossVal += 0.5 * r[i] * r[i];
                return lossVal;
            }

            static double[] Solve4x4(double[,] A, double[] rhs)
            {
                var M = new double[4, 5];
                for (int i = 0; i < 4; ++i) {
                    for (int j = 0; j < 4; ++j) M[i, j] = A[i, j];
                    M[i, 4] = rhs[i];
                }
                for (int col = 0; col < 4; ++col) {
                    int piv = col;
                    for (int row = col + 1; row < 4; ++row)
                        if (Math.Abs(M[row, col]) > Math.Abs(M[piv, col])) piv = row;
                    for (int j = col; j < 5; ++j) { double tmp = M[col, j]; M[col, j] = M[piv, j]; M[piv, j] = tmp; }
                    double diag = M[col, col];
                    for (int j = col; j < 5; ++j) M[col, j] /= diag;
                    for (int row = 0; row < 4; ++row) {
                        if (row == col) continue;
                        double f = M[row, col];
                        for (int j = col; j < 5; ++j) M[row, j] -= f * M[col, j];
                    }
                }
                return new[] { M[0, 4], M[1, 4], M[2, 4], M[3, 4] };
            }

            double loss0 = EvalResidualAndJacobian(curT, curRotZ, out double[] r, out double[,] J, out DMesh3 finalMesh);
            double loss = loss0;
            Assert.True(loss0 > 1e-4, $"initial loss too small: {loss0}");

            // Levenberg-Marquardt using exact SE(3) Jacobian (5 residuals, 4 pose DOFs)
            double lambda = 1e-3;
            int iters = 0;
            for (; iters < 30 && loss > 1e-14; ++iters) {
                var H = new double[4, 4];
                var grad = new double[4];
                for (int a = 0; a < 4; ++a) {
                    for (int b = 0; b < 4; ++b) {
                        double s = 0;
                        for (int i = 0; i < 5; ++i) s += J[i, a] * J[i, b];
                        H[a, b] = s;
                    }
                    H[a, a] += lambda;
                    double gVal = 0;
                    for (int i = 0; i < 5; ++i) gVal += J[i, a] * r[i];
                    grad[a] = -gVal;
                }
                double[] step = Solve4x4(H, grad);
                double norm = Math.Sqrt(step[0] * step[0] + step[1] * step[1] + step[2] * step[2] + step[3] * step[3]);
                if (norm > 0.25) {
                    double cap = 0.25 / norm;
                    for (int a = 0; a < 4; ++a) step[a] *= cap;
                }
                Vector3d nextT = curT + new Vector3d(step[0], step[1], step[2]);
                double nextRz = curRotZ + step[3];
                double nextLoss = EvalResidualAndJacobian(nextT, nextRz, out double[] nr, out double[,] nJ, out DMesh3 nextMesh);
                if (nextLoss < loss) {
                    curT = nextT; curRotZ = nextRz; r = nr; J = nJ; loss = nextLoss; finalMesh = nextMesh;
                    lambda = Math.Max(1e-9, lambda * 0.3);
                } else {
                    lambda *= 5.0;
                }
            }

            output.WriteLine($"SE(3) inverse design ({iters} iters): loss {loss0:E3} -> {loss:E3}, final t={curT}, rotZ={curRotZ:F6} (target t={targetT}, rotZ={targetW.z:F6})");
            Assert.True(loss < 1e-12, $"did not converge: loss={loss:E3} (initial {loss0:E3})");
            Assert.True((curT - targetT).Length < 1e-5, $"pose t mismatch: {curT} vs {targetT}");
            Assert.True(Math.Abs(curRotZ - targetW.z) < 1e-5, $"pose rotZ mismatch: {curRotZ} vs {targetW.z}");
            Assert.True(PoseMesh(curT, new Vector3d(0, 0, curRotZ)).CachedBounds.Max.x < 2.0, "cutout should have crossed inside x=2");

            // Check final result mesh itself (closed, manifold/valid, finite)
            Assert.True(finalMesh.IsClosed());
            Assert.True(finalMesh.CheckValidity(true, FailMode.ReturnOnly));
            foreach (Vector3d p in finalMesh.Vertices())
                Assert.True(p.IsFinite);
        }

        [Theory]
        [InlineData(123.0, -77.0, 41.0)]
        [InlineData(1e7, -1e7, 5e6)]
        public void ShiftedGradients_AtNonzeroMomentOrigin_MatchWorldGradientsWithinBounds(double ox, double oy, double oz)
        {
            // Every other value test runs at MomentOrigin = 0, where shifted == world; translated inputs give a nonzero
            // MomentOrigin, so the Shifted*Gradient values (and their 2^(3 E_vol) / 2^(4 E_vol) exponents) are checked:
            //   dM1_k  = dM1~_k + O_k dV
            //   dM2_ab = dM2~_ab + dM1~_a O_b + O_a dM1~_b + dV O_a O_b   (from M2 = M2~ + M1~ O^T + O M1~^T + V O O^T)
            var t = new Vector3d(ox, oy, oz);
            DMesh3 a = RigidTransform(Fx.Unit(), Vector3d.Zero, t, Vector3d.Zero);
            DMesh3 b = RigidTransform(Fx.RotatedBox(), Vector3d.Zero, t, Vector3d.Zero);
            BooleanVolumeGradient g = RunMoments(a, b, Ops.Union, true, true, false);
            Vector3d O = g.MomentOrigin;
            Assert.True(Math.Abs(O.x) > 1 && Math.Abs(O.y) > 1 && Math.Abs(O.z) > 1, "MomentOrigin must be nonzero");

            int[] ca = { 0, 1, 2, 0, 0, 1 }, cb = { 0, 1, 2, 1, 2, 2 };
            int checkedValues = 0;
            for (int m = 0; m < 2; ++m)
                for (int v = 0; v < g.Gradient[m].Length; ++v)
                    for (int j = 0; j < 3; ++j) {
                        double dV = g.Gradient[m][v][j], dVb = g.GradientBound[m][v][j];
                        for (int k = 0; k < 3; ++k) {
                            double sh = g.ShiftedFirstMomentGradient[k][m][v][j], shB = g.ShiftedFirstMomentGradientBound[k][m][v][j];
                            double w = g.FirstMomentGradient[k][m][v][j], wB = g.FirstMomentGradientBound[k][m][v][j];
                            double ov = O[k] * dV;
                            double slack = wB + shB + Math.Abs(O[k]) * dVb + 1e-14 * (Math.Abs(w) + Math.Abs(sh) + Math.Abs(ov));
                            Assert.True(Math.Abs(w - (sh + ov)) <= slack, $"M1 grad k={k} m={m} v={v} j={j}: world {w} shifted+O dV {sh + ov} slack {slack}");
                            ++checkedValues;
                        }
                        for (int c = 0; c < 6; ++c) {
                            int p = ca[c], q = cb[c];
                            double sh2 = g.ShiftedSecondMomentGradient[c][m][v][j], sh2B = g.ShiftedSecondMomentGradientBound[c][m][v][j];
                            double sa = g.ShiftedFirstMomentGradient[p][m][v][j], saB = g.ShiftedFirstMomentGradientBound[p][m][v][j];
                            double sb = g.ShiftedFirstMomentGradient[q][m][v][j], sbB = g.ShiftedFirstMomentGradientBound[q][m][v][j];
                            double w2 = g.SecondMomentGradient[c][m][v][j], w2B = g.SecondMomentGradientBound[c][m][v][j];
                            double expect = sh2 + sa * O[q] + O[p] * sb + dV * O[p] * O[q];
                            double terms = Math.Abs(sh2) + Math.Abs(sa * O[q]) + Math.Abs(O[p] * sb) + Math.Abs(dV * O[p] * O[q]);
                            double slack = w2B + sh2B + saB * Math.Abs(O[q]) + Math.Abs(O[p]) * sbB + dVb * Math.Abs(O[p] * O[q])
                                + 1e-14 * (Math.Abs(w2) + terms);
                            Assert.True(Math.Abs(w2 - expect) <= slack, $"M2 grad c={c} m={m} v={v} j={j}: world {w2} un-shifted {expect} slack {slack}");
                            ++checkedValues;
                        }
                    }
            Assert.True(checkedValues > 100);
        }

        [Fact]
        public void SkipMeshOutput_AllMomentsAndPullbacks_AreBitIdenticalToFullRun()
        {
            static (long, long, long) VecBits(Vector3d v) => (
                BitConverter.DoubleToInt64Bits(v.x),
                BitConverter.DoubleToInt64Bits(v.y),
                BitConverter.DoubleToInt64Bits(v.z));

            static void AssertVecGridBitsEqual(Vector3d[][] expected, Vector3d[][] actual)
            {
                Assert.Equal(expected.Length, actual.Length);
                for (int m = 0; m < expected.Length; ++m) {
                    Assert.Equal(expected[m].Length, actual[m].Length);
                    for (int v = 0; v < expected[m].Length; ++v)
                        Assert.Equal(VecBits(expected[m][v]), VecBits(actual[m][v]));
                }
            }

            static void AssertContactsBitEqual(List<BooleanVolumeGradient.ContactRegion> expected, List<BooleanVolumeGradient.ContactRegion> actual)
            {
                Assert.Equal(expected.Count, actual.Count);
                for (int i = 0; i < expected.Count; ++i) {
                    var e = expected[i];
                    var a = actual[i];
                    Assert.Equal(e.Meshes, a.Meshes);
                    Assert.Equal(e.Sheets, a.Sheets);
                    Assert.Equal(BitConverter.DoubleToInt64Bits(e.Area), BitConverter.DoubleToInt64Bits(a.Area));
                    Assert.Equal(e.Alternatives.Length, a.Alternatives.Length);
                    for (int k = 0; k < e.Alternatives.Length; ++k) {
                        Assert.Equal(e.Alternatives[k].Length, a.Alternatives[k].Length);
                        for (int j = 0; j < e.Alternatives[k].Length; ++j) {
                            var et = e.Alternatives[k][j];
                            var at = a.Alternatives[k][j];
                            Assert.Equal(et.Mesh, at.Mesh);
                            Assert.Equal(et.Vertex, at.Vertex);
                            Assert.Equal(VecBits(et.Value), VecBits(at.Value));
                            Assert.Equal(VecBits(et.Bound), VecBits(at.Bound));
                        }
                    }
                }
            }

            double wC = 1.75;
            Vector3d wL = new Vector3d(0.5, -1.25, 0.75);
            var cases = new (DMesh3 a, DMesh3 b, Ops op, bool expectContacts)[] {
                (Fx.Unit(), Fx.RotatedBox(), Ops.Union, false),
                (Fx.Unit(), Fx.RotatedBox(), Ops.Intersection, false),
                (Fx.Unit(), Fx.RotatedBox(), Ops.Difference, false),
                (Fx.Unit(), BooleanFuzzShapes.Box(0.5, 0.25, 0.5, 1.5, 0.75, 1), Ops.Union, true),
            };
            foreach (var (a, b, op, expectContacts) in cases) {
                var fullB = new ExactMeshBoolean(a, b, op) { RetainClassification = true };
                var skipB = new ExactMeshBoolean(a, b, op) { RetainClassification = true, SkipMeshOutput = true };
                Assert.True(fullB.Compute(), fullB.Error);
                Assert.True(skipB.Compute(), skipB.Error);
                Assert.NotNull(fullB.Result);
                Assert.True(fullB.Result.IsClosed());
                Assert.True(fullB.Result.CheckValidity(true, FailMode.ReturnOnly));
                Assert.Null(skipB.Result);
                Assert.False(skipB.PhaseMilliseconds.ContainsKey("assembly"));
                Assert.False(skipB.PhaseMilliseconds.ContainsKey("rounding"));

                var gFull = new BooleanVolumeGradient(fullB) {
                    ComputeFirstMoment = true, ComputeSecondMoment = true,
                    ComputeWeightedIntegral = true, WeightConstant = wC, WeightLinear = wL
                };
                var gSkip = new BooleanVolumeGradient(skipB) {
                    ComputeFirstMoment = true, ComputeSecondMoment = true,
                    ComputeWeightedIntegral = true, WeightConstant = wC, WeightLinear = wL
                };
                Assert.True(gFull.Compute(), gFull.Error);
                Assert.True(gSkip.Compute(), gSkip.Error);
                Assert.True(gSkip.Volume > 0 && MathUtil.IsFinite(gSkip.Volume));
                Assert.True(gSkip.CenterOfMass.IsFinite && gSkip.CenterOfMassBound.IsFinite);
                Assert.Equal(AllBits(gFull), AllBits(gSkip));
                AssertContactsBitEqual(gFull.Contacts, gSkip.Contacts);
                if (expectContacts)
                    Assert.NotEmpty(gSkip.Contacts);

                AssertVecGridBitsEqual(gFull.CenterOfMassGradient(0, out var comBFull), gSkip.CenterOfMassGradient(0, out var comBSkip));
                AssertVecGridBitsEqual(comBFull, comBSkip);
                AssertVecGridBitsEqual(gFull.CentralSecondMomentGradient(3, out var csmBFull), gSkip.CentralSecondMomentGradient(3, out var csmBSkip));
                AssertVecGridBitsEqual(csmBFull, csmBSkip);

                Vector3d pivot = new Vector3d(0.4, 0.6, 0.5);
                var se3Full = BooleanVolumeGradient.PullbackSE3(gFull.InertiaTensorGradient(3, out var i3bFull)[1], b, pivot, i3bFull[1]);
                var se3Skip = BooleanVolumeGradient.PullbackSE3(gSkip.InertiaTensorGradient(3, out var i3bSkip)[1], b, pivot, i3bSkip[1]);
                Assert.Equal(VecBits(se3Full.Translation), VecBits(se3Skip.Translation));
                Assert.Equal(VecBits(se3Full.Rotation), VecBits(se3Skip.Rotation));
                Assert.Equal(VecBits(se3Full.TranslationBound), VecBits(se3Skip.TranslationBound));
                Assert.Equal(VecBits(se3Full.RotationBound), VecBits(se3Skip.RotationBound));

                Func<int, Vector3d[]> dParam = vid => new[] { Vector3d.AxisX, b.GetVertex(vid) };
                double[] pbFull = BooleanVolumeGradient.PullbackParameters(gFull.WeightedGradient[1], dParam, 2);
                double[] pbSkip = BooleanVolumeGradient.PullbackParameters(gSkip.WeightedGradient[1], dParam, 2);
                for (int p = 0; p < 2; ++p)
                    Assert.Equal(BitConverter.DoubleToInt64Bits(pbFull[p]), BitConverter.DoubleToInt64Bits(pbSkip[p]));
            }

            // Also verify zero-straddling sliver stays bit-identical under SkipMeshOutput = true
            Matrix3d R = Matrix3d.AxisAngleD(Vector3d.AxisZ, 31) * Matrix3d.AxisAngleD(Vector3d.AxisX, 17);
            DMesh3 sA = BooleanFuzzShapes.Map(Fx.Unit(), p => R * p);
            DMesh3 sB = BooleanFuzzShapes.Map(sA, p => p + (1.0 - 3e-16) * (R * Vector3d.AxisX));
            var sFull = new ExactMeshBoolean(sA, sB, Ops.Intersection) { RetainClassification = true };
            var sSkip = new ExactMeshBoolean(sA, sB, Ops.Intersection) { RetainClassification = true, SkipMeshOutput = true };
            Assert.True(sFull.Compute(), sFull.Error);
            Assert.True(sSkip.Compute(), sSkip.Error);
            Assert.Null(sSkip.Result);
            Assert.False(sSkip.PhaseMilliseconds.ContainsKey("assembly"));
            Assert.False(sSkip.PhaseMilliseconds.ContainsKey("rounding"));
            var gsFull = new BooleanVolumeGradient(sFull) { ComputeFirstMoment = true, ComputeSecondMoment = true };
            var gsSkip = new BooleanVolumeGradient(sSkip) { ComputeFirstMoment = true, ComputeSecondMoment = true };
            Assert.True(gsFull.Compute(), gsFull.Error);
            Assert.True(gsSkip.Compute(), gsSkip.Error);
            Assert.Equal(AllBits(gsFull), AllBits(gsSkip));
            AssertContactsBitEqual(gsFull.Contacts, gsSkip.Contacts);
            AssertVecGridBitsEqual(gsFull.CenterOfMassGradient(0, out var sComBFull), gsSkip.CenterOfMassGradient(0, out var sComBSkip));
            AssertVecGridBitsEqual(sComBFull, sComBSkip);
            Assert.True(double.IsPositiveInfinity(gsSkip.CenterOfMassBound.x));
        }

        [Fact]
        public void SkipMeshOutput_WithMoments_PowerOfTwoScales_AreBitIdentical()
        {
            // 2^k scales of the combination SkipMeshOutput + M1 + M2 + SE(3) pullback (the Similarity theory of
            // ExactBooleanSkipMeshOutputTests covers V only): every value and bound scales exactly.
            static BooleanVolumeGradient RunSkip(DMesh3 a, DMesh3 b, Ops op)
            {
                var bo = new ExactMeshBoolean(a, b, op) { RetainClassification = true, SkipMeshOutput = true };
                Assert.True(bo.Compute(), bo.Error);
                Assert.Null(bo.Result);
                var g = new BooleanVolumeGradient(bo) { ComputeFirstMoment = true, ComputeSecondMoment = true };
                Assert.True(g.Compute(), g.Error);
                return g;
            }
            DMesh3 a0 = Fx.Unit(), b0 = Fx.RotatedBox();
            Vector3d pivot = new Vector3d(0.5, 0.5, 0.5);
            int checkedScales = 0;
            foreach (Ops op in new[] { Ops.Union, Ops.Difference }) {
                BooleanVolumeGradient g = RunSkip(a0, b0, op);
                Assert.True(g.Volume > 0 && MathUtil.IsFinite(g.Volume) && g.CenterOfMass.IsFinite && g.InertiaTensorBound.MaxAbs < 1e-11);
                var r0 = BooleanVolumeGradient.PullbackSE3(g.InertiaTensorGradient(3, out var i3b)[1], b0, pivot, i3b[1]);
                foreach (Similarity s in Similarity.All().Where(x => x.IsExact && x.Scale != 1.0)) {
                    DMesh3 bT = Invariance.Transformed(b0, s);
                    BooleanVolumeGradient gs = RunSkip(Invariance.Transformed(a0, s), bT, op);
                    double s1 = s.Scale, s2 = s1 * s1, s3 = s2 * s1, s4 = s2 * s2, s5 = s4 * s1;
                    Assert.Equal(g.Volume * s3, gs.Volume);
                    Assert.Equal(g.VolumeBound * s3, gs.VolumeBound);
                    for (int k = 0; k < 3; ++k) {
                        Assert.Equal(g.FirstMoment[k] * s4, gs.FirstMoment[k]);
                        Assert.Equal(g.FirstMomentBound[k] * s4, gs.FirstMomentBound[k]);
                        Assert.Equal(g.CenterOfMass[k] * s1, gs.CenterOfMass[k]);
                        Assert.Equal(g.CenterOfMassBound[k] * s1, gs.CenterOfMassBound[k]);
                    }
                    for (int c = 0; c < 6; ++c) {
                        Assert.Equal(g.SecondMoment[c] * s5, gs.SecondMoment[c]);
                        Assert.Equal(g.SecondMomentBound[c] * s5, gs.SecondMomentBound[c]);
                        Assert.Equal(g.CentralSecondMoment[c] * s5, gs.CentralSecondMoment[c]);
                        Assert.Equal(g.CentralSecondMomentBound[c] * s5, gs.CentralSecondMomentBound[c]);
                        Assert.Equal(g.InertiaTensor[c] * s5, gs.InertiaTensor[c]);
                        Assert.Equal(g.InertiaTensorBound[c] * s5, gs.InertiaTensorBound[c]);
                        Vector3d[][] iG = g.InertiaTensorGradient(c, out var iB);
                        Vector3d[][] iGs = gs.InertiaTensorGradient(c, out var iBs);
                        for (int m = 0; m < 2; ++m)
                            for (int v = 0; v < iG[m].Length; ++v)
                                for (int j = 0; j < 3; ++j) {
                                    Assert.Equal(iG[m][v][j] * s4, iGs[m][v][j]);
                                    Assert.Equal(iB[m][v][j] * s4, iBs[m][v][j]);
                                }
                    }
                    Vector3d[][] cG = g.CenterOfMassGradient(0, out var cB);
                    Vector3d[][] cGs = gs.CenterOfMassGradient(0, out var cBs);
                    for (int m = 0; m < 2; ++m)
                        for (int v = 0; v < cG[m].Length; ++v)
                            for (int j = 0; j < 3; ++j) {
                                Assert.Equal(cG[m][v][j], cGs[m][v][j]);
                                Assert.Equal(cB[m][v][j], cBs[m][v][j]);
                            }
                    var rS = BooleanVolumeGradient.PullbackSE3(gs.InertiaTensorGradient(3, out var i3bs)[1], bT, s.Apply(pivot), i3bs[1]);
                    for (int k = 0; k < 3; ++k) {
                        Assert.Equal(r0.Translation[k] * s4, rS.Translation[k]);
                        Assert.Equal(r0.TranslationBound[k] * s4, rS.TranslationBound[k]);
                        Assert.Equal(r0.Rotation[k] * s5, rS.Rotation[k]);
                        Assert.Equal(r0.RotationBound[k] * s5, rS.RotationBound[k]);
                    }
                    checkedScales++;
                }
            }
            Assert.True(checkedScales >= 2, $"expected 2^k scales in Similarity.All(), got {checkedScales}");
        }

        /// <summary>
        /// Closed-form V, M1, M2 of the housing o + [0,2]x[0,1]x[0,1] minus the 0.7 x 0.28 x 0.6 cutout box rotated by rotZ about z
        /// and centred at t, for poses whose xy footprint lies inside the housing and whose z range [t.z - 0.3, t.z + 0.3] has
        /// t.z - 0.3 in o.z + [0, 1] and t.z + 0.3 >= o.z + 1: the removed region is the rotated rectangle times [t.z - 0.3, o.z + 1].
        /// Rectangle area moments: A c and A c c^T + J with J = A/12 R diag(a^2, b^2) R^T (independent of the library).
        /// </summary>
        static void ClosedFormHousingMinusRotatedSlab(Vector3d o, Vector3d t, double rotZ, out double V, out Vector3d M1, out BooleanVolumeGradient.Symmetric3 M2)
        {
            BoxMomentsExact(o.x, o.x + 2, o.y, o.y + 1, o.z, o.z + 1, out double vH, out Vector3d m1H, out var m2H);
            double a = 0.7, b = 0.28, A = a * b;
            double z0 = t.z - 0.3, z1 = o.z + 1.0;
            double h = z1 - z0, iz = 0.5 * (z1 * z1 - z0 * z0), izz = (z1 * z1 * z1 - z0 * z0 * z0) / 3.0;
            double cs = Math.Cos(rotZ), sn = Math.Sin(rotZ);
            double jxx = A / 12 * (a * a * cs * cs + b * b * sn * sn);
            double jyy = A / 12 * (a * a * sn * sn + b * b * cs * cs);
            double jxy = A / 12 * (a * a - b * b) * sn * cs;
            double cx = t.x, cy = t.y;
            var m1R = new Vector3d(A * cx * h, A * cy * h, A * iz);
            var m2R = new BooleanVolumeGradient.Symmetric3(
                (A * cx * cx + jxx) * h, (A * cy * cy + jyy) * h, A * izz,
                (A * cx * cy + jxy) * h, A * cx * iz, A * cy * iz);
            V = vH - A * h;
            M1 = m1H - m1R;
            M2 = new BooleanVolumeGradient.Symmetric3(
                m2H.XX - m2R.XX, m2H.YY - m2R.YY, m2H.ZZ - m2R.ZZ, m2H.XY - m2R.XY, m2H.XZ - m2R.XZ, m2H.YZ - m2R.YZ);
        }

        /// <summary> Checks V, M1, CoM, M2, central M2 and the inertia tensor of g against ClosedFormHousingMinusRotatedSlab within the
        /// certified bounds plus a 1e-12 (relative) slack: the cutout's vertices are rotated in double, a few ulps off the ideal box;
        /// a wrong moment formula is off by far more. </summary>
        static void AssertMomentsMatchClosedForm(BooleanVolumeGradient g, Vector3d o, Vector3d t, double rotZ, string label)
        {
            ClosedFormHousingMinusRotatedSlab(o, t, rotZ, out double V, out Vector3d M1, out var M2);
            Vector3d com = M1 / V;
            var M2cm = new BooleanVolumeGradient.Symmetric3(
                M2.XX - V * com.x * com.x, M2.YY - V * com.y * com.y, M2.ZZ - V * com.z * com.z,
                M2.XY - V * com.x * com.y, M2.XZ - V * com.x * com.z, M2.YZ - V * com.y * com.z);
            var I = new BooleanVolumeGradient.Symmetric3(
                M2cm.YY + M2cm.ZZ, M2cm.XX + M2cm.ZZ, M2cm.XX + M2cm.YY, -M2cm.XY, -M2cm.XZ, -M2cm.YZ);
            Assert.True(Math.Abs(I.XY) > 1e-3, $"{label}: Ixy must be non-trivial");
            const double slack = 1e-12;
            double sc = Math.Max(1.0, M2.MaxAbs);
            AssertWithinBound(g.Volume, g.VolumeBound + slack, V, 1e-10, $"{label} V");
            for (int k = 0; k < 3; ++k) {
                AssertWithinBound(g.FirstMoment[k], g.FirstMomentBound[k] + slack * sc, M1[k], 1e-10 * sc, $"{label} M1[{k}]");
                AssertWithinBound(g.CenterOfMass[k], g.CenterOfMassBound[k] + slack * sc, com[k], 1e-10 * sc, $"{label} CoM[{k}]");
            }
            for (int c = 0; c < 6; ++c) {
                AssertWithinBound(g.SecondMoment[c], g.SecondMomentBound[c] + slack * sc, M2[c], 1e-10 * sc, $"{label} M2[{c}]");
                AssertWithinBound(g.CentralSecondMoment[c], g.CentralSecondMomentBound[c] + slack, M2cm[c], 1e-10, $"{label} M2cm[{c}]");
                AssertWithinBound(g.InertiaTensor[c], g.InertiaTensorBound[c] + slack, I[c], 1e-10, $"{label} I[{c}]");
            }
        }

        [Fact]
        public void InverseDesign_SE3CutoutOptimization_WithSkipMeshOutput_ConvergesAndAssemblesFinalMeshOnce()
        {
            DMesh3 housing = BooleanFuzzShapes.Box(0, 0, 0, 2, 1, 1);
            DMesh3 cutoutBase = BooleanFuzzShapes.Box(-0.35, -0.14, -0.30, 0.35, 0.14, 0.30);
            DMesh3 PoseMesh(Vector3d t, Vector3d w) => RigidTransform(cutoutBase, Vector3d.Zero, t, w);

            Vector3d targetT = new Vector3d(1.42, 0.55, 0.90);
            Vector3d targetW = new Vector3d(0.0, 0.0, 0.40);
            var targetBool = new ExactMeshBoolean(housing, PoseMesh(targetT, targetW), Ops.Difference) {
                RetainClassification = true, SkipMeshOutput = true
            };
            Assert.True(targetBool.Compute(), targetBool.Error);
            Assert.Null(targetBool.Result);
            var targetG = new BooleanVolumeGradient(targetBool) { ComputeFirstMoment = true, ComputeSecondMoment = true };
            Assert.True(targetG.Compute(), targetG.Error);
            double targetV = targetG.Volume;
            Vector3d targetCom = targetG.CenterOfMass;
            double targetIxy = targetG.InertiaTensor.XY;

            // Independent closed-form oracle for the target (not from BooleanVolumeGradient): the cutout's xy footprint lies inside
            // the housing and its z range is [0.6, 1.2], so the removed region R is the rotated 0.7 x 0.28 rectangle times z in [0.6, 1]:
            // V = 2 - 0.7 * 0.28 * 0.4 = 1.9216. Here the moment origin is the housing corner (0, 0, 0), so the world-M2 cross terms
            // (M1~ O^T + O M1~^T) vanish; the copy shifted by an integer offset below has a non-zero origin and checks them too.
            DMesh3 targetCut = PoseMesh(targetT, targetW);
            Assert.True(targetCut.CachedBounds.Min.x > 0 && targetCut.CachedBounds.Max.x < 2 && targetCut.CachedBounds.Min.y > 0 && targetCut.CachedBounds.Max.y < 1);
            Assert.True(targetCut.CachedBounds.Min.z > 0 && targetCut.CachedBounds.Max.z > 1);
            ClosedFormHousingMinusRotatedSlab(Vector3d.Zero, targetT, targetW.z, out double cfV, out _, out _);
            Assert.Equal(1.9216, cfV, 14);
            AssertMomentsMatchClosedForm(targetG, Vector3d.Zero, targetT, targetW.z, "target");
            Vector3d shift = new Vector3d(3, -2, 1);
            var shiftedBool = new ExactMeshBoolean(BooleanFuzzShapes.Map(housing, p => p + shift), PoseMesh(targetT + shift, targetW), Ops.Difference) {
                RetainClassification = true, SkipMeshOutput = true
            };
            Assert.True(shiftedBool.Compute(), shiftedBool.Error);
            var shiftedG = new BooleanVolumeGradient(shiftedBool) { ComputeFirstMoment = true, ComputeSecondMoment = true };
            Assert.True(shiftedG.Compute(), shiftedG.Error);
            Assert.True(shiftedG.MomentOrigin.x != 0 && shiftedG.MomentOrigin.y != 0 && shiftedG.MomentOrigin.z != 0, $"origin {shiftedG.MomentOrigin}");
            AssertMomentsMatchClosedForm(shiftedG, shift, targetT + shift, targetW.z, "shifted target");

            Vector3d curT = new Vector3d(1.85, 0.42, 0.84);
            double curRotZ = 0.05;
            Assert.True(PoseMesh(curT, new Vector3d(0, 0, curRotZ)).CachedBounds.Max.x > 2.0);
            Assert.True(PoseMesh(targetT, targetW).CachedBounds.Max.x < 2.0);

            int evalCount = 0;
            double EvalResidualAndJacobian(Vector3d t, double rotZ, out double[] r, out double[,] J)
            {
                evalCount++;
                DMesh3 posed = PoseMesh(t, new Vector3d(0, 0, rotZ));
                var b = new ExactMeshBoolean(housing, posed, Ops.Difference) {
                    RetainClassification = true,
                    SkipMeshOutput = true,
                };
                Assert.True(b.Compute(), b.Error);
                Assert.Null(b.Result);
                Assert.False(b.PhaseMilliseconds.ContainsKey("assembly"));
                Assert.False(b.PhaseMilliseconds.ContainsKey("rounding"));

                var g = new BooleanVolumeGradient(b) { ComputeFirstMoment = true, ComputeSecondMoment = true };
                Assert.True(g.Compute(), g.Error);

                double[] weights = { 1.0, 4.0, 4.0, 4.0, 8.0 };
                r = new[] {
                    weights[0] * (g.Volume - targetV),
                    weights[1] * (g.CenterOfMass.x - targetCom.x),
                    weights[2] * (g.CenterOfMass.y - targetCom.y),
                    weights[3] * (g.CenterOfMass.z - targetCom.z),
                    weights[4] * (g.InertiaTensor.XY - targetIxy),
                };
                var rows = new[] {
                    BooleanVolumeGradient.PullbackSE3(g.Gradient[1], posed, t),
                    BooleanVolumeGradient.PullbackSE3(g.CenterOfMassGradient(0, out _)[1], posed, t),
                    BooleanVolumeGradient.PullbackSE3(g.CenterOfMassGradient(1, out _)[1], posed, t),
                    BooleanVolumeGradient.PullbackSE3(g.CenterOfMassGradient(2, out _)[1], posed, t),
                    BooleanVolumeGradient.PullbackSE3(g.InertiaTensorGradient(3, out _)[1], posed, t),
                };
                J = new double[5, 4];
                for (int i = 0; i < 5; ++i) {
                    J[i, 0] = weights[i] * rows[i].Translation.x;
                    J[i, 1] = weights[i] * rows[i].Translation.y;
                    J[i, 2] = weights[i] * rows[i].Translation.z;
                    J[i, 3] = weights[i] * rows[i].Rotation.z;
                }
                double lossVal = 0;
                for (int i = 0; i < 5; ++i) lossVal += 0.5 * r[i] * r[i];
                return lossVal;
            }

            static double[] Solve4x4(double[,] A, double[] rhs)
            {
                var M = new double[4, 5];
                for (int i = 0; i < 4; ++i) {
                    for (int j = 0; j < 4; ++j) M[i, j] = A[i, j];
                    M[i, 4] = rhs[i];
                }
                for (int col = 0; col < 4; ++col) {
                    int piv = col;
                    for (int row = col + 1; row < 4; ++row)
                        if (Math.Abs(M[row, col]) > Math.Abs(M[piv, col])) piv = row;
                    for (int j = col; j < 5; ++j) { double tmp = M[col, j]; M[col, j] = M[piv, j]; M[piv, j] = tmp; }
                    double diag = M[col, col];
                    for (int j = col; j < 5; ++j) M[col, j] /= diag;
                    for (int row = 0; row < 4; ++row) {
                        if (row == col) continue;
                        double f = M[row, col];
                        for (int j = col; j < 5; ++j) M[row, j] -= f * M[col, j];
                    }
                }
                return new[] { M[0, 4], M[1, 4], M[2, 4], M[3, 4] };
            }

            double loss0 = EvalResidualAndJacobian(curT, curRotZ, out double[] r, out double[,] J);
            double loss = loss0;
            Assert.True(loss0 > 1e-4);

            double lambda = 1e-3;
            int iters = 0;
            for (; iters < 30 && loss > 1e-14; ++iters) {
                var H = new double[4, 4];
                var grad = new double[4];
                for (int a = 0; a < 4; ++a) {
                    for (int b = 0; b < 4; ++b) {
                        double s = 0;
                        for (int i = 0; i < 5; ++i) s += J[i, a] * J[i, b];
                        H[a, b] = s;
                    }
                    H[a, a] += lambda;
                    double gVal = 0;
                    for (int i = 0; i < 5; ++i) gVal += J[i, a] * r[i];
                    grad[a] = -gVal;
                }
                double[] step = Solve4x4(H, grad);
                double norm = Math.Sqrt(step[0] * step[0] + step[1] * step[1] + step[2] * step[2] + step[3] * step[3]);
                if (norm > 0.25) {
                    double cap = 0.25 / norm;
                    for (int a = 0; a < 4; ++a) step[a] *= cap;
                }
                Vector3d nextT = curT + new Vector3d(step[0], step[1], step[2]);
                double nextRz = curRotZ + step[3];
                double nextLoss = EvalResidualAndJacobian(nextT, nextRz, out double[] nr, out double[,] nJ);
                if (nextLoss < loss) {
                    curT = nextT; curRotZ = nextRz; r = nr; J = nJ; loss = nextLoss;
                    lambda = Math.Max(1e-9, lambda * 0.3);
                } else {
                    lambda *= 5.0;
                }
            }

            output.WriteLine($"SE(3) inverse design with SkipMeshOutput ({iters} iters, {evalCount} evals): loss {loss0:E3} -> {loss:E3}");
            Assert.True(evalCount > 1, $"expected multiple SkipMeshOutput evaluations, got {evalCount}");
            Assert.True(loss < 1e-12, $"did not converge: loss={loss:E3}");
            Assert.True((curT - targetT).Length < 1e-5, $"pose t mismatch: {curT} vs {targetT}");
            Assert.True(Math.Abs(curRotZ - targetW.z) < 1e-5, $"pose rotZ mismatch: {curRotZ} vs {targetW.z}");
            Assert.True(PoseMesh(curT, new Vector3d(0, 0, curRotZ)).CachedBounds.Max.x < 2.0);

            // Assemble the final rounded mesh ONCE at the converged pose and verify it is closed, valid, finite, clean, and hits targetV
            var finalBool = new ExactMeshBoolean(housing, PoseMesh(curT, new Vector3d(0, 0, curRotZ)), Ops.Difference);
            Assert.True(finalBool.Compute(), finalBool.Error);
            Assert.True(finalBool.PhaseMilliseconds.ContainsKey("assembly"));
            Assert.True(finalBool.RoundingClean);
            Assert.NotNull(finalBool.Result);
            Assert.True(finalBool.Result.IsClosed());
            Assert.True(finalBool.Result.CheckValidity(true, FailMode.ReturnOnly));
            foreach (Vector3d p in finalBool.Result.Vertices())
                Assert.True(p.IsFinite);
            double assembledVol = MeshMeasurements.VolumeArea(finalBool.Result, finalBool.Result.TriangleIndices(), finalBool.Result.GetVertex).x;
            Assert.True(Math.Abs(assembledVol - targetV) < 1e-5, $"assembled volume {assembledVol} vs target {targetV}");
            Assert.True(Math.Abs(assembledVol - cfV) < 1e-5, $"assembled volume {assembledVol} vs closed form {cfV}");
        }
    }
}
