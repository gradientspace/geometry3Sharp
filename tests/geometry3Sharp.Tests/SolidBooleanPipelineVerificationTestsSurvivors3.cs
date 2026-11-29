using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

        // (the fast path: volume low, high, area low, high; then the same of the exact fallback)
        static readonly Dictionary<string, string[]> Pinned = new Dictionary<string, string[]> {
            ["unionBoxes"] = new[] { "22.791999999999742", "22.792000000000247", "55.399999999999594", "55.400000000000404", "22.791999999999828", "22.79200000000016", "55.39999999999965", "55.40000000000032" },
            ["diffBoxes"] = new[] { "8.49199999999991", "8.492000000000091", "28.039999999999793", "28.0400000000002", "8.491999999999932", "8.492000000000068", "28.039999999999832", "28.04000000000016" },
            ["interBoxes"] = new[] { "1.5399999999999885", "1.5400000000000098", "8.079999999999957", "8.080000000000037", "1.5399999999999916", "1.5400000000000067", "8.079999999999965", "8.080000000000032" },
            ["farUnion"] = new[] { "22.792000002994882", "22.792000002995387", "55.400000004469916", "55.40000000447078", "22.792000002995014", "22.792000002995255", "55.400000004470066", "55.400000004470634" },
            ["tiltUnion"] = new[] { "14.977193750264338", "14.977193750264714", "41.34678100017348", "41.34678100017415", "14.977193750264437", "14.977193750264613", "41.34678100017359", "41.34678100017403" },
            ["tiltDiff"] = new[] { "6.977193750264436", "6.977193750264609", "23.58635898581847", "23.586358985818844", "6.977193750264478", "6.977193750264566", "23.58635898581853", "23.586358985818784" },
            ["tiltFar"] = new[] { "14.97719374810333", "14.977193748103716", "41.34678099559607", "41.34678099559676", "14.977193748103428", "14.977193748103604", "41.34678099559618", "41.34678099559665" },
            ["thin"] = new[] { "0.0009102997499999944", "0.0009102997500000057", "1820599.5000051863", "1820599.500005211", "0.0009102997499999944", "0.0009102997500000057", "1820599.5000051863", "1820599.500005211" },
            ["tiny"] = new[] { "-1E-323", "1E-323", "0", "1E-323", "-1E-323", "1E-323", "0", "1E-323" },
            ["huge"] = new[] { "1.7976931348623155E+308", "Infinity", "4.1999999999999837E+301", "4.200000000000015E+301", "1.7976931348623155E+308", "Infinity", "4.1999999999999837E+301", "4.200000000000015E+301" },
            ["slab"] = new[] { "4.180371604434164E-12", "4.180371604434204E-12", "8.360000000008156", "8.360000000008245", "4.180371604434164E-12", "4.180371604434204E-12", "8.360000000008156", "8.360000000008245" },
            ["slabFar"] = new[] { "4.180371604788099E-12", "4.180371604788139E-12", "8.360000000715962", "8.36000000071605", "4.180371604788099E-12", "4.180371604788139E-12", "8.360000000715962", "8.36000000071605" },
            ["twoFar"] = new[] { "7.364000000078329", "7.364000000078367", "27.880000000196656", "27.88000000019682", "7.364000000078329", "7.364000000078367", "27.880000000196656", "27.88000000019682" },
            ["twoFarDiff"] = new[] { "1.5119999999999967", "1.5120000000000036", "8.03999999999998", "8.04000000000002", "1.5119999999999967", "1.5120000000000036", "8.03999999999998", "8.04000000000002" },
        };

        // (the pinned numbers are read back as doubles: the round-trip text of a double has 15 to 17 digits on .NET Framework, the shortest on .NET Core)
        static double[] Parse(string[] s, int from) => s.Skip(from).Take(4).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();

        [Fact]
        public void ComputeExactQuantities_FastPathAndExactFallback_GiveTheEnclosuresBitForBit()
        {
            foreach (KeyValuePair<string, string[]> kv in Pinned) {
                DMesh3 a, b;
                ExactMeshBoolean.Operations op;
                Case(kv.Key, out a, out b, out op);
                var eb = new ExactMeshBoolean(a, b, op) { RecordCertificate = true };
                Assert.True(eb.Compute(), kv.Key + ": " + eb.Error);
                double v0, v1, a0, a1;
                Assert.True(SolidBooleanPipeline.ComputeExactQuantities(eb, out v0, out v1, out a0, out a1, false));
                Assert.Equal(Parse(kv.Value, 0), new[] { v0, v1, a0, a1 });
                Assert.True(SolidBooleanPipeline.ComputeExactQuantities(eb, out v0, out v1, out a0, out a1, true));
                Assert.Equal(Parse(kv.Value, 4), new[] { v0, v1, a0, a1 });
            }
        }

        [Fact]
        public void ComputeExactQuantities_TheEnclosuresHoldTheAnalyticValues_OfTheBoxes()
        {
            // [0.1, 2.3] x [0.2, 2.1] x [0.3, 2.7] and [1.2, 3.7] x [1.1, 3.3] x [1.3, 3.9] meet in [1.2, 2.3] x [1.1, 2.1] x [1.3, 2.7]
            double va = 2.2 * 1.9 * 2.4, vb = 2.5 * 2.2 * 2.6, vi = 1.1 * 1.0 * 1.4;
            double ai = 2 * (1.1 * 1.0 + 1.1 * 1.4 + 1.0 * 1.4);
            double[][] expected = { new[] { va + vb - vi, 55.4 }, new[] { va - vi, 28.04 }, new[] { vi, ai } };
            string[] names = { "unionBoxes", "diffBoxes", "interBoxes" };
            for (int k = 0; k < 3; ++k) {
                DMesh3 a, b;
                ExactMeshBoolean.Operations op;
                Case(names[k], out a, out b, out op);
                var eb = new ExactMeshBoolean(a, b, op) { RecordCertificate = true };
                Assert.True(eb.Compute());
                double v0, v1, a0, a1;
                Assert.True(SolidBooleanPipeline.ComputeExactQuantities(eb, out v0, out v1, out a0, out a1));
                Assert.True(v0 <= expected[k][0] + 1e-12 && expected[k][0] - 1e-12 <= v1, names[k] + " volume [" + R(v0) + ", " + R(v1) + "] against " + R(expected[k][0]));
                Assert.True(a0 <= expected[k][1] + 1e-12 && expected[k][1] - 1e-12 <= a1, names[k] + " area [" + R(a0) + ", " + R(a1) + "] against " + R(expected[k][1]));
                Assert.True(v1 - v0 < 1e-11 * Math.Abs(v1) && a1 - a0 < 1e-11 * Math.Abs(a1));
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
