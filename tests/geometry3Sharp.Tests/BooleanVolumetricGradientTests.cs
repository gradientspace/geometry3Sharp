using System;
using System.Collections.Generic;
using System.Linq;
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

            foreach (Ops op in new[] { Ops.Union, Ops.Difference }) {
                BooleanVolumeGradient g = RunMoments(a, b, op, true, true, false);
                BooleanVolumeGradient gs = RunMoments(aT, bT, op, true, true, false);

                double s1 = s.Scale;
                double s2 = s1 * s1;
                double s3 = s2 * s1;
                double s4 = s2 * s2;
                double s5 = s4 * s1;

                Vector3d pivot = new Vector3d(0.5, 0.5, 0.5);
                Vector3d pivotT = s.Apply(pivot);

                if (s.IsExact) {
                    // Exact 2^k scaling: bit-identical across every moment, tensor, gradient, pullback, and bound
                    Assert.Equal(g.Volume * s3, gs.Volume);
                    Assert.Equal(g.VolumeBound * s3, gs.VolumeBound);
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

                    Matrix3d R = s.Rotation;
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

            // 4c. Scale 2^-300: ShiftedFirstMoment (~ 2^-1200) underflows to subnormals while Volume (~ 2^-900) and
            // CenterOfMassGradient (O(1)) remain normal — CenterOfMassGradient must stay bit-identical to scale 1!
            double sSmall = ExactPoint3.ScaleB(1.0, -300);
            DMesh3 aSmall = BooleanFuzzShapes.Map(a, p => p * sSmall);
            DMesh3 bSmall = BooleanFuzzShapes.Map(Fx.RotatedBox(), p => p * sSmall);
            BooleanVolumeGradient gUnit = RunMoments(a, Fx.RotatedBox(), Ops.Union, true, false, false);
            BooleanVolumeGradient gSmall = RunMoments(aSmall, bSmall, Ops.Union, true, false, false);
            for (int k = 0; k < 3; ++k) {
                Vector3d[][] cUnit = gUnit.CenterOfMassGradient(k, out var cbUnit);
                Vector3d[][] cSmall = gSmall.CenterOfMassGradient(k, out var cbSmall);
                for (int m = 0; m < 2; ++m)
                    for (int v = 0; v < cUnit[m].Length; ++v)
                        for (int j = 0; j < 3; ++j) {
                            Assert.Equal(cUnit[m][v][j], cSmall[m][v][j]);
                            Assert.Equal(cbUnit[m][v][j], cbSmall[m][v][j]);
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
    }
}
