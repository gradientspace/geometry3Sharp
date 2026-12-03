// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace g3
{
    public sealed partial class BooleanVolumeGradient
    {
        /// <summary>
        /// Symmetric 3x3 tensor stored as its six independent components (XX, YY, ZZ, XY, XZ, YZ).
        /// Used for second volumetric moments M2 = integral(x x^T dx), central second moments M2_cm,
        /// inertia tensors I = tr(M2_cm) I_3 - M2_cm, and their certified error bounds.
        /// </summary>
        public struct Symmetric3
        {
            /// <summary> (0, 0) diagonal entry </summary>
            public double XX;
            /// <summary> (1, 1) diagonal entry </summary>
            public double YY;
            /// <summary> (2, 2) diagonal entry </summary>
            public double ZZ;
            /// <summary> (0, 1) = (1, 0) off-diagonal entry </summary>
            public double XY;
            /// <summary> (0, 2) = (2, 0) off-diagonal entry </summary>
            public double XZ;
            /// <summary> (1, 2) = (2, 1) off-diagonal entry </summary>
            public double YZ;

            /// <summary> zero symmetric 3x3 tensor </summary>
            public static readonly Symmetric3 Zero = default(Symmetric3);

            /// <summary> constructs a symmetric 3x3 tensor from (XX, YY, ZZ, XY, XZ, YZ) </summary>
            public Symmetric3(double xx, double yy, double zz, double xy, double xz, double yz)
            {
                XX = xx; YY = yy; ZZ = zz; XY = xy; XZ = xz; YZ = yz;
            }

            /// <summary> component by flat index: 0=XX, 1=YY, 2=ZZ, 3=XY, 4=XZ, 5=YZ </summary>
            public double this[int i] {
                get {
                    switch (i) {
                        case 0: return XX;
                        case 1: return YY;
                        case 2: return ZZ;
                        case 3: return XY;
                        case 4: return XZ;
                        case 5: return YZ;
                        default: throw new ArgumentOutOfRangeException(nameof(i));
                    }
                }
            }

            /// <summary> trace XX + YY + ZZ </summary>
            public double Trace => XX + YY + ZZ;

            /// <summary> maximum absolute value across all six components </summary>
            public double MaxAbs {
                get {
                    double a = Math.Max(Math.Abs(XX), Math.Max(Math.Abs(YY), Math.Abs(ZZ)));
                    double b = Math.Max(Math.Abs(XY), Math.Max(Math.Abs(XZ), Math.Abs(YZ)));
                    return Math.Max(a, b);
                }
            }

            /// <summary> converts to a full 3x3 matrix </summary>
            public Matrix3d ToMatrix3d() => new Matrix3d(XX, XY, XZ, XY, YY, YZ, XZ, YZ, ZZ);
        }

        /// <summary>
        /// Gradient of a scalar objective L with respect to an infinitesimal SE(3) rigid-body motion
        /// x_v(t, omega) = x_v + t + omega x (x_v - pivot) of one input mesh:
        /// Translation = dL/dt = sum_v g_v, Rotation = dL/domega = sum_v (x_v - pivot) x g_v,
        /// with certified per-component error bounds.
        /// </summary>
        public struct RigidBodyGradient
        {
            /// <summary> translation gradient dL/dt </summary>
            public Vector3d Translation;
            /// <summary> rotation (torque) gradient dL/domega about the chosen pivot (radians) </summary>
            public Vector3d Rotation;
            /// <summary> certified per-component error bound on Translation </summary>
            public Vector3d TranslationBound;
            /// <summary> certified per-component error bound on Rotation </summary>
            public Vector3d RotationBound;
        }

        // ---- Opt-in volumetric moment & weighted integral settings (all off by default) ----

        /// <summary>
        /// Default false (zero overhead, bit-identical to runs without moments). When true, Compute() also evaluates
        /// FirstMoment = integral(x dx), ShiftedFirstMoment = integral((x - MomentOrigin) dx), CenterOfMass = M1 / V,
        /// and their certified per-vertex gradients.
        /// </summary>
        public bool ComputeFirstMoment = false;

        /// <summary>
        /// Default false. When true, Compute() also evaluates SecondMoment = integral(x x^T dx), ShiftedSecondMoment,
        /// CentralSecondMoment (about CenterOfMass), InertiaTensor (unit density about CenterOfMass), and their certified
        /// per-vertex gradients (also enables first-moment outputs needed for CenterOfMass and central shifts).
        /// </summary>
        public bool ComputeSecondMoment = false;

        /// <summary>
        /// Default false. When true, Compute() also evaluates the linear weighted integral
        /// WeightedIntegral = integral((WeightConstant + WeightLinear . x) dx) (e.g., hydrostatic buoyancy or cut-fill)
        /// and its certified per-vertex gradient WeightedGradient.
        /// </summary>
        public bool ComputeWeightedIntegral = false;

        /// <summary> constant term c0 of the linear weight w(x) = c0 + c1 . x when ComputeWeightedIntegral is true </summary>
        public double WeightConstant = 0.0;

        /// <summary> linear gradient c1 of the linear weight w(x) = c0 + c1 . x when ComputeWeightedIntegral is true </summary>
        public Vector3d WeightLinear = Vector3d.Zero;

        // ---- Volumetric moment & weighted integral outputs (populated on demand, reset on every Compute()) ----

        /// <summary>
        /// shift origin O used for ShiftedFirstMoment and ShiftedSecondMoment (an input vertex of a kept piece on the fast
        /// path, or the rounded midpoint of the exact arrangement grid center Center * 2^e on the fallback path, relative to
        /// which shifted moments are integrated; zero when no moments were requested or result is empty)
        /// </summary>
        public Vector3d MomentOrigin;

        /// <summary> first moment relative to MomentOrigin: integral_Omega (x - MomentOrigin) dx </summary>
        public Vector3d ShiftedFirstMoment;
        /// <summary> certified per-component error bound on ShiftedFirstMoment </summary>
        public Vector3d ShiftedFirstMomentBound;

        /// <summary> world first moment: integral_Omega x dx </summary>
        public Vector3d FirstMoment;
        /// <summary> certified per-component error bound on FirstMoment </summary>
        public Vector3d FirstMomentBound;

        /// <summary>
        /// center of mass FirstMoment / Volume (computed as MomentOrigin + ShiftedFirstMoment / Volume to avoid UTM
        /// cancellation; zero with zero bound when exact Volume == [0, 0]; zero with PositiveInfinity bound when the
        /// volume interval straddles 0 without failing Compute())
        /// </summary>
        public Vector3d CenterOfMass;
        /// <summary> certified per-component error bound on CenterOfMass (PositiveInfinity when the volume interval straddles 0) </summary>
        public Vector3d CenterOfMassBound;

        /// <summary>
        /// per-axis, per-mesh, per-vertex gradient of ShiftedFirstMoment: ShiftedFirstMomentGradient[axis 0..2][mesh][vid]
        /// = d(integral (x_axis - O_axis) dx) / dx_v (holding O = MomentOrigin fixed; UTM-cancellation-free)
        /// </summary>
        public Vector3d[][][] ShiftedFirstMomentGradient;
        /// <summary> certified per-component error bound on ShiftedFirstMomentGradient </summary>
        public Vector3d[][][] ShiftedFirstMomentGradientBound;

        /// <summary> per-axis, per-mesh, per-vertex gradient of FirstMoment: FirstMomentGradient[axis 0..2][mesh][vid] = d(M1_axis) / dx_v </summary>
        public Vector3d[][][] FirstMomentGradient;
        /// <summary> certified per-component error bound on FirstMomentGradient </summary>
        public Vector3d[][][] FirstMomentGradientBound;

        /// <summary> second moment relative to MomentOrigin: integral_Omega (x - MomentOrigin)(x - MomentOrigin)^T dx </summary>
        public Symmetric3 ShiftedSecondMoment;
        /// <summary> certified per-component error bound on ShiftedSecondMoment </summary>
        public Symmetric3 ShiftedSecondMomentBound;

        /// <summary> world second moment about the origin: integral_Omega x x^T dx </summary>
        public Symmetric3 SecondMoment;
        /// <summary> certified per-component error bound on SecondMoment </summary>
        public Symmetric3 SecondMomentBound;

        /// <summary>
        /// central second moment about CenterOfMass: integral_Omega (x - CoM)(x - CoM)^T dx (UTM-cancellation-free;
        /// zero with PositiveInfinity bound when the volume interval straddles 0)
        /// </summary>
        public Symmetric3 CentralSecondMoment;
        /// <summary> certified per-component error bound on CentralSecondMoment (PositiveInfinity when the volume interval straddles 0) </summary>
        public Symmetric3 CentralSecondMomentBound;

        /// <summary>
        /// unit-density inertia tensor about CenterOfMass: I = tr(CentralSecondMoment) I_3 - CentralSecondMoment
        /// (zero with PositiveInfinity bound when the volume interval straddles 0)
        /// </summary>
        public Symmetric3 InertiaTensor;
        /// <summary> certified per-component error bound on InertiaTensor (PositiveInfinity when the volume interval straddles 0) </summary>
        public Symmetric3 InertiaTensorBound;

        /// <summary>
        /// per-component (0=XX, 1=YY, 2=ZZ, 3=XY, 4=XZ, 5=YZ), per-mesh, per-vertex gradient of ShiftedSecondMoment
        /// (holding O = MomentOrigin fixed; UTM-cancellation-free)
        /// </summary>
        public Vector3d[][][] ShiftedSecondMomentGradient;
        /// <summary> certified per-component error bound on ShiftedSecondMomentGradient </summary>
        public Vector3d[][][] ShiftedSecondMomentGradientBound;

        /// <summary> per-component (0=XX, 1=YY, 2=ZZ, 3=XY, 4=XZ, 5=YZ), per-mesh, per-vertex gradient of SecondMoment </summary>
        public Vector3d[][][] SecondMomentGradient;
        /// <summary> certified per-component error bound on SecondMomentGradient </summary>
        public Vector3d[][][] SecondMomentGradientBound;

        /// <summary> linear weighted integral: integral_Omega (WeightConstant + WeightLinear . x) dx </summary>
        public double WeightedIntegral;
        /// <summary> certified error bound on WeightedIntegral </summary>
        public double WeightedIntegralBound;

        /// <summary> per-mesh, per-vertex gradient of WeightedIntegral: dW/dx_v </summary>
        public Vector3d[][] WeightedGradient;
        /// <summary> certified per-component error bound on WeightedGradient </summary>
        public Vector3d[][] WeightedGradientBound;

        // Cached normalized volume/centroid intervals and O(1) normalized IV3 gradient accumulators from finalize_moments
        // (reset on every Compute()) so CenterOfMassGradient, CentralSecondMomentGradient, and InertiaTensorGradient stay
        // exact and 2^k bit-identical at extreme scales (e.g. 2^-400, down to about 2^-511 where vAcc turns subnormal) where world-scaled ShiftedFirstMomentGradient
        // (~ 2^(3 E_vol)) underflows to subnormals or zero.
        ExactInterval cachedVolNorm;
        IV3 cachedCTildeNorm;
        IV3[][] cachedVAccNorm;
        IV3[][][] cachedM1AccNorm;
        IV3[][][] cachedM2AccNorm;
        int cachedEVol;
        bool cachedEmptyVol;
        bool cachedVolStraddlesZero;

        static readonly Vector3d InfVec = new Vector3d(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        static readonly Symmetric3 InfSym = new Symmetric3(
            double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
            double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool is_zero_iv3(IV3 v) => zero(v.X) && zero(v.Y) && zero(v.Z);

        // ---- Convenience gradient helpers (derived from normalized shifted accumulators to avoid UTM cancellation and subnormal underflow) ----

        /// <summary>
        /// Computes the per-vertex gradient d(CenterOfMass[axis]) / dx_v and its certified per-component error bound
        /// directly from the normalized O(1) shifted accumulators: (d(ShiftedFirstMoment[axis])/dx - c_tilde[axis] * dV/dx) / V.
        /// Remains exact and 2^k bit-identical even when world-scaled moments underflow to subnormals (e.g., 2^-400), down to about 2^-511 where the volume accumulator itself turns subnormal.
        /// Requires ComputeFirstMoment (or ComputeSecondMoment / ComputeWeightedIntegral) to have been enabled in Compute().
        /// Returns zero arrays if exact Volume == [0, 0], or zero values with PositiveInfinity bounds on active vertices
        /// when the volume interval straddles 0 (or throws InvalidOperationException if first moment was not computed).
        /// </summary>
        // the message of a moment getter without the moment: after a failed Compute() its Error, not the advice to set the flag (#1786)
        string not_computed(string moment, string flag)
        {
            if (Error != null) return moment + " moment is not available: the last Compute() failed (" + Error + ").";
            return moment + " moment was not computed; set " + flag + " = true and call Compute() first.";
        }

        public Vector3d[][] CenterOfMassGradient(int axis, out Vector3d[][] bound)
        {
            if (axis < 0 || axis > 2)
                throw new ArgumentOutOfRangeException(nameof(axis));
            if (cachedM1AccNorm == null || cachedVAccNorm == null || Gradient == null)
                throw new InvalidOperationException(not_computed("First", "ComputeFirstMoment"));

            int nm = cachedVAccNorm.Length;
            var res = new Vector3d[nm][];
            bound = new Vector3d[nm][];
            bool zeroVol = cachedEmptyVol;
            bool undefVol = cachedVolStraddlesZero;
            ExactInterval volN = cachedVolNorm;
            ExactInterval cTildeN = axis == 0 ? cachedCTildeNorm.X : axis == 1 ? cachedCTildeNorm.Y : cachedCTildeNorm.Z;

            for (int m = 0; m < nm; ++m) {
                IV3[] vAcc = cachedVAccNorm[m];
                IV3[] m1Acc = cachedM1AccNorm[axis][m];
                int nv = vAcc.Length;
                res[m] = new Vector3d[nv];
                bound[m] = new Vector3d[nv];
                if (zeroVol)
                    continue;
                for (int v = 0; v < nv; ++v) {
                    IV3 vm = vAcc[v], mm = m1Acc[v];
                    if (is_zero_iv3(vm) && is_zero_iv3(mm))
                        continue;
                    if (undefVol) {
                        bound[m][v] = InfVec;
                        continue;
                    }
                    IV3 num = mm - vm * cTildeN;
                    IV3 q = num / volN;
                    res[m][v] = q.Mid(0, out bound[m][v]);
                }
            }
            return res;
        }

        /// <summary>
        /// Computes the per-vertex gradient d(CentralSecondMoment[component]) / dx_v (0=XX, 1=YY, 2=ZZ, 3=XY, 4=XZ, 5=YZ)
        /// and its certified per-component error bound directly from the normalized O(1) shifted accumulators (UTM-cancellation-free).
        /// Requires ComputeSecondMoment = true in Compute().
        /// Returns zero arrays if exact Volume == [0, 0], or zero values with PositiveInfinity bounds on active vertices
        /// when the volume interval straddles 0.
        /// </summary>
        public Vector3d[][] CentralSecondMomentGradient(int component, out Vector3d[][] bound)
        {
            if (component < 0 || component > 5)
                throw new ArgumentOutOfRangeException(nameof(component));
            if (cachedM2AccNorm == null || cachedM1AccNorm == null || cachedVAccNorm == null || Gradient == null)
                throw new InvalidOperationException(not_computed("Second", "ComputeSecondMoment"));

            int a = CompA[component], b = CompB[component];
            int nm = cachedVAccNorm.Length;
            var res = new Vector3d[nm][];
            bound = new Vector3d[nm][];
            bool zeroVol = cachedEmptyVol;
            bool undefVol = cachedVolStraddlesZero;
            ExactInterval ca = a == 0 ? cachedCTildeNorm.X : a == 1 ? cachedCTildeNorm.Y : cachedCTildeNorm.Z;
            ExactInterval cb = b == 0 ? cachedCTildeNorm.X : b == 1 ? cachedCTildeNorm.Y : cachedCTildeNorm.Z;
            ExactInterval cab = mul(ca, cb);
            int eVol = cachedEVol;

            for (int m = 0; m < nm; ++m) {
                IV3[] vAcc = cachedVAccNorm[m];
                IV3[] m1a = cachedM1AccNorm[a][m];
                IV3[] m1b = cachedM1AccNorm[b][m];
                IV3[] m2 = cachedM2AccNorm[component][m];
                int nv = vAcc.Length;
                res[m] = new Vector3d[nv];
                bound[m] = new Vector3d[nv];
                if (zeroVol)
                    continue;
                for (int v = 0; v < nv; ++v) {
                    IV3 vm = vAcc[v], s1a = m1a[v], s1b = m1b[v], s2 = m2[v];
                    if (is_zero_iv3(vm) && is_zero_iv3(s1a) && is_zero_iv3(s1b) && is_zero_iv3(s2))
                        continue;
                    if (undefVol) {
                        bound[m][v] = InfVec;
                        continue;
                    }
                    IV3 termNorm = s2 - s1b * ca - s1a * cb + vm * cab;
                    res[m][v] = termNorm.Mid(4 * eVol, out bound[m][v]);
                }
            }
            return res;
        }

        /// <summary>
        /// Computes the per-vertex gradient d(InertiaTensor[component]) / dx_v (0=XX, 1=YY, 2=ZZ, 3=XY, 4=XZ, 5=YZ)
        /// and its certified per-component error bound directly from the normalized O(1) shifted accumulators (UTM-cancellation-free).
        /// Requires ComputeSecondMoment = true in Compute().
        /// Returns zero arrays if exact Volume == [0, 0], or zero values with PositiveInfinity bounds on active vertices
        /// when the volume interval straddles 0.
        /// </summary>
        public Vector3d[][] InertiaTensorGradient(int component, out Vector3d[][] bound)
        {
            if (component < 0 || component > 5)
                throw new ArgumentOutOfRangeException(nameof(component));
            if (cachedM2AccNorm == null || cachedM1AccNorm == null || cachedVAccNorm == null || Gradient == null)
                throw new InvalidOperationException(not_computed("Second", "ComputeSecondMoment"));
            if (component >= 3) {
                // Off-diagonal inertia I_ab = -M2_cm_ab
                Vector3d[][] mGrad = CentralSecondMomentGradient(component, out bound);
                for (int m = 0; m < mGrad.Length; ++m)
                    for (int v = 0; v < mGrad[m].Length; ++v)
                        mGrad[m][v] = -mGrad[m][v];
                return mGrad;
            }
            // Diagonal inertia I_aa = M2_cm_bb + M2_cm_cc, evaluated in normalized O(1) units before final 2^(4 E_vol) scale
            int c1 = (component + 1) % 3;
            int c2 = (component + 2) % 3;
            int nm = cachedVAccNorm.Length;
            var res = new Vector3d[nm][];
            bound = new Vector3d[nm][];
            bool zeroVol = cachedEmptyVol;
            bool undefVol = cachedVolStraddlesZero;
            ExactInterval cc1 = c1 == 0 ? cachedCTildeNorm.X : c1 == 1 ? cachedCTildeNorm.Y : cachedCTildeNorm.Z;
            ExactInterval cc2 = c2 == 0 ? cachedCTildeNorm.X : c2 == 1 ? cachedCTildeNorm.Y : cachedCTildeNorm.Z;
            ExactInterval c1Sq = mul(cc1, cc1), c2Sq = mul(cc2, cc2);
            ExactInterval twoC1 = mul(ExactInterval.Of(2), cc1), twoC2 = mul(ExactInterval.Of(2), cc2);
            ExactInterval cSqSum = add(c1Sq, c2Sq);
            int eVol = cachedEVol;
            for (int m = 0; m < nm; ++m) {
                IV3[] vAcc = cachedVAccNorm[m];
                IV3[] m1a = cachedM1AccNorm[c1][m];
                IV3[] m1b = cachedM1AccNorm[c2][m];
                IV3[] m2a = cachedM2AccNorm[c1][m];
                IV3[] m2b = cachedM2AccNorm[c2][m];
                int nv = vAcc.Length;
                res[m] = new Vector3d[nv];
                bound[m] = new Vector3d[nv];
                if (zeroVol)
                    continue;
                for (int v = 0; v < nv; ++v) {
                    IV3 vm = vAcc[v], s1a = m1a[v], s1b = m1b[v], s2a = m2a[v], s2b = m2b[v];
                    if (is_zero_iv3(vm) && is_zero_iv3(s1a) && is_zero_iv3(s1b) && is_zero_iv3(s2a) && is_zero_iv3(s2b))
                        continue;
                    if (undefVol) {
                        bound[m][v] = InfVec;
                        continue;
                    }
                    IV3 sumNorm = (s2a + s2b) - s1a * twoC1 - s1b * twoC2 + vm * cSqSum;
                    res[m][v] = sumNorm.Mid(4 * eVol, out bound[m][v]);
                }
            }
            return res;
        }

        // ---- Static pullback helpers ----

        /// <summary>
        /// Interval-certified SE(3) rigid-body pullback of a per-vertex gradient on one input mesh about a pivot point:
        /// Translation = sum_v g_v, Rotation = sum_v (x_v - pivot) x g_v.
        /// Uses Knuth's TwoDiff and ExactInterval so UTM offsets cancel when pivot is near the mesh and every
        /// component carries a sound error bound (passing vertexBounds propagates input gradient bounds too).
        /// vertexGradients (and vertexBounds, when provided) must have at least inputMesh.MaxVertexID entries.
        /// </summary>
        public static RigidBodyGradient PullbackSE3(
            IReadOnlyList<Vector3d> vertexGradients,
            DMesh3 inputMesh,
            Vector3d pivot,
            IReadOnlyList<Vector3d> vertexBounds = null)
        {
            if (vertexGradients == null)
                throw new ArgumentNullException(nameof(vertexGradients));
            if (inputMesh == null)
                throw new ArgumentNullException(nameof(inputMesh));
            if (vertexGradients.Count < inputMesh.MaxVertexID)
                throw new ArgumentException($"vertexGradients has length {vertexGradients.Count}, expected at least inputMesh.MaxVertexID ({inputMesh.MaxVertexID}).", nameof(vertexGradients));
            if (vertexBounds != null && vertexBounds.Count < inputMesh.MaxVertexID)
                throw new ArgumentException($"vertexBounds has length {vertexBounds.Count}, expected at least inputMesh.MaxVertexID ({inputMesh.MaxVertexID}).", nameof(vertexBounds));
            if (!is_finite_vec(pivot)) {
                var inf = new Vector3d(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
                return new RigidBodyGradient { TranslationBound = inf, RotationBound = inf };
            }

            IV3 tAcc = default(IV3);
            IV3 wAcc = default(IV3);

            foreach (int v in inputMesh.VertexIndices()) {
                Vector3d g = vertexGradients[v];
                Vector3d gb = vertexBounds != null ? vertexBounds[v] : Vector3d.Zero;
                if (g == Vector3d.Zero && gb == Vector3d.Zero)
                    continue;
                IV3 gI = enclose_vec(g, gb);
                tAcc = tAcc + gI;
                Vector3d p = inputMesh.GetVertex(v);
                IV3 rI = new IV3(
                    exact_diff_interval(p.x, pivot.x),
                    exact_diff_interval(p.y, pivot.y),
                    exact_diff_interval(p.z, pivot.z));
                wAcc = wAcc + rI.Cross(gI);
            }

            Vector3d tb, wb;
            Vector3d t = tAcc.Mid(0, out tb);
            Vector3d w = wAcc.Mid(0, out wb);
            return new RigidBodyGradient {
                Translation = t,
                Rotation = w,
                TranslationBound = tb,
                RotationBound = wb
            };
        }

        /// <summary>
        /// Chain-rule pullback (plain double accumulation, no interval bounds) from per-vertex gradients dL/dx_v
        /// to an arbitrary parameter vector theta of length paramCount: result[j] = sum_v (dL/dx_v) . (dx_v / dtheta_j).
        /// Skips vertices with zero gradient.
        /// </summary>
        public static double[] PullbackParameters(
            IReadOnlyList<Vector3d> vertexGradients,
            Func<int, Vector3d[]> dVertex_dParams,
            int paramCount)
        {
            if (vertexGradients == null)
                throw new ArgumentNullException(nameof(vertexGradients));
            if (dVertex_dParams == null)
                throw new ArgumentNullException(nameof(dVertex_dParams));
            if (paramCount < 0)
                throw new ArgumentOutOfRangeException(nameof(paramCount));

            var res = new double[paramCount];
            if (paramCount == 0)
                return res;
            int n = vertexGradients.Count;
            for (int v = 0; v < n; ++v) {
                Vector3d g = vertexGradients[v];
                if (g == Vector3d.Zero)
                    continue;
                Vector3d[] jac = dVertex_dParams(v);
                if (jac == null)
                    continue;
                if (jac.Length < paramCount)
                    throw new ArgumentException($"dVertex_dParams({v}) returned length {jac.Length}, expected at least {paramCount}.");
                for (int j = 0; j < paramCount; ++j)
                    res[j] += g.Dot(jac[j]);
            }
            return res;
        }

        // ---- Internal moment accumulation state & helpers ----

        static readonly int[] CompA = { 0, 1, 2, 0, 0, 1 };
        static readonly int[] CompB = { 0, 1, 2, 1, 2, 2 };

        sealed class MomentState
        {
            public readonly bool NeedM2;
            public ExactInterval M1X, M1Y, M1Z;
            public ExactInterval M2XX, M2YY, M2ZZ, M2XY, M2XZ, M2YZ;
            public readonly IV3[][][] M1Acc; // [3][nm][maxVid]
            public readonly IV3[][][] M2Acc; // [6][nm][maxVid] or null

            public readonly ExactInterval Half = ExactInterval.Of(0.5);
            public readonly ExactInterval NegHalf = ExactInterval.Of(-0.5);
            public readonly ExactInterval Quarter = ExactInterval.Of(0.25);
            public readonly ExactInterval Third = ExactInterval.Of(1) / ExactInterval.Of(3);
            public readonly ExactInterval Sixth = ExactInterval.Of(1) / ExactInterval.Of(6);
            public readonly ExactInterval Tenth = ExactInterval.Of(1) / ExactInterval.Of(10);
            public readonly ExactInterval Twelfth = ExactInterval.Of(1) / ExactInterval.Of(12);
            public readonly ExactInterval Thirtieth = ExactInterval.Of(1) / ExactInterval.Of(30);
            public readonly ExactInterval Sixtieth = ExactInterval.Of(1) / ExactInterval.Of(60);

            public MomentState(ExactMeshArrangement arr, int nm, bool needM2)
            {
                NeedM2 = needM2;
                M1Acc = new IV3[3][][];
                for (int a = 0; a < 3; ++a) {
                    M1Acc[a] = new IV3[nm][];
                    for (int m = 0; m < nm; ++m)
                        M1Acc[a][m] = new IV3[arr.Meshes[m].MaxVertexID];
                }
                if (needM2) {
                    M2Acc = new IV3[6][][];
                    for (int c = 0; c < 6; ++c) {
                        M2Acc[c] = new IV3[nm][];
                        for (int m = 0; m < nm; ++m)
                            M2Acc[c][m] = new IV3[arr.Meshes[m].MaxVertexID];
                    }
                }
            }
        }

        void reset_moments()
        {
            MomentOrigin = Vector3d.Zero;
            ShiftedFirstMoment = ShiftedFirstMomentBound = Vector3d.Zero;
            FirstMoment = FirstMomentBound = Vector3d.Zero;
            CenterOfMass = CenterOfMassBound = Vector3d.Zero;
            ShiftedFirstMomentGradient = ShiftedFirstMomentGradientBound = null;
            FirstMomentGradient = FirstMomentGradientBound = null;
            ShiftedSecondMoment = ShiftedSecondMomentBound = Symmetric3.Zero;
            SecondMoment = SecondMomentBound = Symmetric3.Zero;
            CentralSecondMoment = CentralSecondMomentBound = Symmetric3.Zero;
            InertiaTensor = InertiaTensorBound = Symmetric3.Zero;
            ShiftedSecondMomentGradient = ShiftedSecondMomentGradientBound = null;
            SecondMomentGradient = SecondMomentGradientBound = null;
            WeightedIntegral = WeightedIntegralBound = 0;
            WeightedGradient = WeightedGradientBound = null;
            cachedVolNorm = default(ExactInterval);
            cachedCTildeNorm = default(IV3);
            cachedVAccNorm = null;
            cachedM1AccNorm = null;
            cachedM2AccNorm = null;
            cachedEVol = 0;
            cachedEmptyVol = true;
            cachedVolStraddlesZero = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool is_finite_double(double x) => !double.IsNaN(x) && !double.IsInfinity(x);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool is_finite_vec(Vector3d v) => is_finite_double(v.x) && is_finite_double(v.y) && is_finite_double(v.z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ExactInterval enclose_scalar(double val, double bound)
        {
            if (double.IsNaN(val) || double.IsInfinity(val) || double.IsNaN(bound) || double.IsInfinity(bound))
                return new ExactInterval(double.NegativeInfinity, double.PositiveInfinity);
            if (bound == 0)
                return ExactInterval.Of(val);
            ExactInterval v = ExactInterval.Of(val), b = ExactInterval.Of(Math.Abs(bound));
            return new ExactInterval((v - b).Lo, (v + b).Hi);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static IV3 enclose_vec(Vector3d val, Vector3d bound)
            => new IV3(enclose_scalar(val.x, bound.x), enclose_scalar(val.y, bound.y), enclose_scalar(val.z, bound.z));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ExactInterval exact_diff_interval(double a, double b)
        {
            if (try_two_diff(a, b, out ExactInterval d, out _))
                return d;
            return sub(ExactInterval.Of(a), ExactInterval.Of(b));
        }

        [MethodImpl(JitHints.Optimize)]
        bool scan_vol_vertex(Vector3d v, Vector3d volOrigin, ref int volTop)
        {
            if (!try_two_diff(v.x, volOrigin.x, out _, out int ex)
                || !try_two_diff(v.y, volOrigin.y, out _, out int ey)
                || !try_two_diff(v.z, volOrigin.z, out _, out int ez))
                return false;
            int m = Math.Max(ex, Math.Max(ey, ez));
            if (m > volTop)
                volTop = m;
            return true;
        }

        [MethodImpl(JitHints.Optimize)]
        bool scan_vol_point(int pid, int volOriginId, Vector3d volOrigin, ref int volTop)
        {
            int c = arr.Canonical(pid);
            if (c == volOriginId)
                return true;
            if (arr.KindOf(c) == ExactMeshArrangement.PointKind.Input)
                return scan_vol_vertex(arr.PointToVector(c), volOrigin, ref volTop);
            ExactPoint3 a = P(c), b = P(volOriginId);
            if (a.Equals(b) == false) {
                long mag = magnitude(ExactPoint3.CreateUnreduced(a.X * b.W - b.X * a.W, a.Y * b.W - b.Y * a.W, a.Z * b.W - b.Z * a.W, a.W * b.W)) + e;
                if (mag > volTop)
                    volTop = (int)mag;
            }
            return true;
        }

        [MethodImpl(JitHints.Optimize)]
        IV3 moment_point_exact(int pid, int S_grid)
        {
            ExactPoint3 p = P(pid);
            return new IV3(enclose(p.X, p.W, -S_grid), enclose(p.Y, p.W, -S_grid), enclose(p.Z, p.W, -S_grid));
        }

        [MethodImpl(JitHints.Optimize)]
        IV3 moment_vertex_uncut(Vector3d v, int cornerPid, bool fastVol, Vector3d volOrigin, int E_vol, int S_grid)
        {
            if (fastVol) {
                if (!try_input_diff(v, volOrigin, E_vol, out IV3 d))
                    throw new InvalidOperationException("fastVol invariant violated");
                return d;
            }
            return moment_point_exact(cornerPid, S_grid);
        }

        // Maps it.Corners (a, b, c) to mesh vertex IDs (va, vb, vc) in arrangement corner order (fast path checks direct match).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void resolve_uncut_vids(ExactMeshArrangement.InputTriangle it, Index3i v, out int va, out int vb, out int vc)
        {
            int[] vpts = arr.VertexPoints[it.Mesh];
            int vp0 = arr.Canonical(vpts[v.a]), vp1 = arr.Canonical(vpts[v.b]), vp2 = arr.Canonical(vpts[v.c]);
            int c0 = arr.Canonical(it.Corners.a), c1 = arr.Canonical(it.Corners.b), c2 = arr.Canonical(it.Corners.c);
            if (c0 == vp0 && c1 == vp1 && c2 == vp2) {
                va = v.a; vb = v.b; vc = v.c;
                return;
            }
            va = c0 == vp0 ? v.a : c0 == vp1 ? v.b : v.c;
            vb = c1 == vp0 ? v.a : c1 == vp1 ? v.b : v.c;
            vc = c2 == vp0 ? v.a : c2 == vp1 ? v.b : v.c;
        }

        // Exact simplex basis integrals on one axis u = (u0, u1, u2):
        //   triSq = (1/|T|) int_T u^2 dA
        //   m1w_j = (1/|T|) int_T u * alpha_j dA = (u0 + u1 + u2 + u_j) / 12
        //   triCube = (1/|T|) int_T u^3 dA (when needM2)
        //   m2w_j = (1/|T|) int_T u^2 * alpha_j dA (when needM2)
        [MethodImpl(JitHints.Optimize)]
        static void axis_basis(
            ExactInterval u0, ExactInterval u1, ExactInterval u2, bool needM2, MomentState ms,
            out ExactInterval triSq, out ExactInterval m1w0, out ExactInterval m1w1, out ExactInterval m1w2,
            out ExactInterval triCube, out ExactInterval m2w0, out ExactInterval m2w1, out ExactInterval m2w2)
        {
            ExactInterval sum = add(add(u0, u1), u2);
            m1w0 = mul(add(sum, u0), ms.Twelfth);
            m1w1 = mul(add(sum, u1), ms.Twelfth);
            m1w2 = mul(add(sum, u2), ms.Twelfth);

            ExactInterval sq0 = mul(u0, u0), sq1 = mul(u1, u1), sq2 = mul(u2, u2);
            ExactInterval sumSq = add(add(sq0, sq1), sq2);
            ExactInterval p01 = mul(u0, u1), p12 = mul(u1, u2), p20 = mul(u2, u0);
            ExactInterval sumP = add(add(p01, p12), p20);
            ExactInterval sqBase = add(sumSq, sumP);
            triSq = mul(sqBase, ms.Sixth);

            if (needM2) {
                triCube = mul(add(mul(sum, sumSq), mul(u0, p12)), ms.Tenth);
                ExactInterval two = ExactInterval.Of(2);
                m2w0 = mul(add(add(sqBase, mul(two, sq0)), add(p01, p20)), ms.Thirtieth);
                m2w1 = mul(add(add(sqBase, mul(two, sq1)), add(p01, p12)), ms.Thirtieth);
                m2w2 = mul(add(add(sqBase, mul(two, sq2)), add(p12, p20)), ms.Thirtieth);
            } else {
                triCube = m2w0 = m2w1 = m2w2 = default(ExactInterval);
            }
        }

        // Cross-axis simplex basis: m2w_j = (1/|T|) int_T u * v * alpha_j dA
        [MethodImpl(JitHints.Optimize)]
        static void cross_basis(
            ExactInterval u0, ExactInterval u1, ExactInterval u2,
            ExactInterval v0, ExactInterval v1, ExactInterval v2, MomentState ms,
            out ExactInterval w0, out ExactInterval w1, out ExactInterval w2)
        {
            ExactInterval d0 = mul(u0, v0), d1 = mul(u1, v1), d2 = mul(u2, v2);
            ExactInterval sumD = add(add(d0, d1), d2);
            ExactInterval c01 = add(mul(u0, v1), mul(u1, v0));
            ExactInterval c12 = add(mul(u1, v2), mul(u2, v1));
            ExactInterval c20 = add(mul(u2, v0), mul(u0, v2));
            ExactInterval sumC = add(add(c01, c12), c20);
            ExactInterval two = ExactInterval.Of(2), four = ExactInterval.Of(4);
            ExactInterval base2 = add(mul(two, sumD), sumC);
            w0 = mul(add(add(base2, mul(four, d0)), add(c01, c20)), ms.Sixtieth);
            w1 = mul(add(add(base2, mul(four, d1)), add(c01, c12)), ms.Sixtieth);
            w2 = mul(add(add(base2, mul(four, d2)), add(c12, c20)), ms.Sixtieth);
        }

        [MethodImpl(JitHints.Optimize)]
        void accumulate_moments_uncut(
            MomentState ms, ExactMeshArrangement.InputTriangle it, Index3i v, bool isFlip,
            int E, IV3 n2, IV3 p0FromVol, bool fastVol, Vector3d volOrigin, int E_vol, int S_grid)
        {
            IV3 u0 = fastVol ? p0FromVol : moment_point_exact(it.Corners.a, S_grid);
            IV3 u1 = moment_vertex_uncut(it.V1, it.Corners.b, fastVol, volOrigin, E_vol, S_grid);
            IV3 u2 = moment_vertex_uncut(it.V2, it.Corners.c, fastVol, volOrigin, E_vol, S_grid);

            ExactInterval sHalf = isFlip ? ms.NegHalf : ms.Half;
            IV3 sN_mom = scale(n2 * sHalf, 2 * (E - E_vol));

            bool needM2 = ms.NeedM2;
            axis_basis(u0.X, u1.X, u2.X, needM2, ms, out ExactInterval sqX, out ExactInterval m1x0, out ExactInterval m1x1, out ExactInterval m1x2, out ExactInterval cbX, out ExactInterval m2xx0, out ExactInterval m2xx1, out ExactInterval m2xx2);
            axis_basis(u0.Y, u1.Y, u2.Y, needM2, ms, out ExactInterval sqY, out ExactInterval m1y0, out ExactInterval m1y1, out ExactInterval m1y2, out ExactInterval cbY, out ExactInterval m2yy0, out ExactInterval m2yy1, out ExactInterval m2yy2);
            axis_basis(u0.Z, u1.Z, u2.Z, needM2, ms, out ExactInterval sqZ, out ExactInterval m1z0, out ExactInterval m1z1, out ExactInterval m1z2, out ExactInterval cbZ, out ExactInterval m2zz0, out ExactInterval m2zz1, out ExactInterval m2zz2);

            // Shifted first moment M1_tilde = (1/2) sum sN . TriSq (in 2^(4 E_vol) units)
            ms.M1X = add(ms.M1X, mul(ms.Half, mul(sN_mom.X, sqX)));
            ms.M1Y = add(ms.M1Y, mul(ms.Half, mul(sN_mom.Y, sqY)));
            ms.M1Z = add(ms.M1Z, mul(ms.Half, mul(sN_mom.Z, sqZ)));

            // Normalized M1Acc (in 2^(3 E_vol) units, O(1) independent of E_vol)
            resolve_uncut_vids(it, v, out int va, out int vb, out int vc);
            int mesh = it.Mesh;
            IV3[] m1xAcc = ms.M1Acc[0][mesh], m1yAcc = ms.M1Acc[1][mesh], m1zAcc = ms.M1Acc[2][mesh];
            m1xAcc[va] = m1xAcc[va] + sN_mom * m1x0; m1xAcc[vb] = m1xAcc[vb] + sN_mom * m1x1; m1xAcc[vc] = m1xAcc[vc] + sN_mom * m1x2;
            m1yAcc[va] = m1yAcc[va] + sN_mom * m1y0; m1yAcc[vb] = m1yAcc[vb] + sN_mom * m1y1; m1yAcc[vc] = m1yAcc[vc] + sN_mom * m1y2;
            m1zAcc[va] = m1zAcc[va] + sN_mom * m1z0; m1zAcc[vb] = m1zAcc[vb] + sN_mom * m1z1; m1zAcc[vc] = m1zAcc[vc] + sN_mom * m1z2;

            if (!needM2)
                return;

            // Shifted second moment diagonal: M2_aa = (1/3) sum sN_a * TriCube(u_a) (in 2^(5 E_vol) units)
            ms.M2XX = add(ms.M2XX, mul(ms.Third, mul(sN_mom.X, cbX)));
            ms.M2YY = add(ms.M2YY, mul(ms.Third, mul(sN_mom.Y, cbY)));
            ms.M2ZZ = add(ms.M2ZZ, mul(ms.Third, mul(sN_mom.Z, cbZ)));

            // Off-diagonal symmetric divergence formula reusing diagonal basis weights:
            // TriInt3(u_a, u_a, u_b) = sum_k u_{k,b} * m2aa_k
            ExactInterval xxy = add(add(mul(u0.Y, m2xx0), mul(u1.Y, m2xx1)), mul(u2.Y, m2xx2));
            ExactInterval yyx = add(add(mul(u0.X, m2yy0), mul(u1.X, m2yy1)), mul(u2.X, m2yy2));
            ms.M2XY = add(ms.M2XY, mul(ms.Quarter, add(mul(sN_mom.X, xxy), mul(sN_mom.Y, yyx))));

            ExactInterval xxz = add(add(mul(u0.Z, m2xx0), mul(u1.Z, m2xx1)), mul(u2.Z, m2xx2));
            ExactInterval zzx = add(add(mul(u0.X, m2zz0), mul(u1.X, m2zz1)), mul(u2.X, m2zz2));
            ms.M2XZ = add(ms.M2XZ, mul(ms.Quarter, add(mul(sN_mom.X, xxz), mul(sN_mom.Z, zzx))));

            ExactInterval yyz = add(add(mul(u0.Z, m2yy0), mul(u1.Z, m2yy1)), mul(u2.Z, m2yy2));
            ExactInterval zzy = add(add(mul(u0.Y, m2zz0), mul(u1.Y, m2zz1)), mul(u2.Y, m2zz2));
            ms.M2YZ = add(ms.M2YZ, mul(ms.Quarter, add(mul(sN_mom.Y, yyz), mul(sN_mom.Z, zzy))));

            cross_basis(u0.X, u1.X, u2.X, u0.Y, u1.Y, u2.Y, ms, out ExactInterval m2xy0, out ExactInterval m2xy1, out ExactInterval m2xy2);
            cross_basis(u0.X, u1.X, u2.X, u0.Z, u1.Z, u2.Z, ms, out ExactInterval m2xz0, out ExactInterval m2xz1, out ExactInterval m2xz2);
            cross_basis(u0.Y, u1.Y, u2.Y, u0.Z, u1.Z, u2.Z, ms, out ExactInterval m2yz0, out ExactInterval m2yz1, out ExactInterval m2yz2);

            // Normalized M2Acc (in 2^(4 E_vol) units, O(1) independent of E_vol)
            IV3[] aXX = ms.M2Acc[0][mesh], aYY = ms.M2Acc[1][mesh], aZZ = ms.M2Acc[2][mesh];
            IV3[] aXY = ms.M2Acc[3][mesh], aXZ = ms.M2Acc[4][mesh], aYZ = ms.M2Acc[5][mesh];
            aXX[va] = aXX[va] + sN_mom * m2xx0; aXX[vb] = aXX[vb] + sN_mom * m2xx1; aXX[vc] = aXX[vc] + sN_mom * m2xx2;
            aYY[va] = aYY[va] + sN_mom * m2yy0; aYY[vb] = aYY[vb] + sN_mom * m2yy1; aYY[vc] = aYY[vc] + sN_mom * m2yy2;
            aZZ[va] = aZZ[va] + sN_mom * m2zz0; aZZ[vb] = aZZ[vb] + sN_mom * m2zz1; aZZ[vc] = aZZ[vc] + sN_mom * m2zz2;
            aXY[va] = aXY[va] + sN_mom * m2xy0; aXY[vb] = aXY[vb] + sN_mom * m2xy1; aXY[vc] = aXY[vc] + sN_mom * m2xy2;
            aXZ[va] = aXZ[va] + sN_mom * m2xz0; aXZ[vb] = aXZ[vb] + sN_mom * m2xz1; aXZ[vc] = aXZ[vc] + sN_mom * m2xz2;
            aYZ[va] = aYZ[va] + sN_mom * m2yz0; aYZ[vb] = aYZ[vb] + sN_mom * m2yz1; aYZ[vc] = aYZ[vc] + sN_mom * m2yz2;
        }

        [MethodImpl(JitHints.Optimize)]
        void accumulate_moments_cut(
            MomentState ms, Tri T, ExactMeshArrangement.OutputTriangle ot, Local l, ExactInterval s,
            IV3 u0, bool fastVol, int volOriginId, int E_vol, int S_grid)
        {
            IV3 u1 = fastVol ? diff(ot.B, volOriginId, E_vol) : moment_point_exact(ot.B, S_grid);
            IV3 u2 = fastVol ? diff(ot.C, volOriginId, E_vol) : moment_point_exact(ot.C, S_grid);

            IV3 sN_mom = scale(l.N * s, 2 * (T.E - E_vol));

            bool needM2 = ms.NeedM2;
            axis_basis(u0.X, u1.X, u2.X, needM2, ms, out ExactInterval sqX, out ExactInterval m1x0, out ExactInterval m1x1, out ExactInterval m1x2, out ExactInterval cbX, out ExactInterval m2xx0, out ExactInterval m2xx1, out ExactInterval m2xx2);
            axis_basis(u0.Y, u1.Y, u2.Y, needM2, ms, out ExactInterval sqY, out ExactInterval m1y0, out ExactInterval m1y1, out ExactInterval m1y2, out ExactInterval cbY, out ExactInterval m2yy0, out ExactInterval m2yy1, out ExactInterval m2yy2);
            axis_basis(u0.Z, u1.Z, u2.Z, needM2, ms, out ExactInterval sqZ, out ExactInterval m1z0, out ExactInterval m1z1, out ExactInterval m1z2, out ExactInterval cbZ, out ExactInterval m2zz0, out ExactInterval m2zz1, out ExactInterval m2zz2);

            ms.M1X = add(ms.M1X, mul(ms.Half, mul(sN_mom.X, sqX)));
            ms.M1Y = add(ms.M1Y, mul(ms.Half, mul(sN_mom.Y, sqY)));
            ms.M1Z = add(ms.M1Z, mul(ms.Half, mul(sN_mom.Z, sqZ)));

            // Barycentric coordinates a_{k, j} = lambda_k^T(q_j) of piece vertices q0, q1, q2 in source triangle T
            IV3 q0 = diff(ot.A, T.C0, T.E), q1 = diff(ot.B, T.C0, T.E), q2 = diff(ot.C, T.C0, T.E);
            int mesh = T.Mesh;
            IV3[] m1xAcc = ms.M1Acc[0][mesh], m1yAcc = ms.M1Acc[1][mesh], m1zAcc = ms.M1Acc[2][mesh];

            ExactInterval m2xy0 = default(ExactInterval), m2xy1 = default(ExactInterval), m2xy2 = default(ExactInterval);
            ExactInterval m2xz0 = default(ExactInterval), m2xz1 = default(ExactInterval), m2xz2 = default(ExactInterval);
            ExactInterval m2yz0 = default(ExactInterval), m2yz1 = default(ExactInterval), m2yz2 = default(ExactInterval);
            if (needM2) {
                ms.M2XX = add(ms.M2XX, mul(ms.Third, mul(sN_mom.X, cbX)));
                ms.M2YY = add(ms.M2YY, mul(ms.Third, mul(sN_mom.Y, cbY)));
                ms.M2ZZ = add(ms.M2ZZ, mul(ms.Third, mul(sN_mom.Z, cbZ)));

                ExactInterval xxy = add(add(mul(u0.Y, m2xx0), mul(u1.Y, m2xx1)), mul(u2.Y, m2xx2));
                ExactInterval yyx = add(add(mul(u0.X, m2yy0), mul(u1.X, m2yy1)), mul(u2.X, m2yy2));
                ms.M2XY = add(ms.M2XY, mul(ms.Quarter, add(mul(sN_mom.X, xxy), mul(sN_mom.Y, yyx))));

                ExactInterval xxz = add(add(mul(u0.Z, m2xx0), mul(u1.Z, m2xx1)), mul(u2.Z, m2xx2));
                ExactInterval zzx = add(add(mul(u0.X, m2zz0), mul(u1.X, m2zz1)), mul(u2.X, m2zz2));
                ms.M2XZ = add(ms.M2XZ, mul(ms.Quarter, add(mul(sN_mom.X, xxz), mul(sN_mom.Z, zzx))));

                ExactInterval yyz = add(add(mul(u0.Z, m2yy0), mul(u1.Z, m2yy1)), mul(u2.Z, m2yy2));
                ExactInterval zzy = add(add(mul(u0.Y, m2zz0), mul(u1.Y, m2zz1)), mul(u2.Y, m2zz2));
                ms.M2YZ = add(ms.M2YZ, mul(ms.Quarter, add(mul(sN_mom.Y, yyz), mul(sN_mom.Z, zzy))));

                cross_basis(u0.X, u1.X, u2.X, u0.Y, u1.Y, u2.Y, ms, out m2xy0, out m2xy1, out m2xy2);
                cross_basis(u0.X, u1.X, u2.X, u0.Z, u1.Z, u2.Z, ms, out m2xz0, out m2xz1, out m2xz2);
                cross_basis(u0.Y, u1.Y, u2.Y, u0.Z, u1.Z, u2.Z, ms, out m2yz0, out m2yz1, out m2yz2);
            }

            for (int k = 0; k < 3; ++k) {
                int vid = T.Vid[k];
                ExactInterval a0 = lambda(T, q0, k), a1 = lambda(T, q1, k), a2 = lambda(T, q2, k);
                ExactInterval wx = add(add(mul(a0, m1x0), mul(a1, m1x1)), mul(a2, m1x2));
                ExactInterval wy = add(add(mul(a0, m1y0), mul(a1, m1y1)), mul(a2, m1y2));
                ExactInterval wz = add(add(mul(a0, m1z0), mul(a1, m1z1)), mul(a2, m1z2));
                m1xAcc[vid] = m1xAcc[vid] + sN_mom * wx;
                m1yAcc[vid] = m1yAcc[vid] + sN_mom * wy;
                m1zAcc[vid] = m1zAcc[vid] + sN_mom * wz;

                if (needM2) {
                    ExactInterval wxx = add(add(mul(a0, m2xx0), mul(a1, m2xx1)), mul(a2, m2xx2));
                    ExactInterval wyy = add(add(mul(a0, m2yy0), mul(a1, m2yy1)), mul(a2, m2yy2));
                    ExactInterval wzz = add(add(mul(a0, m2zz0), mul(a1, m2zz1)), mul(a2, m2zz2));
                    ExactInterval wxy = add(add(mul(a0, m2xy0), mul(a1, m2xy1)), mul(a2, m2xy2));
                    ExactInterval wxz = add(add(mul(a0, m2xz0), mul(a1, m2xz1)), mul(a2, m2xz2));
                    ExactInterval wyz = add(add(mul(a0, m2yz0), mul(a1, m2yz1)), mul(a2, m2yz2));
                    ms.M2Acc[0][mesh][vid] = ms.M2Acc[0][mesh][vid] + sN_mom * wxx;
                    ms.M2Acc[1][mesh][vid] = ms.M2Acc[1][mesh][vid] + sN_mom * wyy;
                    ms.M2Acc[2][mesh][vid] = ms.M2Acc[2][mesh][vid] + sN_mom * wzz;
                    ms.M2Acc[3][mesh][vid] = ms.M2Acc[3][mesh][vid] + sN_mom * wxy;
                    ms.M2Acc[4][mesh][vid] = ms.M2Acc[4][mesh][vid] + sN_mom * wxz;
                    ms.M2Acc[5][mesh][vid] = ms.M2Acc[5][mesh][vid] + sN_mom * wyz;
                }
            }
        }

        static Symmetric3 sym_mid(
            ExactInterval xx, ExactInterval yy, ExactInterval zz,
            ExactInterval xy, ExactInterval xz, ExactInterval yz,
            int shift, out Symmetric3 bound)
        {
            double bxx, byy, bzz, bxy, bxz, byz;
            var s = new Symmetric3(
                scaled(xx, shift, out bxx),
                scaled(yy, shift, out byy),
                scaled(zz, shift, out bzz),
                scaled(xy, shift, out bxy),
                scaled(xz, shift, out bxz),
                scaled(yz, shift, out byz));
            bound = new Symmetric3(bxx, byy, bzz, bxy, bxz, byz);
            return s;
        }

        [MethodImpl(JitHints.Optimize)]
        bool finalize_moments(
            MomentState ms, IV3[][] vAcc, ExactInterval vol,
            bool fastVol, bool hasOrigin, Vector3d volOrigin, int E_vol, int nm)
        {
            bool finite = true;
            IV3 originI;
            if (fastVol) {
                MomentOrigin = hasOrigin ? volOrigin : Vector3d.Zero;
                originI = new IV3(ExactInterval.Of(MomentOrigin.x), ExactInterval.Of(MomentOrigin.y), ExactInterval.Of(MomentOrigin.z));
            } else {
                originI = new IV3(
                    enclose(arr.Center[0], BigInteger.One, e),
                    enclose(arr.Center[1], BigInteger.One, e),
                    enclose(arr.Center[2], BigInteger.One, e));
                MomentOrigin = originI.Mid(0, out Vector3d ob);
                finite &= !double.IsInfinity(ob.MaxAbs);
            }

            IV3 m1Scaled = new IV3(ms.M1X, ms.M1Y, ms.M1Z);
            ShiftedFirstMoment = m1Scaled.Mid(4 * E_vol, out ShiftedFirstMomentBound);
            finite &= !double.IsInfinity(ShiftedFirstMomentBound.MaxAbs);

            // World first moment: M1 = M1_tilde + V * O
            ExactInterval volWorld = scale(vol, 3 * E_vol);
            IV3 m1TildeWorld = scale(m1Scaled, 4 * E_vol);
            IV3 m1World = m1TildeWorld + originI * volWorld;
            FirstMoment = m1World.Mid(0, out FirstMomentBound);
            finite &= !double.IsInfinity(FirstMomentBound.MaxAbs);

            // Cache O(1) normalized accumulators so CenterOfMassGradient / CentralSecondMomentGradient /
            // InertiaTensorGradient stay bit-identical under 2^k scaling as long as the normalized volume accumulator vAcc stays a normal double
            // (down to about 2^-511; below that it goes subnormal, as the volume gradient already does).
            var vAccNorm = new IV3[nm][];
            for (int m = 0; m < nm; ++m) {
                int nv = vAcc[m].Length;
                vAccNorm[m] = new IV3[nv];
                for (int v = 0; v < nv; ++v)
                    vAccNorm[m][v] = scale(vAcc[m][v], -2 * E_vol);
            }
            cachedVAccNorm = vAccNorm;
            cachedM1AccNorm = ms.M1Acc;
            cachedM2AccNorm = ms.M2Acc;

            // CenterOfMass = O + (M1_scaled / vol) * 2^E_vol (UTM-cancellation-free, 2^k bit-identical).
            // When vol straddles 0 without being exact [0, 0] (e.g., a 3e-16 sliver), leave CoM/M2cm/I at 0
            // with PositiveInfinity bounds and keep Compute() succeeding with Volume/VolumeBound unchanged.
            bool emptyVol = zero(vol);
            bool straddlesZero = !emptyVol && vol.Lo <= 0 && vol.Hi >= 0;
            cachedVolNorm = vol;
            cachedEVol = E_vol;
            cachedEmptyVol = emptyVol;
            cachedVolStraddlesZero = straddlesZero;
            if (emptyVol) {
                cachedCTildeNorm = default(IV3);
                CenterOfMass = Vector3d.Zero;
                CenterOfMassBound = Vector3d.Zero;
            } else if (straddlesZero) {
                cachedCTildeNorm = default(IV3);
                CenterOfMass = Vector3d.Zero;
                CenterOfMassBound = InfVec;
            } else {
                IV3 cTildeNorm = m1Scaled / vol;
                cachedCTildeNorm = cTildeNorm;
                IV3 comI = originI + scale(cTildeNorm, E_vol);
                CenterOfMass = comI.Mid(0, out CenterOfMassBound);
                finite &= !double.IsInfinity(CenterOfMassBound.MaxAbs);
            }

            // First-moment vertex gradients (shifted and world; ms.M1Acc is in 2^(3 E_vol) units)
            ShiftedFirstMomentGradient = new Vector3d[3][][];
            ShiftedFirstMomentGradientBound = new Vector3d[3][][];
            FirstMomentGradient = new Vector3d[3][][];
            FirstMomentGradientBound = new Vector3d[3][][];
            ExactInterval[] origAxis = { originI.X, originI.Y, originI.Z };
            for (int a = 0; a < 3; ++a) {
                ShiftedFirstMomentGradient[a] = new Vector3d[nm][];
                ShiftedFirstMomentGradientBound[a] = new Vector3d[nm][];
                FirstMomentGradient[a] = new Vector3d[nm][];
                FirstMomentGradientBound[a] = new Vector3d[nm][];
                for (int m = 0; m < nm; ++m) {
                    int nv = vAcc[m].Length;
                    ShiftedFirstMomentGradient[a][m] = new Vector3d[nv];
                    ShiftedFirstMomentGradientBound[a][m] = new Vector3d[nv];
                    FirstMomentGradient[a][m] = new Vector3d[nv];
                    FirstMomentGradientBound[a][m] = new Vector3d[nv];
                    IV3[] sm = ms.M1Acc[a][m];
                    IV3[] vm = vAcc[m];
                    for (int v = 0; v < nv; ++v) {
                        ShiftedFirstMomentGradient[a][m][v] = sm[v].Mid(3 * E_vol, out ShiftedFirstMomentGradientBound[a][m][v]);
                        finite &= !double.IsInfinity(ShiftedFirstMomentGradientBound[a][m][v].MaxAbs);
                        IV3 worldG = scale(sm[v], 3 * E_vol) + vm[v] * origAxis[a];
                        FirstMomentGradient[a][m][v] = worldG.Mid(0, out FirstMomentGradientBound[a][m][v]);
                        finite &= !double.IsInfinity(FirstMomentGradientBound[a][m][v].MaxAbs);
                    }
                }
            }

            if (ms.NeedM2) {
                ShiftedSecondMoment = sym_mid(ms.M2XX, ms.M2YY, ms.M2ZZ, ms.M2XY, ms.M2XZ, ms.M2YZ, 5 * E_vol, out ShiftedSecondMomentBound);
                finite &= !double.IsInfinity(ShiftedSecondMomentBound.MaxAbs);

                // World M2 = M2_tilde + M1_tilde O^T + O M1_tilde^T + V O O^T
                ExactInterval m2wXX = add(add(scale(ms.M2XX, 5 * E_vol), mul(ExactInterval.Of(2), mul(m1TildeWorld.X, originI.X))), mul(volWorld, mul(originI.X, originI.X)));
                ExactInterval m2wYY = add(add(scale(ms.M2YY, 5 * E_vol), mul(ExactInterval.Of(2), mul(m1TildeWorld.Y, originI.Y))), mul(volWorld, mul(originI.Y, originI.Y)));
                ExactInterval m2wZZ = add(add(scale(ms.M2ZZ, 5 * E_vol), mul(ExactInterval.Of(2), mul(m1TildeWorld.Z, originI.Z))), mul(volWorld, mul(originI.Z, originI.Z)));
                ExactInterval m2wXY = add(add(scale(ms.M2XY, 5 * E_vol), add(mul(m1TildeWorld.X, originI.Y), mul(m1TildeWorld.Y, originI.X))), mul(volWorld, mul(originI.X, originI.Y)));
                ExactInterval m2wXZ = add(add(scale(ms.M2XZ, 5 * E_vol), add(mul(m1TildeWorld.X, originI.Z), mul(m1TildeWorld.Z, originI.X))), mul(volWorld, mul(originI.X, originI.Z)));
                ExactInterval m2wYZ = add(add(scale(ms.M2YZ, 5 * E_vol), add(mul(m1TildeWorld.Y, originI.Z), mul(m1TildeWorld.Z, originI.Y))), mul(volWorld, mul(originI.Y, originI.Z)));
                SecondMoment = sym_mid(m2wXX, m2wYY, m2wZZ, m2wXY, m2wXZ, m2wYZ, 0, out SecondMomentBound);
                finite &= !double.IsInfinity(SecondMomentBound.MaxAbs);

                // Central M2_cm = (M2_scaled - M1_scaled M1_scaled^T / vol) * 2^(5 E_vol) (UTM-cancellation-free!)
                if (emptyVol) {
                    CentralSecondMoment = CentralSecondMomentBound = Symmetric3.Zero;
                    InertiaTensor = InertiaTensorBound = Symmetric3.Zero;
                } else if (straddlesZero) {
                    CentralSecondMoment = Symmetric3.Zero;
                    CentralSecondMomentBound = InfSym;
                    InertiaTensor = Symmetric3.Zero;
                    InertiaTensorBound = InfSym;
                } else {
                    ExactInterval cmXX = sub(ms.M2XX, div(mul(ms.M1X, ms.M1X), vol));
                    ExactInterval cmYY = sub(ms.M2YY, div(mul(ms.M1Y, ms.M1Y), vol));
                    ExactInterval cmZZ = sub(ms.M2ZZ, div(mul(ms.M1Z, ms.M1Z), vol));
                    ExactInterval cmXY = sub(ms.M2XY, div(mul(ms.M1X, ms.M1Y), vol));
                    ExactInterval cmXZ = sub(ms.M2XZ, div(mul(ms.M1X, ms.M1Z), vol));
                    ExactInterval cmYZ = sub(ms.M2YZ, div(mul(ms.M1Y, ms.M1Z), vol));
                    CentralSecondMoment = sym_mid(cmXX, cmYY, cmZZ, cmXY, cmXZ, cmYZ, 5 * E_vol, out CentralSecondMomentBound);
                    finite &= !double.IsInfinity(CentralSecondMomentBound.MaxAbs);

                    // Unit-density InertiaTensor about CoM: I_xx = cmYY + cmZZ, I_xy = -cmXY, ...
                    InertiaTensor = sym_mid(add(cmYY, cmZZ), add(cmXX, cmZZ), add(cmXX, cmYY), -cmXY, -cmXZ, -cmYZ, 5 * E_vol, out InertiaTensorBound);
                    finite &= !double.IsInfinity(InertiaTensorBound.MaxAbs);
                }

                // Second-moment vertex gradients (shifted and world; ms.M2Acc is in 2^(4 E_vol) units)
                ShiftedSecondMomentGradient = new Vector3d[6][][];
                ShiftedSecondMomentGradientBound = new Vector3d[6][][];
                SecondMomentGradient = new Vector3d[6][][];
                SecondMomentGradientBound = new Vector3d[6][][];
                for (int c = 0; c < 6; ++c) {
                    int a = CompA[c], b = CompB[c];
                    ExactInterval oa = origAxis[a], ob = origAxis[b], oab = mul(oa, ob);
                    ShiftedSecondMomentGradient[c] = new Vector3d[nm][];
                    ShiftedSecondMomentGradientBound[c] = new Vector3d[nm][];
                    SecondMomentGradient[c] = new Vector3d[nm][];
                    SecondMomentGradientBound[c] = new Vector3d[nm][];
                    for (int m = 0; m < nm; ++m) {
                        int nv = vAcc[m].Length;
                        ShiftedSecondMomentGradient[c][m] = new Vector3d[nv];
                        ShiftedSecondMomentGradientBound[c][m] = new Vector3d[nv];
                        SecondMomentGradient[c][m] = new Vector3d[nv];
                        SecondMomentGradientBound[c][m] = new Vector3d[nv];
                        IV3[] s2 = ms.M2Acc[c][m];
                        IV3[] s1a = ms.M1Acc[a][m], s1b = ms.M1Acc[b][m];
                        IV3[] vm = vAcc[m];
                        for (int v = 0; v < nv; ++v) {
                            ShiftedSecondMomentGradient[c][m][v] = s2[v].Mid(4 * E_vol, out ShiftedSecondMomentGradientBound[c][m][v]);
                            finite &= !double.IsInfinity(ShiftedSecondMomentGradientBound[c][m][v].MaxAbs);
                            IV3 worldG = scale(s2[v], 4 * E_vol)
                                + scale(s1b[v], 3 * E_vol) * oa
                                + scale(s1a[v], 3 * E_vol) * ob
                                + vm[v] * oab;
                            SecondMomentGradient[c][m][v] = worldG.Mid(0, out SecondMomentGradientBound[c][m][v]);
                            finite &= !double.IsInfinity(SecondMomentGradientBound[c][m][v].MaxAbs);
                        }
                    }
                }
            }

            if (ComputeWeightedIntegral) {
                // w(x) = c0 + c1 . x = c0_tilde + c1 . (x - O), where c0_tilde = c0 + c1 . O (UTM-cancellation-free)
                ExactInterval c0I = ExactInterval.Of(WeightConstant);
                IV3 c1I = new IV3(ExactInterval.Of(WeightLinear.x), ExactInterval.Of(WeightLinear.y), ExactInterval.Of(WeightLinear.z));
                ExactInterval c0Tilde = add(c0I, c1I.Dot(originI));
                ExactInterval wVal = add(mul(c0Tilde, volWorld), c1I.Dot(m1TildeWorld));
                WeightedIntegral = scaled(wVal, 0, out WeightedIntegralBound);
                finite &= !double.IsInfinity(WeightedIntegralBound);

                WeightedGradient = new Vector3d[nm][];
                WeightedGradientBound = new Vector3d[nm][];
                for (int m = 0; m < nm; ++m) {
                    int nv = vAcc[m].Length;
                    WeightedGradient[m] = new Vector3d[nv];
                    WeightedGradientBound[m] = new Vector3d[nv];
                    IV3[] vm = vAcc[m];
                    IV3[] m1x = ms.M1Acc[0][m], m1y = ms.M1Acc[1][m], m1z = ms.M1Acc[2][m];
                    for (int v = 0; v < nv; ++v) {
                        IV3 wg = vm[v] * c0Tilde
                            + scale(m1x[v], 3 * E_vol) * c1I.X
                            + scale(m1y[v], 3 * E_vol) * c1I.Y
                            + scale(m1z[v], 3 * E_vol) * c1I.Z;
                        WeightedGradient[m][v] = wg.Mid(0, out WeightedGradientBound[m][v]);
                        finite &= !double.IsInfinity(WeightedGradientBound[m][v].MaxAbs);
                    }
                }
            }

            return finite;
        }
    }
}
