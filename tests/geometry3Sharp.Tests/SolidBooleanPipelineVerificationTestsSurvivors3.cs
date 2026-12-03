using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Third part of the value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-5 in SolidBooleanPipeline: the sound enclosures of
    /// volume and area of the exact surface (ComputeExactQuantities, the fast path and the exact fallback, pinned bit for bit: both are deterministic
    /// and scale exactly), ComponentShiftedVolume, and more records of RoundingVolumeThinChangeOf. Procedural inputs only; the name contains
    /// "SolidBooleanPipelineVerificationTests" so that the test-case-filter of the solid-pipeline shards selects it.
    /// </summary>
    public class SolidBooleanPipelineVerificationTestsSurvivors3
    {
        const ExactMeshBoolean.Operations U = ExactMeshBoolean.Operations.Union, D = ExactMeshBoolean.Operations.Difference, I = ExactMeshBoolean.Operations.Intersection;

        static DMesh3 Box(Vector3d lo, Vector3d hi) => RoundingThinVolumeTests.Box(lo, hi);
        static DMesh3 Cube(double size) => Box(Vector3d.Zero, new Vector3d(size, size, size));
        static string R(double x) => x.ToString("R", CultureInfo.InvariantCulture);

        // a box turned about the vertical axis through its centre: its vertices are not on the grid of the arrangement
        static DMesh3 Tilt(DMesh3 m, double a)
        {
            var c = Vector3d.Zero;
            foreach (int v in m.VertexIndices()) c += m.GetVertex(v);
            c /= m.VertexCount;
            double ca = Math.Cos(a), sa = Math.Sin(a);
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v) - c;
                m.SetVertex(v, new Vector3d(p.x * ca - p.y * sa, p.x * sa + p.y * ca, p.z) + c);
            }
            return m;
        }

        static Vector3d P(double x, double y, double z) => new Vector3d(x, y, z);

        // the two inputs and the operation of a named case
        static void Case(string name, out DMesh3 a, out DMesh3 b, out ExactMeshBoolean.Operations op)
        {
            switch (name) {
                case "unionBoxes": case "diffBoxes": case "interBoxes":
                    a = Box(P(0.1, 0.2, 0.3), P(2.3, 2.1, 2.7)); b = Box(P(1.2, 1.1, 1.3), P(3.7, 3.3, 3.9));
                    op = name == "unionBoxes" ? U : name == "diffBoxes" ? D : I; return;
                case "farUnion":
                    a = Box(P(1e6 + 0.1, 2e6 + 0.2, 3e6 + 0.3), P(1e6 + 2.3, 2e6 + 2.1, 3e6 + 2.7)); b = Box(P(1e6 + 1.2, 2e6 + 1.1, 3e6 + 1.3), P(1e6 + 3.7, 2e6 + 3.3, 3e6 + 3.9)); op = U; return;
                case "tiltUnion": case "tiltDiff":
                    a = Tilt(Box(P(0, 0, 0), P(2, 2, 2)), 0.3); b = Tilt(Box(P(1, 1, 1), P(3, 3, 3)), 0.7); op = name == "tiltUnion" ? U : D; return;
                case "tiltFar":
                    a = Tilt(Box(P(1e7, 1e7, 1e7), P(1e7 + 2, 1e7 + 2, 1e7 + 2)), 0.3); b = Tilt(Box(P(1e7 + 1, 1e7 + 1, 1e7 + 1), P(1e7 + 3, 1e7 + 3, 1e7 + 3)), 0.7); op = U; return;
                case "thin":
                    a = Box(P(0, 0, 0), P(1000, 1000, 1e-9)); b = Box(P(0.5, 0.5, -1), P(300, 300, 1)); op = D; return;
                case "tiny":
                    a = Box(P(0, 0, 0), P(1e-200, 1e-200, 1e-200)); b = Box(P(0.5e-200, 0.5e-200, 0.5e-200), P(3e-200, 3e-200, 3e-200)); op = U; return;
                case "huge":
                    a = Box(P(0, 0, 0), P(1e150, 1e150, 1e150)); b = Box(P(0.5e150, 0.5e150, 0.5e150), P(3e150, 3e150, 3e150)); op = U; return;
                case "slab":
                    a = Box(P(0.1, 0.2, 0.3), P(2.3, 2.1, 2.7)); b = Box(P(-1, -1, 0.3 + 1e-12), P(5, 5, 3)); op = D; return;
                case "slabFar":
                    a = Box(P(1e6 + 0.1, 0.2, 0.3), P(1e6 + 2.3, 2.1, 2.7)); b = Box(P(1e6 - 1, -1, 0.3 + 1e-12), P(1e6 + 5, 5, 3)); op = D; return;
                case "twoFar": case "twoFarDiff":
                    a = Box(P(0.1, 0.2, 0.3), P(1.3, 1.1, 1.7)); b = Box(P(1e5 + 0.1, 1e5 + 0.2, 1e5 + 0.3), P(1e5 + 2.3, 1e5 + 2.1, 1e5 + 1.7)); op = name == "twoFar" ? U : D; return;
                default: throw new ArgumentException(name);
            }
        }

        // ---- the exact reference: boxes with double coordinates, in integers (a double is an integer multiple of 2^-1074; scaled by 2^Sh) ----

        const int Sh = 1100;

        static BigInteger Scaled(double d)
        {
            long bits = BitConverter.DoubleToInt64Bits(d);
            int e = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (e == 0) e = 1; else m |= 1L << 52;
            int sh = e - 1075 + Sh;
            Assert.True(sh >= 0 && e < 0x7FF);
            BigInteger r = new BigInteger(m) << sh;
            return bits < 0 ? -r : r;
        }

        sealed class IBox
        {
            public BigInteger[] Lo = new BigInteger[3], Hi = new BigInteger[3];
            public IBox(DMesh3 m)
            {
                AxisAlignedBox3d b = m.GetBounds();
                for (int k = 0; k < 3; ++k) { Lo[k] = Scaled(b.Min[k]); Hi[k] = Scaled(b.Max[k]); }
            }
            public BigInteger Len(int k) => Hi[k] - Lo[k];
            public BigInteger Volume => Len(0) * Len(1) * Len(2);
            public BigInteger Surface => 2 * (Len(0) * Len(1) + Len(0) * Len(2) + Len(1) * Len(2));
        }

        static BigInteger Ov(IBox a, IBox b, int k)
        {
            BigInteger lo = BigInteger.Max(a.Lo[k], b.Lo[k]), hi = BigInteger.Min(a.Hi[k], b.Hi[k]);
            return hi > lo ? hi - lo : BigInteger.Zero;
        }

        // the area of the faces of a that lie strictly inside the slab of b on their axis, within b
        static BigInteger FacesIn(IBox a, IBox b)
        {
            BigInteger sum = BigInteger.Zero;
            for (int k = 0; k < 3; ++k)
                foreach (BigInteger c in new[] { a.Lo[k], a.Hi[k] })
                    if (b.Lo[k] < c && c < b.Hi[k])
                        sum += Ov(a, b, (k + 1) % 3) * Ov(a, b, (k + 2) % 3);
            return sum;
        }

        // the exact volume (scaled by 2^(3 Sh)) and area (2^(2 Sh)) of the boolean of two boxes that have no coplanar faces
        static void ExactOf(IBox a, IBox b, ExactMeshBoolean.Operations op, out BigInteger volume, out BigInteger area)
        {
            BigInteger vi = Ov(a, b, 0) * Ov(a, b, 1) * Ov(a, b, 2), x = FacesIn(a, b), y = FacesIn(b, a);
            if (op == U) { volume = a.Volume + b.Volume - vi; area = a.Surface + b.Surface - x - y; }
            else if (op == D) { volume = a.Volume - vi; area = a.Surface - x + y; }
            else { volume = vi; area = x + y; }
        }

        // lo <= exact <= hi, with exact scaled by 2^(power Sh)
        static bool Holds(double lo, double hi, BigInteger exact, int power)
        {
            if (!double.IsInfinity(lo) && (Scaled(lo) << (Sh * (power - 1))) > exact) return false;
            if (!double.IsInfinity(hi) && (Scaled(hi) << (Sh * (power - 1))) < exact) return false;
            return true;
        }

        static readonly string[] BoxCases = { "unionBoxes", "diffBoxes", "interBoxes", "farUnion", "thin", "tiny", "huge", "slab", "slabFar", "twoFar", "twoFarDiff" };
        static readonly string[] AllCases = BoxCases.Concat(new[] { "tiltUnion", "tiltDiff", "tiltFar" }).ToArray();

        static double[] Quantities(ExactMeshBoolean eb, bool exactFallback)
        {
            double v0, v1, a0, a1;
            Assert.True(SolidBooleanPipeline.ComputeExactQuantities(eb, out v0, out v1, out a0, out a1, exactFallback));
            return new[] { v0, v1, a0, a1 };
        }

        static ExactMeshBoolean Run(string name, out DMesh3 a, out DMesh3 b, out ExactMeshBoolean.Operations op)
        {
            Case(name, out a, out b, out op);
            var eb = new ExactMeshBoolean(a, b, op) { RecordCertificate = true };
            Assert.True(eb.Compute(), name + ": " + eb.Error);
            return eb;
        }

        [Fact]
        public void ComputeExactQuantities_BothPathsEncloseTheExactValue_WithNoSlack_OfBoxesWithDoubleCoordinates()
        {
            foreach (string name in BoxCases) {
                DMesh3 a, b;
                ExactMeshBoolean.Operations op;
                ExactMeshBoolean eb = Run(name, out a, out b, out op);
                BigInteger v, area;
                ExactOf(new IBox(a), new IBox(b), op, out v, out area);
                foreach (bool fallback in new[] { false, true }) {
                    double[] q = Quantities(eb, fallback);
                    string at = name + (fallback ? " exact fallback" : " fast path") + " V [" + R(q[0]) + ", " + R(q[1]) + "] A [" + R(q[2]) + ", " + R(q[3]) + "]";
                    Assert.True(Holds(q[0], q[1], v, 3), at + ": the volume is not enclosed");
                    Assert.True(Holds(q[2], q[3], area, 2), at + ": the area is not enclosed");
                }
            }
        }

        [Fact]
        public void ComputeExactQuantities_TheEnclosuresAreTight_TheFastPathWithinItsAcceptedWidth_TheFallbackWithinOneHundredthOfThat()
        {
            // the fast path is accepted only up to a relative width of 1e-11 (the bound of the code itself); the exact fallback encloses every vertex to a
            // relative 2^-53 and sums the triangles, so a relative width of 1e-13 (about 900 ulps) is far above what it needs (the cases here: 1.5e-14 at most)
            foreach (string name in AllCases.Where(n => n != "tiny")) {
                DMesh3 a, b;
                ExactMeshBoolean.Operations op;
                ExactMeshBoolean eb = Run(name, out a, out b, out op);
                double[] fast = Quantities(eb, false), exact = Quantities(eb, true);
                for (int k = 0; k < 4; k += 2) {
                    if (double.IsInfinity(fast[k + 1]) || double.IsInfinity(exact[k + 1])) continue;
                    double mag = Math.Max(Math.Abs(fast[k]), Math.Abs(fast[k + 1]));
                    Assert.True(fast[k + 1] - fast[k] <= 1e-11 * mag, name + " fast " + k);
                    Assert.True(exact[k + 1] - exact[k] <= 1e-13 * mag, name + " fallback " + k + ": " + R(exact[k + 1] - exact[k]) + " of " + R(mag));
                }
            }
        }

        [Fact]
        public void ComputeExactQuantities_TheFallbackIsNoWiderThanTheFastPath_AndTheTwoOverlap()
        {
            foreach (string name in AllCases) {
                DMesh3 a, b;
                ExactMeshBoolean.Operations op;
                ExactMeshBoolean eb = Run(name, out a, out b, out op);
                double[] f = Quantities(eb, false), e = Quantities(eb, true);
                for (int k = 0; k < 4; k += 2) {
                    Assert.True(f[k] <= e[k + 1] && e[k] <= f[k + 1], name + " " + k + ": the enclosures are disjoint");
                    if (double.IsInfinity(f[k + 1]) || double.IsInfinity(e[k + 1])) continue;
                    Assert.True(e[k + 1] - e[k] <= f[k + 1] - f[k], name + " " + k + ": the fallback is wider");
                }
            }
        }

        [Theory]
        [InlineData("unionBoxes")]
        [InlineData("farUnion")]
        [InlineData("tiltFar")]
        public void ComputeExactQuantities_ATightFastPath_IsTheResultOfTheCall_NotTheFallback(string name)
        {
            // (which path answers: where the fast enclosure is tight it is returned, and it is wider than the fallback's; the far cases need the shift to be tight)
            DMesh3 a, b;
            ExactMeshBoolean.Operations op;
            ExactMeshBoolean eb = Run(name, out a, out b, out op);
            double[] f = Quantities(eb, false), e = Quantities(eb, true);
            Assert.True(f[1] - f[0] > e[1] - e[0], name + " volume");
            Assert.True(f[3] - f[2] > e[3] - e[2], name + " area");
        }

        [Fact]
        public void ComputeExactQuantities_TheFastPathShiftsToTheFirstKeptPointOfAClosedSurface_MinimalBitPin()
        {
            // The only bit pin that is left. Which point a closed surface is shifted to (the first kept one, not none and not the last) changes only the
            // rounding of a sound enclosure (the widths are 4.4e-13, 5.0e-13 and 6.3e-13 for no shift, the first and the last point: all valid, all tight), so
            // no containment or width bound can tell them apart; the shift is part of the documented fast path, and this is its fingerprint. If the arrangement or
            // the interval arithmetic is changed on purpose, take the two numbers from the new run.
            DMesh3 a, b;
            ExactMeshBoolean.Operations op;
            double[] f = Quantities(Run("unionBoxes", out a, out b, out op), false);
            Assert.Equal(22.791999999999742, f[0]);
            Assert.Equal(22.792000000000247, f[1]);
        }

        [Fact]
        public void ComputeExactQuantities_TheValuesThatTheCodeDefines_AreExact()
        {
            // a box of 1e-200: the volume (1e-600) and area (1e-400) lie below the smallest double: the enclosures are the neighbours of 0 and the smallest positive
            DMesh3 a, b;
            ExactMeshBoolean.Operations op;
            foreach (bool fallback in new[] { false, true }) {
                double[] t = Quantities(Run("tiny", out a, out b, out op), fallback);
                Assert.Equal(new[] { -double.Epsilon * 2, double.Epsilon * 2, 0.0, double.Epsilon * 2 }, t);
                // a box of 1e150: the volume (1e450) overflows: the upper end is infinite, the lower is the largest finite double or just below
                double[] h = Quantities(Run("huge", out a, out b, out op), fallback);
                Assert.True(double.IsPositiveInfinity(h[1]));
                Assert.True(h[0] >= double.MaxValue * (1 - 1e-15) && h[0] <= double.MaxValue);
            }
        }

        [Fact]
        public void ComputeExactQuantities_WithoutACertificate_OrAnOperation_IsFalseAndZero()
        {
            var eb = new ExactMeshBoolean(Cube(2), Box(P(1, 1, 1), P(3, 3, 3)), U);
            Assert.True(eb.Compute());
            double v0 = 1, v1 = 1, a0 = 1, a1 = 1;
            Assert.False(SolidBooleanPipeline.ComputeExactQuantities(eb, out v0, out v1, out a0, out a1));
            Assert.Equal(0.0, v0); Assert.Equal(0.0, v1); Assert.Equal(0.0, a0); Assert.Equal(0.0, a1);
            Assert.False(SolidBooleanPipeline.ComputeExactQuantities(null, out v0, out v1, out a0, out a1, true));
        }

        [Fact]
        public void ComputeExactQuantities_ARepeatedCall_GivesTheSameBits()
        {
            DMesh3 a, b;
            ExactMeshBoolean.Operations op;
            Case("tiltUnion", out a, out b, out op);
            var eb = new ExactMeshBoolean(a, b, op) { RecordCertificate = true };
            Assert.True(eb.Compute());
            double v0, v1, a0, a1, w0, w1, c0, c1;
            Assert.True(SolidBooleanPipeline.ComputeExactQuantities(eb, out v0, out v1, out a0, out a1, true));
            Assert.True(SolidBooleanPipeline.ComputeExactQuantities(eb, out w0, out w1, out c0, out c1, true));
            Assert.Equal(new[] { v0, v1, a0, a1 }, new[] { w0, w1, c0, c1 });
        }

        // ---- ComponentShiftedVolume ----

        [Fact]
        public void ComponentShiftedVolume_IsTheSignedVolume_OfEveryComponent_AndOfAnOpenOneAboutItsOwnFirstVertex()
        {
            Assert.Equal(8.0, SolidBooleanPipeline.ComponentShiftedVolume(Cube(2)), 12);
            DMesh3 two = Cube(1);
            new MeshEditor(two).AppendMesh(Box(P(5, 5, 5), P(7, 8, 9)));
            Assert.Equal(1.0 + 24.0, SolidBooleanPipeline.ComponentShiftedVolume(two), 12);
            DMesh3 inside = Cube(2);
            inside.ReverseOrientation();
            Assert.Equal(-8.0, SolidBooleanPipeline.ComponentShiftedVolume(inside), 12);

            // an open mesh has the volume of the cone from its first vertex over its surface: the same where the mesh is moved
            DMesh3 open = Cube(2);
            open.RemoveTriangle(open.TriangleIndices().Last(), true);
            double at0 = SolidBooleanPipeline.ComponentShiftedVolume(open);
            Assert.NotEqual(0.0, at0);
            DMesh3 moved = new DMesh3(open);
            foreach (int v in moved.VertexIndices())
                moved.SetVertex(v, moved.GetVertex(v) + P(10, 20, 30));
            Assert.Equal(at0, SolidBooleanPipeline.ComponentShiftedVolume(moved), 12);
        }

        // ---- RoundingVolumeThinChangeOf: more records ----

        static MeshRoundingRepair Records(DMesh3 mesh, double maxDisplacement, params MeshRoundingRepair.ComponentRecord[] records)
        {
            var r = new MeshRoundingRepair(mesh) { MaxDisplacement = maxDisplacement };
            r.ComponentsBefore = records.ToList();
            r.ComponentOfVertexBefore = new int[mesh.MaxVertexID];
            return r;
        }

        static MeshRoundingRepair.ComponentRecord Rec(double volume, double area) =>
            new MeshRoundingRepair.ComponentRecord { Closed = true, Volume = volume, Area = area, Diagonal = 2, Largest = 1 };

        [Fact]
        public void ThinChange_AClosedPartOfVerticesThatTheRepairDidNotKnow_IsNothing()
        {
            int parts;
            DMesh3 mesh = Cube(1);
            MeshRoundingRepair r = Records(mesh, 0.5, Rec(1, 6));
            // a closed tetrahedron appended after the records were made: its vertices are beyond the map
            int a = mesh.AppendVertex(P(7, 7, 7)), b = mesh.AppendVertex(P(8, 7, 7)), c = mesh.AppendVertex(P(7, 8, 7)), d = mesh.AppendVertex(P(7, 7, 8));
            mesh.AppendTriangle(a, c, b); mesh.AppendTriangle(a, b, d); mesh.AppendTriangle(b, c, d); mesh.AppendTriangle(a, d, c);
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(r, mesh, out parts));
            Assert.Equal(0, parts);
        }

        [Fact]
        public void ThinChange_AVertexOnTwoParts_IsSkipped_ButAVertexOnAnotherPartIsNot()
        {
            int parts;
            // one vertex of the cube is on two parts of the repair (-2): the others name the part 0, which is counted
            DMesh3 mesh = Cube(1);
            MeshRoundingRepair r = Records(mesh, 0.5, Rec(1, 6));
            foreach (int v in mesh.VertexIndices()) {
                for (int k = 0; k < r.ComponentOfVertexBefore.Length; ++k) r.ComponentOfVertexBefore[k] = 0;
                r.ComponentOfVertexBefore[v] = -2;
                Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(r, mesh, out parts));
                Assert.Equal(1, parts);
            }
            // one vertex on another part (1) of two: whichever vertex it is, the component names two parts
            MeshRoundingRepair two = Records(mesh, 0.5, Rec(1, 6), Rec(1, 6));
            foreach (int v in mesh.VertexIndices()) {
                for (int k = 0; k < two.ComponentOfVertexBefore.Length; ++k) two.ComponentOfVertexBefore[k] = 0;
                two.ComponentOfVertexBefore[v] = 1;
                Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(two, mesh, out parts));
                Assert.Equal(0, parts);
            }
        }
    }
}
