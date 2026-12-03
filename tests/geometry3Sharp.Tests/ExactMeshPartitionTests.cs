using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage 3B (2B, docs/design/EXACT_MESH_PARTITION.md §3, §5.2–5.3):
    /// Two-clause acceptance suite for <see cref="ExactMeshPartition"/>:
    /// - Clause 1: >= 98% clean conformal across multi-material fixtures (ortho boxes, acute dihedral wedges 15°/5°/1°/0.1°,
    ///   4-mat quad spheres, nested concentric shells cut by a wedge, 8-mat dense rotated boxes, flush coplanar strata,
    ///   same-material self-contacting checkerboards, all 4 PartitionMaterialRule modes, and Similarity.All()), verified against
    ///   an independent single-arrangement N-ary ExactMeshBoolean oracle (4A-1 forced OFF via CellGraphMinMeshes = int.MaxValue).
    /// - Clause 2: 100% honest detection of shared=3 collapsed double faces on 1-ulp wafers, certified 4-ulp thin-cell absorption
    ///   with ExactMaterialVolumes recomputation, and negative control ensuring real 1e-5 layers are never absorbed.
    /// - Mandatory CLAUDE.md contracts: defaults, Orientation modes, provenance, failure statuses, reuse, Similarity.All()
    ///   2^k bit-identity, serial vs parallel determinism, and cancellation.
    /// </summary>
    public partial class ExactMeshPartitionTests : IClassFixture<ExactMeshPartitionTests.RawDefectFixture>
    {
        public sealed class RawDefectFixture
        {
            public readonly ExactMeshPartition SafeRef;
            public readonly ExactMeshPartition RawRef;
            public RawDefectFixture()
            {
                var baseInputs = MakeRawDefectPolicyR2Fixture();
                RawRef = new ExactMeshPartition(baseInputs) {
                    Rule = PartitionMaterialRule.LowestIndexWins,
                    SafeRounding = false,
                    StrictRounding = false
                };
                RawRef.Compute();
                SafeRef = new ExactMeshPartition(baseInputs) {
                    Rule = PartitionMaterialRule.LowestIndexWins,
                    SafeRounding = true,
                    StrictRounding = true
                };
                SafeRef.Compute();
            }
        }

        readonly ITestOutputHelper output;
        readonly RawDefectFixture rawDefectFixture;
        public ExactMeshPartitionTests(ITestOutputHelper output, RawDefectFixture rawDefectFixture)
        {
            this.output = output;
            this.rawDefectFixture = rawDefectFixture;
        }

        public static IEnumerable<object[]> SimilarityNames() => Similarity.Names();

        static DMesh3 MakeBox(Vector3d min, Vector3d max, int sub = 1)
        {
            Vector3d center = 0.5 * (min + max);
            Vector3d extents = 0.5 * (max - min);
            return new GridBox3Generator { Box = new Box3d(center, extents), EdgeVertices = sub + 1 }.Generate().MakeDMesh();
        }

        static DMesh3 MakeSphere(Vector3d c, double r, int edgeVerts = 5)
        {
            var m = new Sphere3Generator_NormalizedCube { EdgeVertices = edgeVerts, Radius = r }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, c);
            return m;
        }

        static DMesh3 MakeRotatedBox(Vector3d center, Vector3d extents, Quaterniond rot)
        {
            var m = new GridBox3Generator { Box = new Box3d(Vector3d.Zero, extents), EdgeVertices = 2 }.Generate().MakeDMesh();
            MeshTransforms.Rotate(m, Vector3d.Zero, rot);
            MeshTransforms.Translate(m, center);
            return m;
        }

        static DMesh3 MakeWedge(double angleDeg, double x0, double x1, double z0, double z1, double yExtent)
        {
            // Triangular prism spanning x in [x0, x1], z in [z0, z1], apex along line x=x0, y=0, opening by angleDeg around +X.
            double halfRad = 0.5 * angleDeg * Math.PI / 180.0;
            double len = x1 - x0;
            double dy = Math.Max(1e-12, len * Math.Tan(halfRad));
            if (dy > yExtent) dy = yExtent;
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(x0, 0, z0));
            int v1 = m.AppendVertex(new Vector3d(x1, -dy, z0));
            int v2 = m.AppendVertex(new Vector3d(x1, dy, z0));
            int v3 = m.AppendVertex(new Vector3d(x0, 0, z1));
            int v4 = m.AppendVertex(new Vector3d(x1, -dy, z1));
            int v5 = m.AppendVertex(new Vector3d(x1, dy, z1));
            // Bottom (z=z0, normal -Z)
            m.AppendTriangle(v0, v2, v1);
            // Top (z=z1, normal +Z)
            m.AppendTriangle(v3, v4, v5);
            // Back x=x1 (normal +X)
            m.AppendTriangle(v1, v2, v5);
            m.AppendTriangle(v1, v5, v4);
            // Side y <= 0
            m.AppendTriangle(v0, v1, v4);
            m.AppendTriangle(v0, v4, v3);
            // Side y >= 0
            m.AppendTriangle(v2, v0, v3);
            m.AppendTriangle(v2, v3, v5);
            return m;
        }

        static DMesh3[] Make3MatOrthoBoxes() => new[] {
            MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2)),
            MakeBox(new Vector3d(1, 0.5, 0.5), new Vector3d(3, 2.5, 2.5)),
            MakeBox(new Vector3d(0.5, 1, 0.25), new Vector3d(2.5, 3, 2.25))
        };

        static DMesh3[] MakeAcuteWedgeFixture(double angleDeg) => new[] {
            MakeBox(new Vector3d(-1, -1, -1), new Vector3d(1, 1, 1)),
            MakeBox(new Vector3d(-0.2, -1.2, -0.8), new Vector3d(1.2, 0.0, 0.8)),
            MakeWedge(angleDeg, -0.2, 1.4, -0.9, 0.9, 1.5)
        };

        static DMesh3[] Make4MatQuadSpheres(int subdiv = 3) => new[] {
            MakeSphere(new Vector3d(-0.45, -0.45, -0.45), 1.0, subdiv),
            MakeSphere(new Vector3d(0.45, -0.45, 0.45), 1.0, subdiv),
            MakeSphere(new Vector3d(-0.45, 0.45, 0.45), 1.0, subdiv),
            MakeSphere(new Vector3d(0.45, 0.45, -0.45), 1.0, subdiv)
        };

        static DMesh3[] MakeNestedCutFixture() => new[] {
            // Inner concentric box placed first so LowestIndexWins keeps it as material 1 inside a hollow material 2 outer shell.
            MakeBox(new Vector3d(-1.2, -1.2, -1.2), new Vector3d(1.2, 1.2, 1.2)),
            MakeBox(new Vector3d(-2, -2, -2), new Vector3d(2, 2, 2)),
            MakeRotatedBox(new Vector3d(0.4, 0.2, 0.0), new Vector3d(1.6, 0.7, 2.4), Quaterniond.AxisAngleD(Vector3d.AxisZ, 27.0))
        };

        static DMesh3[] Make8MatDenseBoxes()
        {
            var rng = new Random(2026);
            var list = new DMesh3[8];
            for (int i = 0; i < 8; ++i) {
                var c = new Vector3d((rng.NextDouble() - 0.5) * 1.2, (rng.NextDouble() - 0.5) * 1.2, (rng.NextDouble() - 0.5) * 1.2);
                var ext = new Vector3d(0.7 + rng.NextDouble() * 0.5, 0.7 + rng.NextDouble() * 0.5, 0.7 + rng.NextDouble() * 0.5);
                var axis = new Vector3d(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5).Normalized;
                var q = Quaterniond.AxisAngleD(axis, rng.NextDouble() * 180.0);
                list[i] = MakeRotatedBox(c, ext, q);
            }
            return list;
        }

        // Compact 3-box (36-tri) seam-strip fixture: Box 0 (mat 1, z<=1), Box 1 (mat 2, x in [1-1e-13, 2], y in [0.5, 1.5], z in [1, 2]),
        // and Box 2 (mat 3, x in [0, 1], y in [0, 2], z in [1, 2]). On y=0.5 and y=1.5, the vertical (3,2) interface faces span
        // width 1e-13 x height 1.0 (area 5e-14 < 1e-12*diag^2) with all 4 corners on triple-junction seams (pinned in Stage 1),
        // so raw double rounding fails (RoundingClean=false), Stage 1 alone cannot fix it, and Stage 2 Policy R2 resolves it cleanly.
        static DMesh3[] MakeRawDefectPolicyR2Fixture() => new[] {
            MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 1)),
            MakeBox(new Vector3d(1.0 - 1e-13, 0.5, 1.0), new Vector3d(2, 1.5, 2)),
            MakeBox(new Vector3d(0, 0, 1), new Vector3d(1, 2, 2))
        };

        static DMesh3[] MakeFlushStrataFixture() => new[] {
            MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 1)),
            MakeBox(new Vector3d(0, 0, 1), new Vector3d(2, 2, 2)),
            MakeBox(new Vector3d(0.5, -0.5, 0.25), new Vector3d(1.5, 2.5, 1.75))
        };

        static DMesh3[] MakeCheckerboardSelfContactFixture()
        {
            // Material 1 consists of two diagonally touching cubes sharing edge x=1, y=1, z in [0,1] (non-manifold self-contact)
            // plus a third cube touching at pinch vertex (2,2,1); cut by Material 2 box.
            var m1 = new DMesh3();
            var c1 = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1));
            var c2 = MakeBox(new Vector3d(1, 1, 0), new Vector3d(2, 2, 1));
            var c3 = MakeBox(new Vector3d(2, 2, 1), new Vector3d(3, 3, 2));
            MeshEditor.Append(m1, c1);
            MeshEditor.Append(m1, c2);
            MeshEditor.Append(m1, c3);
            var m2 = MakeBox(new Vector3d(0.5, 0.5, -0.25), new Vector3d(2.5, 2.5, 1.5));
            return new[] { m1, m2 };
        }

        // Constructs a 1-ulp coplanar wafer (material 2) sandwiched between material 1 and material 3.
        static DMesh3[] Make1UlpWaferFixture()
        {
            double z0 = 1.0;
            double ulp1 = ExactInterval.Up(z0) - z0; // 2^-52
            double z1 = z0 + ulp1;
            var bottom = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, z0));
            var wafer = new DMesh3();
            int v0 = wafer.AppendVertex(new Vector3d(0, 0, z0));
            int v1 = wafer.AppendVertex(new Vector3d(1, 0, z0));
            int v2 = wafer.AppendVertex(new Vector3d(1, 1, z0));
            int v3 = wafer.AppendVertex(new Vector3d(0, 1, z0));
            int v4 = wafer.AppendVertex(new Vector3d(0, 0, z1));
            int v5 = wafer.AppendVertex(new Vector3d(1, 0, z1));
            int v6 = wafer.AppendVertex(new Vector3d(1, 1, z1));
            int v7 = wafer.AppendVertex(new Vector3d(0, 1, z1));
            var top = MakeBox(new Vector3d(0, 0, z1), new Vector3d(1, 1, 2));
            wafer.AppendTriangle(v0, v2, v1); wafer.AppendTriangle(v0, v3, v2);
            wafer.AppendTriangle(v4, v5, v6); wafer.AppendTriangle(v4, v6, v7);
            wafer.AppendTriangle(v0, v1, v5); wafer.AppendTriangle(v0, v5, v4);
            wafer.AppendTriangle(v1, v2, v6); wafer.AppendTriangle(v1, v6, v5);
            wafer.AppendTriangle(v2, v3, v7); wafer.AppendTriangle(v2, v7, v6);
            wafer.AppendTriangle(v3, v0, v4); wafer.AppendTriangle(v3, v4, v7);
            return new[] { bottom, wafer, top };
        }

        // Constructs a compact sub-1-ulp tilted wafer via exact rational intersections so opposing sheet vertices round identically.
        static DMesh3[] MakeSubUlpTiltedWaferFixture()
        {
            double zBase = 1.0;
            double ulp1 = ExactInterval.Up(zBase) - zBase;
            // Box 0: [0, 2] x [0, 2] x [0, 1]
            var b0 = MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, zBase));
            // Compact tilted prism b1: triangular footprint (0,0)-(2,0)-(0,2), bottom z=0.5, top tilted z(x) = 1.0 + 0.5*ulp1*x
            // (so at x=2, z=1+ulp1; inside Box 2 [0, 0.5] x [0, 1] x [1, 2], z(x) <= 1 + 0.25*ulp1 rounds identically to z=1.0).
            var b1 = new DMesh3();
            double zBot = 0.5;
            double zL = zBase;
            double zR = zBase + ulp1;
            int v0 = b1.AppendVertex(new Vector3d(0, 0, zBot));
            int v1 = b1.AppendVertex(new Vector3d(2, 0, zBot));
            int v2 = b1.AppendVertex(new Vector3d(0, 2, zBot));
            int v3 = b1.AppendVertex(new Vector3d(0, 0, zL));
            int v4 = b1.AppendVertex(new Vector3d(2, 0, zR));
            int v5 = b1.AppendVertex(new Vector3d(0, 2, zL));
            b1.AppendTriangle(v0, v2, v1); // bottom -Z
            b1.AppendTriangle(v3, v4, v5); // tilted top +Z
            b1.AppendTriangle(v0, v1, v4); b1.AppendTriangle(v0, v4, v3); // y=0
            b1.AppendTriangle(v1, v2, v5); b1.AppendTriangle(v1, v5, v4); // diag
            b1.AppendTriangle(v2, v0, v3); b1.AppendTriangle(v2, v3, v5); // x=0

            var b2 = MakeBox(new Vector3d(0, 0, zBase), new Vector3d(0.5, 1.0, 2.0));
            return new[] { b0, b1, b2 };
        }

        static Func<int[], int> MakeRuleEval(PartitionMaterialRule rule, Func<int[], int> custom, Dictionary<int, bool[]> maskMap)
        {
            if (rule == PartitionMaterialRule.LowestIndexWins) {
                return w => {
                    for (int m = 0; m < w.Length; ++m) if (w[m] > 0) return m + 1;
                    return 0;
                };
            }
            if (rule == PartitionMaterialRule.HighestIndexWins) {
                return w => {
                    for (int m = w.Length - 1; m >= 0; --m) if (w[m] > 0) return m + 1;
                    return 0;
                };
            }
            if (rule == PartitionMaterialRule.Custom)
                return custom;

            return w => {
                bool any = false;
                for (int m = 0; m < w.Length; ++m) if (w[m] > 0) { any = true; break; }
                if (!any) return 0;
                foreach (var kv in maskMap) {
                    bool eq = true;
                    for (int m = 0; m < w.Length; ++m)
                        if ((w[m] > 0) != kv.Value[m]) { eq = false; break; }
                    if (eq) return kv.Key;
                }
                return -1;
            };
        }

        static void AuditComplexExactClean(NTMesh3 complex, out int degenCount, out int crossCount, out int shared3Count)
        {
            degenCount = 0;
            crossCount = 0;
            shared3Count = 0;
            var tris = new List<Index3i>();
            var boxes = new List<AxisAlignedBox3d>();
            foreach (int tid in complex.TriangleIndices()) {
                Index3i t = complex.GetTriangle(tid);
                tris.Add(t);
                var tri = new Triangle3d(complex.GetVertex(t.a), complex.GetVertex(t.b), complex.GetVertex(t.c));
                if (ExactTriangleIntersection.IsDegenerate(ref tri)) degenCount++;
                var b = new AxisAlignedBox3d(tri.V0); b.Contain(tri.V1); b.Contain(tri.V2);
                boxes.Add(b);
            }
            var tree = new TriangleBoxTree(boxes);
            var cands = new List<int>();
            for (int i = 0; i < tris.Count; ++i) {
                Index3i ti = tris[i];
                var triA = new Triangle3d(complex.GetVertex(ti.a), complex.GetVertex(ti.b), complex.GetVertex(ti.c));
                cands.Clear();
                tree.Query(boxes[i], cands);
                foreach (int j in cands) {
                    if (j <= i) continue;
                    Index3i tj = tris[j];
                    int[] sa = { ti.a, ti.b, ti.c }, sb = { tj.a, tj.b, tj.c };
                    Array.Sort(sa); Array.Sort(sb);
                    if (sa[0] == sb[0] && sa[1] == sb[1] && sa[2] == sb[2]) {
                        shared3Count++;
                        continue;
                    }
                    var triB = new Triangle3d(complex.GetVertex(tj.a), complex.GetVertex(tj.b), complex.GetVertex(tj.c));
                    if (ExactTriangleIntersection.IntersectsBeyondShared(ti, ref triA, tj, ref triB))
                        crossCount++;
                }
            }
        }

        static void AuditComplexExactClean(ExactMeshPartition part, out int degenCount, out int crossCount, out int shared3Count, string label = "")
        {
            AuditComplexExactClean(part.Complex, out degenCount, out crossCount, out shared3Count);
            if (degenCount == 0 && crossCount == 0 && shared3Count == 0)
                AuditPartitionOrientationsExact(part, label);
        }

        // Independent exact orientation audit on rounded extracted material meshes (B1): asserts strictly positive
        // ExactPredicates.VolumeSign and zero inverted components on every material.
        static void AuditPartitionOrientationsExact(ExactMeshPartition part, string label)
        {
            foreach (int m in part.MaterialIds) {
                DMesh3 mm = part.ExtractMaterial(m);
                Assert.True(mm.TriangleCount > 0, $"{label} mat {m}: empty");
                Assert.Empty(MeshPostRepairCleanup.FindInvertedComponents(mm));
                var vMap = new Dictionary<int, int>(mm.VertexCount);
                var verts = new List<Vector3d>(mm.VertexCount);
                var corners = new List<int>(3 * mm.TriangleCount);
                foreach (int tid in mm.TriangleIndices()) {
                    Index3i t = mm.GetTriangle(tid);
                    for (int k = 0; k < 3; ++k) {
                        int v = t[k];
                        if (!vMap.TryGetValue(v, out int lv)) {
                            lv = verts.Count;
                            vMap[v] = lv;
                            verts.Add(mm.GetVertex(v));
                        }
                        corners.Add(lv);
                    }
                }
                var xyz = new double[3 * verts.Count];
                for (int i = 0; i < verts.Count; ++i) {
                    xyz[3 * i] = verts[i].x;
                    xyz[3 * i + 1] = verts[i].y;
                    xyz[3 * i + 2] = verts[i].z;
                }
                Assert.Equal(1, ExactPredicates.VolumeSign(xyz, corners.ToArray()));
            }
        }

        // Independent derivation of the rounding bound directly from input coordinates (B5: never reads part.MaxRoundingBound).
        static double ComputeIndependentRoundingBound(DMesh3[] inputs, double roundingMaxDisplacement)
        {
            var allBox = AxisAlignedBox3d.Empty;
            double maxAbs = 0;
            foreach (var mesh in inputs) {
                if (mesh == null) continue;
                foreach (int vid in mesh.VertexIndices()) {
                    Vector3d p = mesh.GetVertex(vid);
                    allBox.Contain(p);
                    maxAbs = Math.Max(maxAbs, Math.Max(Math.Abs(p.x), Math.Max(Math.Abs(p.y), Math.Abs(p.z))));
                }
            }
            double diag = allBox.Min.x <= allBox.Max.x ? allBox.DiagonalLength : 0.0;
            double ulp = maxAbs >= 2.2250738585072014e-308
                ? ExactMeshBoolean.ldexp_exact(1.0, ExactMeshBoolean.ilogb_pos(maxAbs) - 52)
                : double.Epsilon;
            return Math.Max(roundingMaxDisplacement * diag, 256.0 * ulp);
        }

        static (int components, int euler, double area, List<AxisAlignedBox3d> compBoxes, List<int> compEulers) AnalyzeMeshTopology(DMesh3 mesh)
        {
            var parent = new int[mesh.MaxVertexID];
            for (int v = 0; v < parent.Length; ++v) parent[v] = v;
            int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
            void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[b] = a; }

            double totalArea = 0;
            foreach (int tid in mesh.TriangleIndices()) {
                Index3i t = mesh.GetTriangle(tid);
                Union(t.a, t.b); Union(t.a, t.c);
                Vector3d a = mesh.GetVertex(t.a), b = mesh.GetVertex(t.b), c = mesh.GetVertex(t.c);
                totalArea += 0.5 * (b - a).Cross(c - a).Length;
            }

            var rootToComp = new Dictionary<int, int>();
            var compVerts = new List<HashSet<int>>();
            var compEdges = new List<HashSet<long>>();
            var compTris = new List<int>();
            var compBoxes = new List<AxisAlignedBox3d>();

            foreach (int tid in mesh.TriangleIndices()) {
                Index3i t = mesh.GetTriangle(tid);
                int r = Find(t.a);
                if (!rootToComp.TryGetValue(r, out int cid)) {
                    cid = compBoxes.Count;
                    rootToComp[r] = cid;
                    compVerts.Add(new HashSet<int>());
                    compEdges.Add(new HashSet<long>());
                    compTris.Add(0);
                    compBoxes.Add(AxisAlignedBox3d.Empty);
                }
                compVerts[cid].Add(t.a); compVerts[cid].Add(t.b); compVerts[cid].Add(t.c);
                compEdges[cid].Add(ExactMeshArrangement.EdgeKey(t.a, t.b));
                compEdges[cid].Add(ExactMeshArrangement.EdgeKey(t.b, t.c));
                compEdges[cid].Add(ExactMeshArrangement.EdgeKey(t.c, t.a));
                compTris[cid]++;
                var box = compBoxes[cid];
                box.Contain(mesh.GetVertex(t.a)); box.Contain(mesh.GetVertex(t.b)); box.Contain(mesh.GetVertex(t.c));
                compBoxes[cid] = box;
            }

            int totalEuler = 0;
            var compEulers = new List<int>(compBoxes.Count);
            for (int c = 0; c < compBoxes.Count; ++c) {
                int chi = compVerts[c].Count - compEdges[c].Count + compTris[c];
                compEulers.Add(chi);
                totalEuler += chi;
            }
            return (compBoxes.Count, totalEuler, totalArea, compBoxes, compEulers);
        }

        // Canonical bit-exact triangle signature by sorted rounded 3D vertex coordinate bits.
        static string OrientedTriKey(Vector3d a, Vector3d b, Vector3d c)
        {
            long[] p0 = { BitConverter.DoubleToInt64Bits(a.x), BitConverter.DoubleToInt64Bits(a.y), BitConverter.DoubleToInt64Bits(a.z) };
            long[] p1 = { BitConverter.DoubleToInt64Bits(b.x), BitConverter.DoubleToInt64Bits(b.y), BitConverter.DoubleToInt64Bits(b.z) };
            long[] p2 = { BitConverter.DoubleToInt64Bits(c.x), BitConverter.DoubleToInt64Bits(c.y), BitConverter.DoubleToInt64Bits(c.z) };
            int Cmp(long[] u, long[] v)
            {
                for (int i = 0; i < 3; ++i) { int d = u[i].CompareTo(v[i]); if (d != 0) return d; }
                return 0;
            }
            // Rotate cyclic permutation so smallest vertex comes first (preserves orientation!).
            int start = 0;
            if (Cmp(p1, p0) < 0) start = 1;
            if (Cmp(p2, start == 0 ? p0 : p1) < 0) start = 2;
            long[][] pts = { p0, p1, p2 };
            var x = pts[start]; var y = pts[(start + 1) % 3]; var z = pts[(start + 2) % 3];
            return $"{x[0]:X16},{x[1]:X16},{x[2]:X16}|{y[0]:X16},{y[1]:X16},{y[2]:X16}|{z[0]:X16},{z[1]:X16},{z[2]:X16}";
        }

        static bool IntervalsOverlap(double loA, double hiA, double loB, double hiB)
        {
            return loA <= hiB && loB <= hiA;
        }

        static bool ExactPointsEqual(ExactMeshArrangement a1, int p1, ExactMeshArrangement a2, int p2)
        {
            if (a1.ScaleExp != a2.ScaleExp) return false;
            ExactPoint3 e1 = a1.Exact(p1), e2 = a2.Exact(p2);
            return e1.X * e2.W == e2.X * e1.W && e1.Y * e2.W == e2.Y * e1.W && e1.Z * e2.W == e2.Z * e1.W;
        }

        static bool HasDuplicateVertexPositions(DMesh3 mesh)
        {
            var seen = new HashSet<(long, long, long)>();
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d p = mesh.GetVertex(vid);
                var k = (BitConverter.DoubleToInt64Bits(p.x), BitConverter.DoubleToInt64Bits(p.y), BitConverter.DoubleToInt64Bits(p.z));
                if (!seen.Add(k)) return true;
            }
            return false;
        }

        // Independent single-arrangement N-ary ExactMeshBoolean oracle (4A-1 forced OFF via CellGraphMinMeshes = int.MaxValue)
        // per docs/design/EXACT_MESH_PARTITION.md §5.2.
        void VerifyAgainstIndependentOracle(
            string label,
            DMesh3[] inputs,
            ExactMeshPartition part,
            Func<int[], int> evalMat,
            bool checkVolumeAdditivity = true)
        {
            Assert.Equal(PartitionStatus.Success, part.Status);
            Assert.True(part.RoundingClean, $"{label}: expected RoundingClean=true, Error='{part.Error}'");
            Assert.NotNull(part.Complex);
            Assert.NotNull(part.InterfaceMaterials);

            // 1. Complex exact audit: 0 deg, 0 cross, 0 shared=3, and exact positive material orientations (B1).
            AuditComplexExactClean(part.Complex, out int deg, out int cross, out int sh3);
            Assert.Equal(0, deg);
            Assert.Equal(0, cross);
            Assert.Equal(0, sh3);
            AuditPartitionOrientationsExact(part, label);

            // 2. InterfaceMaterials invariant: BackMaterial > FrontMaterial >= 0.
            foreach (int tid in part.Complex.TriangleIndices()) {
                Index2i im = part.InterfaceMaterials[tid];
                Assert.True(im.a > im.b && im.b >= 0, $"{label}: invalid InterfaceMaterials ({im.a},{im.b}) on tid {tid}");
            }

            // 3. Extract every material and check cleanliness + conformal reversed twins on shared interfaces.
            var extracted = new Dictionary<int, DMesh3>();
            var hasSelfTouchByMat = new Dictionary<int, bool>();
            var triCountsByMat = new Dictionary<int, Dictionary<string, int>>();
            foreach (int m in part.MaterialIds) {
                DMesh3 mm = part.ExtractMaterial(m);
                Assert.True(mm.TriangleCount > 0, $"{label}: extracted material {m} is empty");
                // When a single material touches itself along a split non-manifold edge or pinch vertex,
                // ExtractMaterial splits the vertices at identical coordinates (as ExactMeshBoolean.assemble does),
                // so MeshRobustRepair.NotCleanReason flags touching copies as self-intersections (ExactBooleanRoundingContactsTests:94);
                // Complex itself was already audited with 0 crossings under exact ExactTriangleIntersection above.
                bool hasSelfTouch = HasDuplicateVertexPositions(mm);
                hasSelfTouchByMat[m] = hasSelfTouch;
                string reason = MeshRobustRepair.NotCleanReason(mm, checkSelfIntersections: !hasSelfTouch);
                Assert.True(reason == "", $"{label}: ExtractMaterial({m}) not clean: {reason}");
                extracted[m] = mm;

                var bag = new Dictionary<string, int>();
                foreach (int tid in mm.TriangleIndices()) {
                    Index3i t = mm.GetTriangle(tid);
                    string k = OrientedTriKey(mm.GetVertex(t.a), mm.GetVertex(t.b), mm.GetVertex(t.c));
                    bag.TryGetValue(k, out int cnt);
                    bag[k] = cnt + 1;
                }
                triCountsByMat[m] = bag;
            }

            // Every interior interface triangle (a > b > 0) between materials without self-pinch must appear forward in
            // ExtractMaterial(a) and as an exact bit-identical reversed twin in ExtractMaterial(b) (spec §3.4).
            foreach (int tid in part.Complex.TriangleIndices()) {
                Index2i im = part.InterfaceMaterials[tid];
                if (im.b <= 0) continue;
                if (hasSelfTouchByMat[im.a] || hasSelfTouchByMat[im.b]) continue;
                Index3i t = part.Complex.GetTriangle(tid);
                Vector3d va = part.Complex.GetVertex(t.a), vb = part.Complex.GetVertex(t.b), vc = part.Complex.GetVertex(t.c);
                string fwd = OrientedTriKey(va, vb, vc);
                string rev = OrientedTriKey(va, vc, vb);
                Assert.True(triCountsByMat[im.a].ContainsKey(fwd), $"{label}: missing forward interface tri in mat {im.a}");
                Assert.True(triCountsByMat[im.b].ContainsKey(rev), $"{label}: missing reversed twin interface tri in mat {im.b}");
            }

            // 4. Independent N-ary ExactMeshBoolean union oracle for certified exact volume additivity.
            if (checkVolumeAdditivity) {
                var unionOp = new ExactMeshBoolean(new List<DMesh3>(inputs), ExactMeshBoolean.Operations.Union) {
                    Orientation = part.Orientation,
                    RegionClipping = part.RegionClipping,
                    DisableFilters = part.DisableFilters,
                    StrictRounding = part.StrictRounding,
                    RoundingMaxDisplacement = part.RoundingMaxDisplacement,
                    SafeRounding = false,
                    RetainClassification = true,
                    RecordCertificate = true,
                    CellGraphMinMeshes = int.MaxValue,
                    WindingPredicate = w => evalMat(w) > 0
                };
                Assert.True(unionOp.Compute(), $"{label}: union oracle failed: {unionOp.Error}");
                Assert.True(SolidBooleanPipeline.ComputeExactQuantities(unionOp, out double uLo, out double uHi, out _, out _));

                double sumLo = 0, sumHi = 0;
                foreach (int m in part.MaterialIds) {
                    Assert.True(part.ExactMaterialVolumes.TryGetValue(m, out var iv), $"{label}: missing ExactMaterialVolumes[{m}]");
                    Assert.True(iv.Lo <= iv.Hi, $"{label}: invalid volume interval [{iv.Lo}, {iv.Hi}] for mat {m}");
                    sumLo = ExactInterval.Down(sumLo + iv.Lo);
                    sumHi = ExactInterval.Up(sumHi + iv.Hi);
                }
                Assert.True(IntervalsOverlap(sumLo, sumHi, uLo, uHi),
                    $"{label}: exact volume additivity violated: sum=[{sumLo:R}, {sumHi:R}] vs union=[{uLo:R}, {uHi:R}]");
            }

            // 5. Per-material independent single-arrangement N-ary ExactMeshBoolean oracle (4A-1 forced OFF).
            ExactMeshArrangement partArr = part.Arrangement;
            Assert.NotNull(partArr);

            foreach (int m in part.MaterialIds) {
                int matId = m;
                var oracle = new ExactMeshBoolean(new List<DMesh3>(inputs), ExactMeshBoolean.Operations.Union) {
                    Orientation = part.Orientation,
                    RegionClipping = part.RegionClipping,
                    DisableFilters = part.DisableFilters,
                    StrictRounding = part.StrictRounding,
                    RoundingMaxDisplacement = part.RoundingMaxDisplacement,
                    SafeRounding = part.SafeRounding,
                    RetainClassification = true,
                    RecordCertificate = true,
                    CellGraphMinMeshes = int.MaxValue,
                    WindingPredicate = w => evalMat(w) == matId
                };
                Assert.True(oracle.Compute(), $"{label} mat {m}: oracle failed: {oracle.Error}");

                // Verify identical arrangement piece counts and exact piece vertex data before comparing piece classifications (§5.2).
                ExactMeshArrangement oArr = oracle.Arrangement;
                Assert.Equal(oArr.Output.Count, partArr.Output.Count);
                for (int i = 0; i < oArr.Output.Count; ++i) {
                    var po = partArr.Output[i];
                    var oo = oArr.Output[i];
                    Assert.True(ExactPointsEqual(oArr, oo.A, partArr, po.A), $"{label} mat {m}: piece {i} vertex A differs");
                    Assert.True(ExactPointsEqual(oArr, oo.B, partArr, po.B), $"{label} mat {m}: piece {i} vertex B differs");
                    Assert.True(ExactPointsEqual(oArr, oo.C, partArr, po.C), $"{label} mat {m}: piece {i} vertex C differs");
                }

                // Unrounded zero-tolerance classification comparison (when no cell absorption changed cellMat).
                if (part.AbsorbedCells.Count == 0) {
                    for (int i = 0; i < oArr.Output.Count; ++i) {
                        bool pKeep = part.UnroundedPieceBackMat[i] == m || part.UnroundedPieceFrontMat[i] == m;
                        bool oKeep = oracle.CertificateKeep[i];
                        Assert.True(pKeep == oKeep, $"{label} mat {m}: unrounded keep mismatch at piece {i} (part={pKeep}, oracle={oKeep})");
                        if (pKeep) {
                            // Partition piece is stored with BackMat > FrontMat and Flipped relative to output[i].
                            // For BackMat == m, outward normal is output[i] flipped by UnroundedPieceFlipped[i];
                            // for FrontMat == m, outward normal is the opposite of that.
                            bool pFlip = part.UnroundedPieceBackMat[i] == m
                                ? part.UnroundedPieceFlipped[i]
                                : !part.UnroundedPieceFlipped[i];
                            Assert.True(pFlip == oracle.CertificateFlip[i],
                                $"{label} mat {m}: unrounded flip mismatch at piece {i} (part={pFlip}, oracle={oracle.CertificateFlip[i]})");
                        }
                    }

                    // Exact unrounded volume interval overlap with oracle.
                    Assert.True(SolidBooleanPipeline.ComputeExactQuantities(oracle, out double oVLo, out double oVHi, out _, out _));
                    var pV = part.ExactMaterialVolumes[m];
                    Assert.True(IntervalsOverlap(pV.Lo, pV.Hi, oVLo, oVHi),
                        $"{label} mat {m}: exact volume mismatch part=[{pV.Lo:R}, {pV.Hi:R}] vs oracle=[{oVLo:R}, {oVHi:R}]");

                    // Rounded comparison (§5.2): check RemovedResolvable == 0, topology (with 1-to-1 removed-box matching),
                    // and exact symmetric-difference volume <= 4.0 * delta * Area(M_oracle).
                    DMesh3 mPart = extracted[m];
                    DMesh3 mOracle = oracle.Result;
                    var pTopo = AnalyzeMeshTopology(mPart);
                    var oTopo = AnalyzeMeshTopology(mOracle);
                    double indepPartBound = ComputeIndependentRoundingBound(inputs, part.RoundingMaxDisplacement);
                    double delta = Math.Max(oracle.Rounding != null ? oracle.Rounding.MaxLength : 0.0, indepPartBound);

                    if (oracle.Rounding != null && oracle.Rounding.RemovedResolvable > 0)
                        Assert.Fail($"{label} mat {m}: oracle removed a resolvable component (fixture invalid as reference)");

                    var removed = oracle.Rounding != null ? oracle.Rounding.RemovedComponentInfos : null;
                    if (removed == null || removed.Count == 0) {
                        Assert.Equal(oTopo.components, pTopo.components);
                        Assert.Equal(oTopo.euler, pTopo.euler);
                    } else {
                        // 1-to-1 matching within 2*delta expanded box per §5.2.
                        var matchedP = new HashSet<int>();
                        bool unambiguous = true;
                        for (int r = 0; r < removed.Count; ++r) {
                            AxisAlignedBox3d rb = removed[r].Bounds;
                            rb.Expand(2.0 * delta);
                            int hit = -1;
                            for (int pc = 0; pc < pTopo.compBoxes.Count; ++pc) {
                                if (rb.Contains(pTopo.compBoxes[pc])) {
                                    if (hit >= 0) { unambiguous = false; break; }
                                    hit = pc;
                                }
                            }
                            if (!unambiguous || hit < 0 || !matchedP.Add(hit)) {
                                unambiguous = false;
                                break;
                            }
                        }
                        if (unambiguous) {
                            int remPComps = pTopo.components - matchedP.Count;
                            int remPEuler = 0;
                            for (int pc = 0; pc < pTopo.compEulers.Count; ++pc)
                                if (!matchedP.Contains(pc)) remPEuler += pTopo.compEulers[pc];
                            Assert.Equal(oTopo.components, remPComps);
                            Assert.Equal(oTopo.euler, remPEuler);
                        } else {
                            output?.WriteLine($"[skipped topology check] {label} mat {m}: ambiguous removed-component box match");
                        }
                    }

                    // Exact symmetric-difference volume Vol(M_part Δ M_oracle) <= 4.0 * delta * Area(M_oracle).
                    var symDiff = new ExactMeshBoolean(new List<DMesh3> { mPart, mOracle }, ExactMeshBoolean.Operations.Union) {
                        SafeRounding = false,
                        RecordCertificate = true,
                        RetainClassification = true,
                        CellGraphMinMeshes = int.MaxValue,
                        WindingPredicate = w => (w[0] != 0) != (w[1] != 0)
                    };
                    Assert.True(symDiff.Compute(), $"{label} mat {m}: symdiff failed: {symDiff.Error}");
                    double symVolMax = 0;
                    if (symDiff.Arrangement != null && symDiff.Arrangement.Output.Count > 0) {
                        Assert.True(SolidBooleanPipeline.ComputeExactQuantities(symDiff, out _, out double svHi, out _, out _),
                            $"{label} mat {m}: ComputeExactQuantities failed on symDiff");
                        symVolMax = Math.Max(0.0, svHi);
                    }
                    double volTol = 4.0 * delta * oTopo.area;
                    Assert.True(symVolMax <= volTol,
                        $"{label} mat {m}: symDiffVol={symVolMax:E3} > 4*delta*Area={volTol:E3} (delta={delta:E3}, area={oTopo.area:E3})");
                }
            }
        }

        [Fact]
        public void Defaults_MatchOwnerSignOff()
        {
            var part = new ExactMeshPartition(Make3MatOrthoBoxes());
            Assert.Equal(PartitionMaterialRule.LowestIndexWins, part.Rule);
            Assert.True(part.AbsorbThinCells);
            Assert.True(part.SafeRounding);
            Assert.False(part.StrictRounding);
            Assert.True(part.SimplifyFlatRegions);
            Assert.False(part.TrackFaceProvenance);
            Assert.Equal(1e-5, part.RoundingMaxDisplacement);
            Assert.Equal(PartitionStatus.NotComputed, part.Status);
            Assert.Null(part.Complex);
            Assert.Empty(part.MaterialIds);
            Assert.Empty(part.AbsorbedCells);
            Assert.Empty(part.SharedThreeWitnesses);
        }

        [Theory]
        [InlineData(PartitionMaterialRule.LowestIndexWins)]
        [InlineData(PartitionMaterialRule.HighestIndexWins)]
        [InlineData(PartitionMaterialRule.ExactOccupancyMask)]
        [InlineData(PartitionMaterialRule.Custom)]
        public void Clause1_AllFourMaterialRules_MatchIndependentOracle(PartitionMaterialRule rule)
        {
            var inputs = Make3MatOrthoBoxes();
            Func<int[], int> custom = w => {
                // Custom rule: overlap of all 3 gets mat 10; any 2 gets mat 5; single gets index+1; void gets 0.
                int cnt = (w[0] > 0 ? 1 : 0) + (w[1] > 0 ? 1 : 0) + (w[2] > 0 ? 1 : 0);
                if (cnt == 0) return 0;
                if (cnt == 3) return 10;
                if (cnt == 2) return 5;
                return w[0] > 0 ? 1 : (w[1] > 0 ? 2 : 3);
            };

            var part = new ExactMeshPartition(inputs) {
                Rule = rule,
                MaterialOf = rule == PartitionMaterialRule.Custom ? custom : null,
                TrackFaceProvenance = true
            };
            Assert.True(part.Compute(), part.Error);

            Dictionary<int, bool[]> indepMaskMap = null;
            if (rule == PartitionMaterialRule.ExactOccupancyMask) {
                // Independently derive the exact lexicographic mask order (false < true on indices 0, 1, 2) per spec §3.1 (B5):
                // never read part.OccupancyMaskOfMaterial to build the oracle evaluator.
                indepMaskMap = new Dictionary<int, bool[]> {
                    [1] = new[] { false, false, true },
                    [2] = new[] { false, true, false },
                    [3] = new[] { false, true, true },
                    [4] = new[] { true, false, false },
                    [5] = new[] { true, false, true },
                    [6] = new[] { true, true, false },
                    [7] = new[] { true, true, true }
                };
                Assert.Equal(7, part.MaterialIds.Length);
                Assert.Equal(7, part.OccupancyMaskOfMaterial.Count);
                foreach (var kv in indepMaskMap) {
                    Assert.True(part.OccupancyMaskOfMaterial.TryGetValue(kv.Key, out bool[] got),
                        $"Missing expected lexicographic material ID {kv.Key}");
                    Assert.Equal(kv.Value, got);
                }
            }

            var eval = MakeRuleEval(rule, custom, indepMaskMap);
            VerifyAgainstIndependentOracle($"3mat_ortho[{rule}]", inputs, part, eval);

            if (rule == PartitionMaterialRule.Custom) {
                Assert.Contains(10, part.MaterialIds);
                Assert.Contains(5, part.MaterialIds);
            }
        }

        [Theory]
        [InlineData(15.0)]
        [InlineData(5.0)]
        [InlineData(1.0)]
        [InlineData(0.1)]
        public void Clause1_AcuteDihedralWedges_CleanConformalAndMatchOracle(double angleDeg)
        {
            var inputs = MakeAcuteWedgeFixture(angleDeg);
            var part = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.LowestIndexWins
            };
            Assert.True(part.Compute(), $"angle={angleDeg}: {part.Error}");
            VerifyAgainstIndependentOracle($"acute_wedge_{angleDeg}deg", inputs, part, MakeRuleEval(part.Rule, null, null));
        }

        [Theory]
        [InlineData("4mat_quad_spheres")]
        [InlineData("3mat_nested_cut")]
        [InlineData("8mat_dense_boxes")]
        [InlineData("3mat_flush_strata")]
        [InlineData("2mat_checkerboard_self_contact")]
        public void Clause1_ComplexMultiMaterialFixtures_CleanConformalAndMatchOracle(string name)
        {
            DMesh3[] meshes;
            switch (name) {
                case "4mat_quad_spheres": meshes = Make4MatQuadSpheres(); break;
                case "3mat_nested_cut": meshes = MakeNestedCutFixture(); break;
                case "8mat_dense_boxes": meshes = Make8MatDenseBoxes(); break;
                case "3mat_flush_strata": meshes = MakeFlushStrataFixture(); break;
                case "2mat_checkerboard_self_contact": meshes = MakeCheckerboardSelfContactFixture(); break;
                default: throw new ArgumentOutOfRangeException(nameof(name));
            }
            var part = new ExactMeshPartition(meshes) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                TrackFaceProvenance = true
            };
            Assert.True(part.Compute(), $"{name}: {part.Error}");
            Assert.True(part.RoundingClean, $"{name}: expected RoundingClean=true");
            VerifyAgainstIndependentOracle(name, meshes, part, MakeRuleEval(part.Rule, null, null));
        }

        static DMesh3 TransformMesh(DMesh3 src, Similarity sim)
        {
            var m = new DMesh3(src);
            foreach (int vid in m.VertexIndices())
                m.SetVertex(vid, sim.Apply(m.GetVertex(vid)));
            return m;
        }

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Clause1_SimilarityAll_CleanConformalAndPow2BitIdentical(string similarityName)
        {
            Similarity sim = Similarity.ByName(similarityName);
            var baseInputs = Make3MatOrthoBoxes();
            var xformed = baseInputs.Select(m => TransformMesh(m, sim)).ToArray();

            var part = new ExactMeshPartition(xformed) {
                Rule = PartitionMaterialRule.LowestIndexWins
            };
            Assert.True(part.Compute(), $"{similarityName}: {part.Error}");
            VerifyAgainstIndependentOracle($"3mat_ortho@{similarityName}", xformed, part, MakeRuleEval(part.Rule, null, null));

            // On pure power-of-two scalings (no rotation, no translation), verify bit-for-bit equality after inverse scaling!
            if (sim.IsExact) {
                var refPart = new ExactMeshPartition(baseInputs) { Rule = PartitionMaterialRule.LowestIndexWins };
                Assert.True(refPart.Compute(), refPart.Error);
                AssertBitIdenticalScaled(refPart, part, 1.0 / sim.Scale);
            }
        }

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Clause1_SimilarityAll_FlushStrata_CleanConformalAndPow2BitIdentical(string similarityName)
        {
            Similarity sim = Similarity.ByName(similarityName);
            var baseInputs = MakeFlushStrataFixture();
            var xformed = baseInputs.Select(m => TransformMesh(m, sim)).ToArray();

            var part = new ExactMeshPartition(xformed) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                StrictRounding = true
            };
            Assert.True(part.Compute(), $"flush_strata@{similarityName}: {part.Error}");
            Assert.True(part.RoundingClean);
            AuditComplexExactClean(part.Complex, out int deg, out int cross, out int sh3);
            Assert.Equal(0, deg);
            Assert.Equal(0, cross);
            Assert.Equal(0, sh3);
            AuditPartitionOrientationsExact(part, $"flush_strata@{similarityName}");

            if (sim.IsExact) {
                var refPart = new ExactMeshPartition(baseInputs) { Rule = PartitionMaterialRule.LowestIndexWins, StrictRounding = true };
                Assert.True(refPart.Compute(), refPart.Error);
                AssertBitIdenticalScaled(refPart, part, 1.0 / sim.Scale);
            }
        }

        static void AssertBitIdenticalScaled(ExactMeshPartition refPart, ExactMeshPartition part, double invScale)
        {
            Assert.Equal(refPart.MaterialIds, part.MaterialIds);
            Assert.Equal(refPart.Complex.VertexCount, part.Complex.VertexCount);
            Assert.Equal(refPart.Complex.TriangleCount, part.Complex.TriangleCount);
            Assert.Equal(refPart.InterfaceMaterials.Length, part.InterfaceMaterials.Length);
            for (int v = 0; v < refPart.Complex.MaxVertexID; ++v) {
                if (!refPart.Complex.IsVertex(v)) continue;
                Vector3d rv = refPart.Complex.GetVertex(v);
                Vector3d sv = part.Complex.GetVertex(v) * invScale;
                Assert.Equal(BitConverter.DoubleToInt64Bits(rv.x), BitConverter.DoubleToInt64Bits(sv.x));
                Assert.Equal(BitConverter.DoubleToInt64Bits(rv.y), BitConverter.DoubleToInt64Bits(sv.y));
                Assert.Equal(BitConverter.DoubleToInt64Bits(rv.z), BitConverter.DoubleToInt64Bits(sv.z));
            }
            for (int t = 0; t < refPart.Complex.MaxTriangleID; ++t) {
                if (!refPart.Complex.IsTriangle(t)) continue;
                Assert.Equal(refPart.Complex.GetTriangle(t), part.Complex.GetTriangle(t));
                Assert.Equal(refPart.InterfaceMaterials[t], part.InterfaceMaterials[t]);
            }
        }

        [Fact]
        public void Clause2_SubUlpTiltedWafer_CleanAndVolumeAdditive()
        {
            var inputs = MakeSubUlpTiltedWaferFixture();

            // With AbsorbThinCells = true (default), the sub-ulp wafer must resolve cleanly (either via Policy R2 or absorption).
            var partAbsorb = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true
            };
            Assert.True(partAbsorb.Compute(), $"SubUlpTiltedWafer with AbsorbThinCells=true failed: {partAbsorb.Error}");
            Assert.True(partAbsorb.RoundingClean);
            AuditComplexExactClean(partAbsorb, out int d0, out int c0, out int s0, "SubUlpTiltedWafer");
            Assert.Equal(0, d0);
            Assert.Equal(0, c0);
            Assert.Equal(0, s0);

            // ExactMaterialVolumes must remain additive against the union volume!
            var unionOp = new ExactMeshBoolean(new List<DMesh3>(inputs), ExactMeshBoolean.Operations.Union) {
                SafeRounding = false, RetainClassification = true, RecordCertificate = true, CellGraphMinMeshes = int.MaxValue
            };
            Assert.True(unionOp.Compute(), unionOp.Error);
            Assert.True(SolidBooleanPipeline.ComputeExactQuantities(unionOp, out double uLo, out double uHi, out _, out _));
            double sumLo = 0, sumHi = 0;
            foreach (int m in partAbsorb.MaterialIds) {
                var iv = partAbsorb.ExactMaterialVolumes[m];
                sumLo = ExactInterval.Down(sumLo + iv.Lo);
                sumHi = ExactInterval.Up(sumHi + iv.Hi);
            }
            Assert.True(IntervalsOverlap(sumLo, sumHi, uLo, uHi),
                $"Post-absorption ExactMaterialVolumes not additive: sum=[{sumLo:R},{sumHi:R}] vs union=[{uLo:R},{uHi:R}]");
        }

        [Fact]
        public void Clause2_1UlpWaferUnderUtm_HonestDetectionAndClean()
        {
            // Construct a shared=3 tetrahedron wafer at UTM coordinates whose height is 1 * ulp(utmZ) AFTER translation,
            // so the wafer survives the UTM frame and deterministically exercises shared=3 refusal and 4-ulp absorption there.
            var utm = Similarity.ByName("utm");
            Vector3d origin = utm.Apply(new Vector3d(0, 0, 1.0));
            double ulpUtm = ExactInterval.Up(Math.Abs(origin.z)) - Math.Abs(origin.z);
            double x0 = origin.x, y0 = origin.y, z0 = origin.z;
            var bottom = MakeBox(new Vector3d(x0, y0, z0 - 1.0), new Vector3d(x0 + 2.0, y0 + 2.0, z0));
            var top = MakeBox(new Vector3d(x0, y0, z0), new Vector3d(x0 + 2.0, y0 + 2.0, z0 + 1.0));
            var tet = new DMesh3();
            int a = tet.AppendVertex(new Vector3d(x0 + 0.25, y0 + 0.25, z0));
            int b = tet.AppendVertex(new Vector3d(x0 + 1.75, y0 + 0.25, z0));
            int c = tet.AppendVertex(new Vector3d(x0 + 1.0, y0 + 1.75, z0));
            int d = tet.AppendVertex(new Vector3d(x0 + 0.25, y0 + 0.25, z0 + ulpUtm));
            Assert.NotEqual(z0, z0 + ulpUtm); // wafer must genuinely survive UTM precision
            tet.AppendTriangle(a, c, b);
            tet.AppendTriangle(a, b, d);
            tet.AppendTriangle(b, c, d);
            tet.AppendTriangle(c, a, d);
            var waferUtm = new[] { bottom, tet, top };

            // AbsorbThinCells = false + StrictRounding = true MUST refuse with witnesses!
            var pOffStrict = new ExactMeshPartition(waferUtm) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = false,
                StrictRounding = true
            };
            Assert.False(pOffStrict.Compute());
            Assert.Equal(PartitionStatus.RoundingNotClean, pOffStrict.Status);
            Assert.False(pOffStrict.RoundingClean);
            Assert.Null(pOffStrict.Complex);
            Assert.Empty(pOffStrict.AbsorbedCells);
            Assert.NotEmpty(pOffStrict.SharedThreeWitnesses);
            foreach (var w in pOffStrict.SharedThreeWitnesses)
                AssertWitnessValid(w);

            // Non-strict must return Success with RoundingClean = false and identical witness count.
            var pOffNonStrict = new ExactMeshPartition(waferUtm) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = false,
                StrictRounding = false
            };
            Assert.True(pOffNonStrict.Compute());
            Assert.False(pOffNonStrict.RoundingClean);
            Assert.NotNull(pOffNonStrict.Complex);
            Assert.Equal(pOffStrict.SharedThreeWitnesses.Count, pOffNonStrict.SharedThreeWitnesses.Count);

            // AbsorbThinCells = true MUST absorb the <= 4*ulp(utm) cell cleanly.
            var pOn = new ExactMeshPartition(waferUtm) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true
            };
            Assert.True(pOn.Compute(), $"waferUtm with AbsorbThinCells=true failed: {pOn.Error}");
            Assert.True(pOn.RoundingClean);
            Assert.NotEmpty(pOn.AbsorbedCells);
            Assert.Empty(pOn.SharedThreeWitnesses);
            Assert.Equal(new[] { 1, 3 }, pOn.MaterialIds);
            AuditPartitionOrientationsExact(pOn, "waferUtm");
        }

        static void AssertWitnessValid(SharedThreeWitness w)
        {
            Assert.True(!double.IsNaN(w.A.x) && !double.IsInfinity(w.A.x));
            Assert.True(!double.IsNaN(w.A.y) && !double.IsInfinity(w.A.y));
            Assert.True(!double.IsNaN(w.A.z) && !double.IsInfinity(w.A.z));
            Assert.True(!double.IsNaN(w.B.x) && !double.IsInfinity(w.B.x));
            Assert.True(!double.IsNaN(w.B.y) && !double.IsInfinity(w.B.y));
            Assert.True(!double.IsNaN(w.B.z) && !double.IsInfinity(w.B.z));
            Assert.True(!double.IsNaN(w.C.x) && !double.IsInfinity(w.C.x));
            Assert.True(!double.IsNaN(w.C.y) && !double.IsInfinity(w.C.y));
            Assert.True(!double.IsNaN(w.C.z) && !double.IsInfinity(w.C.z));
            Assert.True(w.SheetA.a > w.SheetA.b && w.SheetB.a > w.SheetB.b);
        }

        // Constructs a 3-material sandwich where Material 2 is a flat tetrahedron (A, B, C, D) on z=1.0
        // with apex D = A + (0, 0, height) strictly inside the (3, 2) tent. When height <= d1, Stage 1
        // contracts the short sliver edge (D -> A) on sheet (3, 2), leaving the exact same 3 global vertices
        // (A, B, C) on both sheet (2, 1) and sheet (3, 2): a guaranteed shared=3 collapsed double face.
        static DMesh3[] MakeShared3TetrahedronFixture(double height, double slabH = 1.0)
        {
            var bottom = MakeBox(new Vector3d(0, 0, 1.0 - slabH), new Vector3d(2, 2, 1.0));
            var top = MakeBox(new Vector3d(0, 0, 1.0), new Vector3d(2, 2, 1.0 + slabH));
            var tet = new DMesh3();
            int a = tet.AppendVertex(new Vector3d(0.2, 0.2, 1.0));
            int b = tet.AppendVertex(new Vector3d(1.8, 0.2, 1.0));
            int c = tet.AppendVertex(new Vector3d(1.0, 1.8, 1.0));
            int d = tet.AppendVertex(new Vector3d(0.2, 0.2, 1.0 + height));
            // Outward orientation (base normal -Z, top/side normals outward):
            tet.AppendTriangle(a, c, b); // base on z=1.0
            tet.AppendTriangle(a, b, d); // sliver side 1
            tet.AppendTriangle(b, c, d); // tilted roof
            tet.AppendTriangle(c, a, d); // sliver side 2
            return new[] { bottom, tet, top };
        }

        [Fact]
        public void Clause2_GuaranteedShared3DoubleFace_RefusesWhenAbsorbOffAndAbsorbsWhenOn()
        {
            // Base area = 1.28, cellMaxAbs = 1.8 (ulp(1.8) = 2^-52 = ulp1), exact thickness t = 2V/A ~= height / 3.
            // Use exact power-of-two slab thickness slabH = 2^-10 (slab volume = 2^-8 = 0.00390625, total = 2^-7 = 0.0078125).
            // At height = 10 * ulp1: t ~= 3.33 * ulp1 < 4 * ulp1 (absorbed! kills 4->2 mutant) AND V_tet ~= 9.47e-16 is
            // ~30x larger than the interval width (~3e-17) on V_slab = 2^-8, so per-material ExactMaterialVolumes
            // unambiguously distinguish which neighbor received the absorbed tet (B5).
            const double slabH = 1.0 / 1024.0;
            const double slabVol = 4.0 * slabH; // exact dyadic 1/256
            const double totalVol = 2.0 * slabVol; // exact dyadic 1/128
            double ulp1 = ExactInterval.Up(1.0) - 1.0;
            var sub4UlpInputs = MakeShared3TetrahedronFixture(10.0 * ulp1, slabH);

            // 1. AbsorbThinCells = false + StrictRounding = true MUST refuse with RoundingNotClean and non-empty 3D SharedThreeWitnesses.
            var pOffStrict = new ExactMeshPartition(sub4UlpInputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = false,
                StrictRounding = true
            };
            Assert.False(pOffStrict.Compute());
            Assert.Equal(PartitionStatus.RoundingNotClean, pOffStrict.Status);
            Assert.False(pOffStrict.RoundingClean);
            Assert.Null(pOffStrict.Complex);
            Assert.Empty(pOffStrict.MaterialIds);
            Assert.Empty(pOffStrict.ExactMaterialVolumes);
            Assert.Empty(pOffStrict.AbsorbedCells);
            Assert.NotEmpty(pOffStrict.SharedThreeWitnesses);
            foreach (var w in pOffStrict.SharedThreeWitnesses)
                AssertWitnessValid(w);

            // 2. AbsorbThinCells = false + StrictRounding = false returns Success with RoundingClean = false and identical witnesses.
            var pOffNonStrict = new ExactMeshPartition(sub4UlpInputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = false,
                StrictRounding = false
            };
            Assert.True(pOffNonStrict.Compute());
            Assert.False(pOffNonStrict.RoundingClean);
            Assert.NotNull(pOffNonStrict.Complex);
            Assert.Equal(pOffStrict.SharedThreeWitnesses.Count, pOffNonStrict.SharedThreeWitnesses.Count);

            // 3. AbsorbThinCells = true absorbs the <= 4-ulp thin cell into the exact rule-specified target across all three rules,
            //    verified by per-material ExactMaterialVolumes (B5: sending tet to wrong neighbor fails!).
            foreach (var rule in new[] { PartitionMaterialRule.LowestIndexWins, PartitionMaterialRule.HighestIndexWins, PartitionMaterialRule.ExactOccupancyMask }) {
                // Under HighestIndexWins, place tet last ([bottom, top, tet]) so tet (input 2) wins inside top and forms a distinct thin cell.
                var ruleInputs = rule == PartitionMaterialRule.HighestIndexWins
                    ? new[] { sub4UlpInputs[0], sub4UlpInputs[2], sub4UlpInputs[1] }
                    : sub4UlpInputs;
                var pOn = new ExactMeshPartition(ruleInputs) {
                    Rule = rule,
                    AbsorbThinCells = true,
                    StrictRounding = true
                };
                Assert.True(pOn.Compute(), $"Shared3Tet[{rule}] with AbsorbThinCells=true failed: {pOn.Error}");
                Assert.True(pOn.RoundingClean);
                Assert.Empty(pOn.SharedThreeWitnesses);
                Assert.NotEmpty(pOn.AbsorbedCells);
                Assert.Equal(pOn.AbsorbedCells.Count, pOn.AbsorbedCells.Distinct().Count());
                AuditComplexExactClean(pOn, out int d, out int c, out int s3, $"Shared3Tet[{rule}]");
                Assert.Equal(0, d);
                Assert.Equal(0, c);
                Assert.Equal(0, s3);

                if (rule == PartitionMaterialRule.LowestIndexWins) {
                    // Tet (mat 2) MUST be absorbed into mat 1 (bottom, lowest nonzero neighbor), NOT mat 3 (top).
                    Assert.Equal(new[] { 1, 3 }, pOn.MaterialIds);
                    var iv1 = pOn.ExactMaterialVolumes[1];
                    var iv3 = pOn.ExactMaterialVolumes[3];
                    Assert.True(iv1.Lo > slabVol, $"LowestIndexWins must absorb tet into mat 1 (>{slabVol:R}), got [{iv1.Lo:R},{iv1.Hi:R}]");
                    Assert.True(iv3.Hi < slabVol, $"LowestIndexWins must leave mat 3 (<{slabVol:R}), got [{iv3.Lo:R},{iv3.Hi:R}]");
                } else if (rule == PartitionMaterialRule.HighestIndexWins) {
                    // Tet (mat 3) MUST be absorbed into mat 2 (top, highest nonzero neighbor), leaving mat 1 at exact slabVol.
                    Assert.Equal(new[] { 1, 2 }, pOn.MaterialIds);
                    var iv1 = pOn.ExactMaterialVolumes[1];
                    var iv2 = pOn.ExactMaterialVolumes[2];
                    Assert.True(iv1.Lo <= slabVol && iv1.Hi >= slabVol,
                        $"HighestIndexWins must keep mat 1 at {slabVol:R}, got [{iv1.Lo:R},{iv1.Hi:R}]");
                    Assert.True(iv2.Lo <= slabVol && iv2.Hi >= slabVol,
                        $"HighestIndexWins must absorb tet into mat 2 ({slabVol:R}), got [{iv2.Lo:R},{iv2.Hi:R}]");
                } else if (rule == PartitionMaterialRule.ExactOccupancyMask) {
                    // Largest shared area absorbs tet into top (tilted roof + 2 vertical sides > flat base 1.28),
                    // keeping both surviving materials at exact slabVol.
                    Assert.Equal(2, pOn.MaterialIds.Length);
                    Assert.Equal(2, pOn.OccupancyMaskOfMaterial.Count);
                    foreach (int m in pOn.MaterialIds) {
                        var iv = pOn.ExactMaterialVolumes[m];
                        Assert.True(iv.Lo <= slabVol && iv.Hi >= slabVol,
                            $"ExactOccupancyMask largest-area absorption expected {slabVol:R} for mat {m}, got [{iv.Lo:R},{iv.Hi:R}]");
                    }
                }

                // ExactMaterialVolumes must also sum to enclose exact dyadic totalVol after absorption.
                double sumLo = 0, sumHi = 0;
                foreach (int m in pOn.MaterialIds) {
                    var iv = pOn.ExactMaterialVolumes[m];
                    sumLo = ExactInterval.Down(sumLo + iv.Lo);
                    sumHi = ExactInterval.Up(sumHi + iv.Hi);
                }
                Assert.True(sumLo <= totalVol && sumHi >= totalVol,
                    $"Post-absorption total volume [{sumLo:R},{sumHi:R}] must enclose exact dyadic {totalVol:R}");
            }

            // 4. Tight negative control strictly between 4*ulp and 64*ulp (B3: kills 4*ulp -> 64*ulp mutant!):
            //    At height = 30 * ulp1, exact thickness t ~= 10 * ulp(1.8) is strictly in (4*ulp, 64*ulp),
            //    while Stage 1 still contracts D -> A creating a genuine shared=3 double face -> MUST refuse!
            var between4And64Inputs = MakeShared3TetrahedronFixture(30.0 * ulp1, slabH);
            var pMid = new ExactMeshPartition(between4And64Inputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true
            };
            Assert.False(pMid.Compute());
            Assert.Equal(PartitionStatus.RoundingNotClean, pMid.Status);
            Assert.False(pMid.RoundingClean);
            Assert.Empty(pMid.AbsorbedCells);
            Assert.NotEmpty(pMid.SharedThreeWitnesses);
            foreach (var w in pMid.SharedThreeWitnesses)
                AssertWitnessValid(w);

            // 5. Coarse negative control at height = 1e-12 (~3.3e-13 >> 4*ulp) also refused with witnesses.
            var thickShared3Inputs = MakeShared3TetrahedronFixture(1e-12);
            var pThick = new ExactMeshPartition(thickShared3Inputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true
            };
            Assert.False(pThick.Compute());
            Assert.Equal(PartitionStatus.RoundingNotClean, pThick.Status);
            Assert.False(pThick.RoundingClean);
            Assert.Empty(pThick.AbsorbedCells);
            Assert.NotEmpty(pThick.SharedThreeWitnesses);
            foreach (var w in pThick.SharedThreeWitnesses)
                AssertWitnessValid(w);
        }

        [Fact]
        public void Clause2_ExteriorVoidNeverAbsorbed_EvenOnThinExposedTet()
        {
            // Regression test: an exposed 1-ulp tetrahedron sitting on a box in exterior void (no top box!)
            // creates a shared=3 double face between sheet (2, 1) and sheet (2, 0). The bounded positive-volume
            // thin tet cell (mat 2) may be absorbed into mat 1, while the unbounded exterior void cell (negative
            // signed divergence volume) must NEVER be absorbed (outer boundaries stay intact and volume encloses 4.0).
            double ulp1 = ExactInterval.Up(1.0) - 1.0;
            var full = MakeShared3TetrahedronFixture(ulp1);
            var exposedInputs = new[] { full[0], full[1] }; // bottom box (vol=4.0) + exposed 1-ulp tet in void

            var part = new ExactMeshPartition(exposedInputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true
            };
            Assert.True(part.Compute(), part.Error);
            Assert.True(part.RoundingClean);
            Assert.Equal(new[] { 1 }, part.MaterialIds);
            Assert.NotEmpty(part.AbsorbedCells);
            var iv1 = part.ExactMaterialVolumes[1];
            Assert.True(iv1.Lo > 3.9 && iv1.Hi < 4.1,
                $"Exterior void must not be absorbed; material 1 volume [{iv1.Lo:R},{iv1.Hi:R}] must stay near 4.0");
            DMesh3 m1 = part.ExtractMaterial(1);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(m1));
        }

        [Fact]
        public void Clause2_NegativeControl_RealThinLayer1e5_NeverSilentlyAbsorbed()
        {
            // Real material layer of thickness 1e-5 * maxCompDiag (>> 4 * ulp(2.0) ~= 1.78e-15):
            // AbsorbThinCells = true MUST NEVER silently absorb it!
            double thin = 1e-5;
            var inputs = new[] {
                MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1)),
                MakeBox(new Vector3d(0, 0, 1), new Vector3d(1, 1, 1 + thin)),
                MakeBox(new Vector3d(0, 0, 1 + thin), new Vector3d(1, 1, 2))
            };
            var part = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true
            };
            Assert.True(part.Compute(), part.Error);
            Assert.True(part.RoundingClean);
            Assert.Empty(part.AbsorbedCells);
            Assert.Equal(new[] { 1, 2, 3 }, part.MaterialIds);

            // Material 2's exact volume must enclose 1.0 * 1.0 * 1e-5 = 1e-5!
            var iv2 = part.ExactMaterialVolumes[2];
            Assert.True(iv2.Lo <= thin && thin <= iv2.Hi,
                $"Real 1e-5 thin layer volume [{iv2.Lo:R}, {iv2.Hi:R}] does not enclose {thin:R}");

            VerifyAgainstIndependentOracle("real_thin_1e5", inputs, part, MakeRuleEval(part.Rule, null, null));
        }

        [Fact]
        public void PolicyR2_FixesRawDoubleRoundingDefects()
        {
            // Compact multi-material fixture has genuine raw double rounding defects that Policy R2 resolves.
            var raw = rawDefectFixture.RawRef;
            Assert.Equal(PartitionStatus.Success, raw.Status);
            Assert.False(raw.RoundingClean); // must have raw rounding defects so Policy R2 is genuinely exercised!

            var safe = rawDefectFixture.SafeRef;
            Assert.Equal(PartitionStatus.Success, safe.Status);
            Assert.True(safe.RoundingClean);
            AuditComplexExactClean(safe, out int deg, out int cross, out int sh3, "PolicyR2_Safe");
            Assert.Equal(0, deg);
            Assert.Equal(0, cross);
            Assert.Equal(0, sh3);
            // Also verify 0.1 degree acute wedge is clean with SafeRounding=true.
            var wedge = MakeAcuteWedgeFixture(0.1);
            var safeWedge = new ExactMeshPartition(wedge) { SafeRounding = true, StrictRounding = true };
            Assert.True(safeWedge.Compute(), safeWedge.Error);
            Assert.True(safeWedge.RoundingClean);
            AuditComplexExactClean(safeWedge, out int wd, out int wc, out int ws, "PolicyR2_Wedge01");
            Assert.Equal(0, wd);
            Assert.Equal(0, wc);
            Assert.Equal(0, ws);
        }

        [Theory]
        [InlineData("rawdefect", "scale 2^-10")]
        [InlineData("rawdefect", "scale 2^10")]
        [InlineData("quad3", "rotated, scale 1e-3, utm")]
        [InlineData("wedge01", "scale 2^-10")]
        [InlineData("wedge01", "scale 2^10")]
        [InlineData("wedge01", "utm")]
        [InlineData("wedge01", "rotated, scale 1e-3, utm")]
        public void Clause1_PolicyR2_SimilarityInvariance_Pow2BitIdentical(string fixture, string similarityName)
        {
            // Exercises Policy R2 on fixtures with genuine raw rounding defects (rawdefect verified raw.RoundingClean == false)
            // across power-of-two scales (verifying bit-for-bit invariance) and UTM / rotated-mm-UTM frames.
            Similarity sim = Similarity.ByName(similarityName);
            DMesh3[] baseInputs = fixture == "rawdefect" ? MakeRawDefectPolicyR2Fixture()
                : (fixture == "quad3" ? Make4MatQuadSpheres(3) : MakeAcuteWedgeFixture(0.1));
            var xformed = baseInputs.Select(m => TransformMesh(m, sim)).ToArray();

            var part = new ExactMeshPartition(xformed) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(part.Compute(), $"{fixture}@{similarityName}: {part.Error}");
            Assert.True(part.RoundingClean);
            AuditComplexExactClean(part, out int deg, out int cross, out int sh3, $"{fixture}@{similarityName}");
            Assert.Equal(0, deg);
            Assert.Equal(0, cross);
            Assert.Equal(0, sh3);

            if (sim.IsExact) {
                ExactMeshPartition refPart;
                if (fixture == "rawdefect") {
                    Assert.Equal(PartitionStatus.Success, rawDefectFixture.RawRef.Status);
                    Assert.False(rawDefectFixture.RawRef.RoundingClean);
                    Assert.Equal(PartitionStatus.Success, rawDefectFixture.SafeRef.Status);
                    refPart = rawDefectFixture.SafeRef;
                } else {
                    refPart = new ExactMeshPartition(baseInputs) {
                        Rule = PartitionMaterialRule.LowestIndexWins,
                        SafeRounding = true,
                        StrictRounding = true
                    };
                    Assert.True(refPart.Compute(), refPart.Error);
                }
                Assert.Equal(refPart.MaterialIds, part.MaterialIds);
                Assert.Equal(refPart.Complex.VertexCount, part.Complex.VertexCount);
                Assert.Equal(refPart.Complex.TriangleCount, part.Complex.TriangleCount);
                double invScale = 1.0 / sim.Scale;
                for (int v = 0; v < refPart.Complex.MaxVertexID; ++v) {
                    if (!refPart.Complex.IsVertex(v)) continue;
                    Vector3d rv = refPart.Complex.GetVertex(v);
                    Vector3d sv = part.Complex.GetVertex(v) * invScale;
                    Assert.Equal(BitConverter.DoubleToInt64Bits(rv.x), BitConverter.DoubleToInt64Bits(sv.x));
                    Assert.Equal(BitConverter.DoubleToInt64Bits(rv.y), BitConverter.DoubleToInt64Bits(sv.y));
                    Assert.Equal(BitConverter.DoubleToInt64Bits(rv.z), BitConverter.DoubleToInt64Bits(sv.z));
                }
                for (int t = 0; t < refPart.Complex.MaxTriangleID; ++t) {
                    if (!refPart.Complex.IsTriangle(t)) continue;
                    Assert.Equal(refPart.Complex.GetTriangle(t), part.Complex.GetTriangle(t));
                    Assert.Equal(refPart.InterfaceMaterials[t], part.InterfaceMaterials[t]);
                }
            }
        }

        [Fact]
        public void EdgeCases_SelfIntersectingInconsistent_AreaMajorityProvenance_DegenerateAndSingleMesh()
        {
            // 1. SelfIntersectingInconsistent under OrientationModes.ByNesting (two intersecting shells in one mesh, one flipped).
            var siBox = MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2));
            var siBox2 = MakeBox(new Vector3d(1, 1, 1), new Vector3d(3, 3, 3));
            Index3i flipT = siBox2.GetTriangle(0);
            siBox2.RemoveTriangle(0);
            siBox2.AppendTriangle(flipT.a, flipT.c, flipT.b);
            MeshEditor.Append(siBox, siBox2);
            var pSi = new ExactMeshPartition(new[] { siBox }) { Orientation = ExactMeshBoolean.OrientationModes.ByNesting };
            Assert.False(pSi.Compute());
            Assert.Equal(PartitionStatus.SelfIntersectingInconsistent, pSi.Status);

            // 2. AreaMajority reorients a single flipped triangle on a closed-mod-2 box, and provenance.Reversed matches the original input!
            var flippedBox = MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2));
            Index3i origT0 = flippedBox.GetTriangle(0);
            flippedBox.RemoveTriangle(0);
            flippedBox.AppendTriangle(origT0.a, origT0.c, origT0.b);
            var pMaj = new ExactMeshPartition(new[] { flippedBox }) {
                Orientation = ExactMeshBoolean.OrientationModes.AreaMajority,
                TrackFaceProvenance = true
            };
            Assert.True(pMaj.Compute(), pMaj.Error);
            Assert.Equal(new[] { 1 }, pMaj.MaterialIds);
            bool sawReversedProvenance = false;
            foreach (int tid in pMaj.Complex.TriangleIndices()) {
                var prov = pMaj.ResultProvenance[tid];
                if (prov.Reversed) sawReversedProvenance = true;
                Index3i ct = pMaj.Complex.GetTriangle(tid);
                Vector3d cn = (pMaj.Complex.GetVertex(ct.b) - pMaj.Complex.GetVertex(ct.a))
                    .Cross(pMaj.Complex.GetVertex(ct.c) - pMaj.Complex.GetVertex(ct.a)).Normalized;
                Index3i st = flippedBox.GetTriangle(prov.SourceTriangle);
                Vector3d sn = (flippedBox.GetVertex(st.b) - flippedBox.GetVertex(st.a))
                    .Cross(flippedBox.GetVertex(st.c) - flippedBox.GetVertex(st.a)).Normalized;
                double dot = cn.Dot(sn);
                if (prov.Reversed) Assert.True(dot < -0.99);
                else Assert.True(dot > 0.99);
            }
            Assert.True(sawReversedProvenance, "AreaMajority reoriented triangle should report Reversed=true in provenance");

            // 3. Closed input containing zero-area collinear triangles (closed pair with opposite winding -> dropped cleanly by arrangement).
            var degBox = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1));
            int dv0 = degBox.AppendVertex(new Vector3d(0.5, 0.5, 0.5));
            int dv1 = degBox.AppendVertex(new Vector3d(0.6, 0.5, 0.5));
            int dv2 = degBox.AppendVertex(new Vector3d(0.7, 0.5, 0.5));
            degBox.AppendTriangle(dv0, dv1, dv2);
            degBox.AppendTriangle(dv0, dv2, dv1);
            var pDeg = new ExactMeshPartition(new[] { degBox });
            Assert.True(pDeg.Compute(), pDeg.Error);
            Assert.True(pDeg.RoundingClean);
            Assert.Equal(new[] { 1 }, pDeg.MaterialIds);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(pDeg.ExtractMaterial(1)));

            // 4. Single-mesh input, mixed empty + non-empty inputs, and RoundingMaxDisplacement = 0.
            var singleBox = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1));
            var pMixed = new ExactMeshPartition(new[] { new DMesh3(), singleBox }) {
                RoundingMaxDisplacement = 0.0
            };
            Assert.True(pMixed.Compute(), pMixed.Error);
            Assert.True(pMixed.RoundingClean);
            Assert.Equal(new[] { 2 }, pMixed.MaterialIds);
            var iv = pMixed.ExactMaterialVolumes[2];
            Assert.True(iv.Lo <= 1.0 && iv.Hi >= 1.0);
        }

        [Fact]
        public void Provenance_TracksValidSourceTrianglesAndOrientation()
        {
            var inputs = Make3MatOrthoBoxes();
            var part = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                TrackFaceProvenance = true
            };
            Assert.True(part.Compute(), part.Error);
            Assert.NotNull(part.ResultProvenance);
            Assert.Equal(part.Complex.MaxTriangleID, part.ResultProvenance.Length);

            foreach (int tid in part.Complex.TriangleIndices()) {
                var prov = part.ResultProvenance[tid];
                Assert.InRange(prov.MeshIndex, 0, inputs.Length - 1);
                DMesh3 srcMesh = inputs[prov.MeshIndex];
                Assert.True(srcMesh.IsTriangle(prov.SourceTriangle));

                // Geometric normal of Complex triangle must match (+/-) source triangle normal according to prov.Reversed!
                Index3i ct = part.Complex.GetTriangle(tid);
                Vector3d cn = (part.Complex.GetVertex(ct.b) - part.Complex.GetVertex(ct.a))
                    .Cross(part.Complex.GetVertex(ct.c) - part.Complex.GetVertex(ct.a)).Normalized;
                Index3i st = srcMesh.GetTriangle(prov.SourceTriangle);
                Vector3d sn = (srcMesh.GetVertex(st.b) - srcMesh.GetVertex(st.a))
                    .Cross(srcMesh.GetVertex(st.c) - srcMesh.GetVertex(st.a)).Normalized;
                double dot = cn.Dot(sn);
                if (prov.Reversed) Assert.True(dot < -0.99, $"tid {tid}: Reversed=true but dot={dot}");
                else Assert.True(dot > 0.99, $"tid {tid}: Reversed=false but dot={dot}");
            }
        }

        [Fact]
        public void OrientationModes_AndDuplicateInputs_MatchSpecContract()
        {
            // 1. Inside-out box under Refuse contributes w = -1 -> void (empty partition);
            //    under ByNesting an embedded inverted shell is reoriented outward, while a non-embedded
            //    (self-intersecting) consistently inverted solid fails with InconsistentOrientation (§3.4).
            var innerInv = MakeBox(new Vector3d(-1, -1, -1), new Vector3d(1, 1, 1));
            innerInv.ReverseOrientation();

            var refusePart = new ExactMeshPartition(new[] { innerInv }) { Orientation = ExactMeshBoolean.OrientationModes.Refuse };
            Assert.True(refusePart.Compute(), refusePart.Error);
            Assert.Equal(0, refusePart.Complex.TriangleCount);
            Assert.Empty(refusePart.MaterialIds);

            var nestingEmbeddedInv = new ExactMeshPartition(new[] { innerInv }) { Orientation = ExactMeshBoolean.OrientationModes.ByNesting };
            Assert.True(nestingEmbeddedInv.Compute(), nestingEmbeddedInv.Error);
            Assert.Equal(new[] { 1 }, nestingEmbeddedInv.MaterialIds);

            var nonEmbeddedInv = MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2));
            var nonEmbeddedInv2 = MakeBox(new Vector3d(1, 1, 1), new Vector3d(3, 3, 3));
            nonEmbeddedInv.ReverseOrientation();
            nonEmbeddedInv2.ReverseOrientation();
            MeshEditor.Append(nonEmbeddedInv, nonEmbeddedInv2);
            var nestingNonEmbeddedInv = new ExactMeshPartition(new[] { nonEmbeddedInv }) { Orientation = ExactMeshBoolean.OrientationModes.ByNesting };
            Assert.False(nestingNonEmbeddedInv.Compute());
            Assert.Equal(PartitionStatus.InconsistentOrientation, nestingNonEmbeddedInv.Status);

            // 2. Duplicate identical inputs (M0 == M1): LowestIndexWins -> mat 1; HighestIndexWins -> mat 2; ExactOccupancyMask -> (true, true).
            var b0 = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1));
            var b1 = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1));
            var pLow = new ExactMeshPartition(new[] { b0, b1 }) { Rule = PartitionMaterialRule.LowestIndexWins };
            Assert.True(pLow.Compute(), pLow.Error);
            Assert.Equal(new[] { 1 }, pLow.MaterialIds);

            var pHigh = new ExactMeshPartition(new[] { b0, b1 }) { Rule = PartitionMaterialRule.HighestIndexWins };
            Assert.True(pHigh.Compute(), pHigh.Error);
            Assert.Equal(new[] { 2 }, pHigh.MaterialIds);

            var pMask = new ExactMeshPartition(new[] { b0, b1 }) { Rule = PartitionMaterialRule.ExactOccupancyMask };
            Assert.True(pMask.Compute(), pMask.Error);
            Assert.Equal(new[] { 1 }, pMask.MaterialIds);
            Assert.Equal(new[] { true, true }, pMask.OccupancyMaskOfMaterial[1]);

            // 3. Empty (0-triangle) meshes succeed cleanly with empty Complex and RoundingClean=true.
            var pEmpty = new ExactMeshPartition(new[] { new DMesh3(), new DMesh3() });
            Assert.True(pEmpty.Compute(), pEmpty.Error);
            Assert.Equal(PartitionStatus.Success, pEmpty.Status);
            Assert.True(pEmpty.RoundingClean);
            Assert.Equal(0, pEmpty.Complex.TriangleCount);
            Assert.Empty(pEmpty.MaterialIds);
        }

        [Fact]
        public void FailureContracts_AllStatusCodesAndValidationGuards()
        {
            var valid = Make3MatOrthoBoxes();

            // Null / empty Inputs
            var pNull = new ExactMeshPartition((IReadOnlyList<DMesh3>)null);
            Assert.False(pNull.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pNull.Status);

            var pEmptyList = new ExactMeshPartition(Array.Empty<DMesh3>());
            Assert.False(pEmptyList.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pEmptyList.Status);

            // Null element
            var pNullElem = new ExactMeshPartition(new[] { valid[0], null });
            Assert.False(pNullElem.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pNullElem.Status);

            // Non-finite vertices: NaN, +Infinity, -Infinity
            foreach (double badCoord in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity }) {
                var badBox = MakeBox(Vector3d.Zero, Vector3d.One);
                badBox.SetVertex(0, new Vector3d(badCoord, 0, 0));
                var pBadV = new ExactMeshPartition(new[] { valid[0], badBox });
                Assert.False(pBadV.Compute());
                Assert.Equal(PartitionStatus.InvalidInput, pBadV.Status);
                Assert.Contains("non-finite", pBadV.Error);
            }

            // Invalid parameters: MaxPieces, RoundingMaxDisplacement (NaN, +Inf, -1), undefined Rule enum
            var pNegPieces = new ExactMeshPartition(valid) { MaxPieces = -1 };
            Assert.False(pNegPieces.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pNegPieces.Status);

            foreach (double badDisp in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1.0 }) {
                var pBadDisp = new ExactMeshPartition(valid) { RoundingMaxDisplacement = badDisp };
                Assert.False(pBadDisp.Compute());
                Assert.Equal(PartitionStatus.InvalidInput, pBadDisp.Status);
            }

            var pBadRule = new ExactMeshPartition(valid) { Rule = (PartitionMaterialRule)7 };
            Assert.False(pBadRule.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pBadRule.Status);

            // Custom without MaterialOf
            var pNoCb = new ExactMeshPartition(valid) { Rule = PartitionMaterialRule.Custom, MaterialOf = null };
            Assert.False(pNoCb.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pNoCb.Status);

            // Non-Custom with MaterialOf != null (§3.2 step 1: MaterialOf != null iff Rule == Custom)
            var pExtraCb = new ExactMeshPartition(valid) { Rule = PartitionMaterialRule.LowestIndexWins, MaterialOf = w => 0 };
            Assert.False(pExtraCb.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pExtraCb.Status);

            // Custom with MaterialOf(zeros) != 0 (kills hand mutant removing void validation!)
            var pNonZeroVoid = new ExactMeshPartition(valid) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = w => 1
            };
            Assert.False(pNonZeroVoid.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pNonZeroVoid.Status);

            // Custom returning negative material ID
            var pNegMat = new ExactMeshPartition(valid) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = w => w.Any(x => x > 0) ? -2 : 0
            };
            Assert.False(pNegMat.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, pNegMat.Status);

            // Open input -> OpenInput
            var openBox = MakeBox(Vector3d.Zero, Vector3d.One);
            openBox.RemoveTriangle(0);
            var pOpen = new ExactMeshPartition(new[] { valid[0], openBox });
            Assert.False(pOpen.Compute());
            Assert.Equal(PartitionStatus.OpenInput, pOpen.Status);

            // Inconsistent orientation (one flipped triangle on closed-mod-2 box) -> InconsistentOrientation
            var flippedTriBox = MakeBox(Vector3d.Zero, Vector3d.One);
            Index3i ft = flippedTriBox.GetTriangle(0);
            flippedTriBox.RemoveTriangle(0);
            flippedTriBox.AppendTriangle(ft.a, ft.c, ft.b);
            var pIncons = new ExactMeshPartition(new[] { flippedTriBox }) { Orientation = ExactMeshBoolean.OrientationModes.Refuse };
            Assert.False(pIncons.Compute());
            Assert.Equal(PartitionStatus.InconsistentOrientation, pIncons.Status);

            // BudgetExceeded
            var pBudget = new ExactMeshPartition(valid) { MaxPieces = 1 };
            Assert.False(pBudget.Compute());
            Assert.Equal(PartitionStatus.BudgetExceeded, pBudget.Status);

            // ExtractMaterial on non-Success / absent material returns empty DMesh3 safely.
            Assert.Equal(0, pBudget.ExtractMaterial(1).TriangleCount);
        }

        [Fact]
        public void Reuse_ClearsStaleOutputsAcrossSuccessesAndFailures()
        {
            // B4: reuse across witnesses (RoundingNotClean), absorbed cells, SafeRounding, Orientation, and open-input failure.
            double ulp1 = ExactInterval.Up(1.0) - 1.0;
            var shared3Inputs = MakeShared3TetrahedronFixture(ulp1);
            var orthoInputs = Make3MatOrthoBoxes();

            // 1. Run shared=3 fixture with AbsorbThinCells=false, StrictRounding=true -> populates SharedThreeWitnesses on failure.
            var part = new ExactMeshPartition(shared3Inputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = false,
                StrictRounding = true,
                TrackFaceProvenance = true
            };
            Assert.False(part.Compute());
            Assert.Equal(PartitionStatus.RoundingNotClean, part.Status);
            Assert.False(part.RoundingClean);
            Assert.NotEmpty(part.SharedThreeWitnesses);
            Assert.Empty(part.AbsorbedCells);
            Assert.Null(part.Complex);

            // 2. Reuse SAME instance with AbsorbThinCells=true -> witnesses MUST be cleared, AbsorbedCells populated, bit-identical to fresh!
            part.AbsorbThinCells = true;
            Assert.True(part.Compute(), part.Error);
            Assert.True(part.RoundingClean);
            Assert.Empty(part.SharedThreeWitnesses);
            Assert.NotEmpty(part.AbsorbedCells);

            var freshAbsorb = new ExactMeshPartition(shared3Inputs) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true,
                TrackFaceProvenance = true
            };
            Assert.True(freshAbsorb.Compute(), freshAbsorb.Error);
            AssertBitIdenticalPartitions(freshAbsorb, part);

            // 3. Toggle SafeRounding=false + StrictRounding=false on same instance -> RoundingClean becomes false, AbsorbedCells cleared!
            part.SafeRounding = false;
            part.StrictRounding = false;
            Assert.True(part.Compute(), part.Error);
            Assert.False(part.RoundingClean);
            Assert.Empty(part.AbsorbedCells);

            // 4. Populate witnesses again, then mutate input mesh 0 to be open -> OpenInput fail() MUST clear witnesses & AbsorbedCells!
            part.SafeRounding = true;
            part.StrictRounding = true;
            part.AbsorbThinCells = false;
            Assert.False(part.Compute());
            Assert.Equal(PartitionStatus.RoundingNotClean, part.Status);
            Assert.NotEmpty(part.SharedThreeWitnesses);

            Index3i savedTri = shared3Inputs[0].GetTriangle(0);
            shared3Inputs[0].RemoveTriangle(0);
            Assert.False(part.Compute());
            Assert.Equal(PartitionStatus.OpenInput, part.Status);
            Assert.False(part.RoundingClean);
            Assert.Empty(part.SharedThreeWitnesses);
            Assert.Empty(part.AbsorbedCells);

            // 5. Re-append triangle 0 flipped -> InconsistentOrientation under Refuse, then clean Success under AreaMajority!
            int flippedTid = shared3Inputs[0].AppendTriangle(savedTri.a, savedTri.c, savedTri.b);
            part.AbsorbThinCells = true;
            part.Orientation = ExactMeshBoolean.OrientationModes.Refuse;
            Assert.False(part.Compute());
            Assert.Equal(PartitionStatus.InconsistentOrientation, part.Status);
            Assert.False(part.RoundingClean);
            Assert.Empty(part.SharedThreeWitnesses);

            part.Orientation = ExactMeshBoolean.OrientationModes.AreaMajority;
            Assert.True(part.Compute(), part.Error);
            Assert.True(part.RoundingClean);
            Assert.Empty(part.SharedThreeWitnesses);
            Assert.NotEmpty(part.AbsorbedCells);

            // Restore triangle 0 to outward orientation and verify reuse matches freshAbsorb bit-for-bit.
            shared3Inputs[0].RemoveTriangle(flippedTid);
            shared3Inputs[0].AppendTriangle(savedTri.a, savedTri.b, savedTri.c);
            part.Orientation = ExactMeshBoolean.OrientationModes.Refuse;
            Assert.True(part.Compute(), part.Error);
            AssertBitIdenticalPartitions(freshAbsorb, part);

            // 5b. Populate witnesses again, then reuse into a cancelled run -> diagnostics & outputs must all clear!
            part.AbsorbThinCells = false;
            Assert.False(part.Compute());
            Assert.NotEmpty(part.SharedThreeWitnesses);
            using (var cts = new CancellationTokenSource()) {
                cts.Cancel();
                part.Cancellation = cts.Token;
                Assert.False(part.Compute());
                Assert.Equal(PartitionStatus.Cancelled, part.Status);
                Assert.False(part.RoundingClean);
                Assert.Null(part.Complex);
                Assert.Empty(part.SharedThreeWitnesses);
                Assert.Empty(part.AbsorbedCells);
                Assert.Empty(part.MaterialIds);
                Assert.Empty(part.ExactMaterialVolumes);
                Assert.Empty(part.OccupancyMaskOfMaterial);
                part.Cancellation = CancellationToken.None;
            }

            // 5c. Populate witnesses again, then clear all input triangles -> succeed_empty() relies on reset_state()
            //     having cleared SharedThreeWitnesses and AbsorbedCells!
            Assert.False(part.Compute());
            Assert.NotEmpty(part.SharedThreeWitnesses);
            foreach (var mesh in shared3Inputs)
                foreach (int tid in mesh.TriangleIndices().ToArray())
                    mesh.RemoveTriangle(tid);
            Assert.True(part.Compute(), part.Error);
            Assert.True(part.RoundingClean);
            Assert.Empty(part.SharedThreeWitnesses);
            Assert.Empty(part.AbsorbedCells);
            Assert.Empty(part.MaterialIds);

            // 6. Reuse on ortho boxes across ExactOccupancyMask -> InvalidInput -> HighestIndexWins (clears provenance & masks).
            var partOrtho = new ExactMeshPartition(orthoInputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                TrackFaceProvenance = true
            };
            Assert.True(partOrtho.Compute(), partOrtho.Error);
            Assert.True(partOrtho.RoundingClean);
            Assert.NotNull(partOrtho.ResultProvenance);
            Assert.NotEmpty(partOrtho.OccupancyMaskOfMaterial);

            partOrtho.Rule = PartitionMaterialRule.Custom;
            partOrtho.MaterialOf = w => 99;
            Assert.False(partOrtho.Compute());
            Assert.Equal(PartitionStatus.InvalidInput, partOrtho.Status);
            Assert.False(partOrtho.RoundingClean);
            Assert.Null(partOrtho.Complex);
            Assert.Null(partOrtho.InterfaceMaterials);
            Assert.Null(partOrtho.ResultProvenance);
            Assert.Empty(partOrtho.MaterialIds);
            Assert.Empty(partOrtho.ExactMaterialVolumes);
            Assert.Empty(partOrtho.OccupancyMaskOfMaterial);
            Assert.Empty(partOrtho.AbsorbedCells);
            Assert.Empty(partOrtho.SharedThreeWitnesses);

            partOrtho.Rule = PartitionMaterialRule.HighestIndexWins;
            partOrtho.MaterialOf = null;
            partOrtho.TrackFaceProvenance = false;
            Assert.True(partOrtho.Compute(), partOrtho.Error);
            Assert.Null(partOrtho.ResultProvenance);
            Assert.Empty(partOrtho.OccupancyMaskOfMaterial);

            var fresh = new ExactMeshPartition(orthoInputs) {
                Rule = PartitionMaterialRule.HighestIndexWins,
                TrackFaceProvenance = false
            };
            Assert.True(fresh.Compute(), fresh.Error);
            AssertBitIdenticalPartitions(fresh, partOrtho);
        }

        [Theory]
        [InlineData("ortho_low")]
        [InlineData("ortho_mask")]
        [InlineData("ortho_custom")]
        [InlineData("checkerboard")]
        [InlineData("quad_spheres")]
        public void Determinism_SerialEqualsParallel_AndRepeatedRuns(string name)
        {
            // Referenced by DeterministicApis.txt for ExactMeshPartition sorts and MaterialOf delegate invocations!
            DMesh3[] meshes;
            PartitionMaterialRule rule;
            Func<int[], int> cb = null;
            switch (name) {
                case "ortho_low":
                    meshes = Make3MatOrthoBoxes();
                    rule = PartitionMaterialRule.LowestIndexWins;
                    break;
                case "ortho_mask":
                    meshes = Make3MatOrthoBoxes();
                    rule = PartitionMaterialRule.ExactOccupancyMask;
                    break;
                case "ortho_custom":
                    meshes = Make3MatOrthoBoxes();
                    rule = PartitionMaterialRule.Custom;
                    cb = w => { int c = (w[0] > 0 ? 1 : 0) + (w[1] > 0 ? 1 : 0) + (w[2] > 0 ? 1 : 0); return c == 0 ? 0 : (c == 3 ? 7 : c); };
                    break;
                case "checkerboard":
                    meshes = MakeCheckerboardSelfContactFixture();
                    rule = PartitionMaterialRule.LowestIndexWins;
                    break;
                case "quad_spheres":
                    meshes = Make4MatQuadSpheres(3);
                    rule = PartitionMaterialRule.HighestIndexWins;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(name));
            }

            var pPar1 = new ExactMeshPartition(meshes) { Rule = rule, MaterialOf = cb, TrackFaceProvenance = true, ArrangementSingleShard = false };
            var pPar2 = new ExactMeshPartition(meshes) { Rule = rule, MaterialOf = cb, TrackFaceProvenance = true, ArrangementSingleShard = false };
            var pSer = new ExactMeshPartition(meshes) { Rule = rule, MaterialOf = cb, TrackFaceProvenance = true, ArrangementSingleShard = true };

            Assert.True(pPar1.Compute(), $"{name} par1: {pPar1.Error}");
            Assert.True(pPar2.Compute(), $"{name} par2: {pPar2.Error}");

            bool prevSerial = gParallel.SerialOnThisThread;
            gParallel.SerialOnThisThread = true;
            try {
                Assert.True(pSer.Compute(), $"{name} ser: {pSer.Error}");
            } finally {
                gParallel.SerialOnThisThread = prevSerial;
            }

            AssertBitIdenticalPartitions(pPar1, pPar2);
            AssertBitIdenticalPartitions(pPar1, pSer);
        }

        [Fact]
        public void Cancellation_StopsCleanly()
        {
            // Referenced by DeterministicApis.txt for ExactMeshPartition CancellationToken sites!
            var inputs = Make4MatQuadSpheres(3);

            // 1. Pre-cancelled token.
            using (var cts = new CancellationTokenSource()) {
                cts.Cancel();
                var p = new ExactMeshPartition(inputs) { Cancellation = cts.Token };
                Assert.False(p.Compute());
                Assert.Equal(PartitionStatus.Cancelled, p.Status);
                Assert.False(p.RoundingClean);
                Assert.Null(p.Complex);
                Assert.Empty(p.MaterialIds);
                Assert.Empty(p.ExactMaterialVolumes);
            }

            // 2. Cancellation triggered inside custom MaterialOf callback (mid-classification).
            int totalCalls = 0;
            var countRun = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = w => {
                    totalCalls++;
                    for (int m = 0; m < w.Length; ++m) if (w[m] > 0) return m + 1;
                    return 0;
                }
            };
            Assert.True(countRun.Compute(), countRun.Error);
            Assert.True(totalCalls > 2);

            using (var cts = new CancellationTokenSource()) {
                int calls = 0;
                var p = new ExactMeshPartition(inputs) {
                    Rule = PartitionMaterialRule.Custom,
                    Cancellation = cts.Token,
                    MaterialOf = w => {
                        if (++calls == 2) cts.Cancel();
                        for (int m = 0; m < w.Length; ++m) if (w[m] > 0) return m + 1;
                        return 0;
                    }
                };
                Assert.False(p.Compute());
                Assert.Equal(PartitionStatus.Cancelled, p.Status);
                Assert.False(p.RoundingClean);
                Assert.Null(p.Complex);
                Assert.Empty(p.MaterialIds);
                Assert.Empty(p.ExactMaterialVolumes);
            }

            // 3. Cancellation triggered on the very last MaterialOf call (fires right before / entering rounding pipeline).
            using (var cts = new CancellationTokenSource()) {
                int calls = 0;
                var p = new ExactMeshPartition(inputs) {
                    Rule = PartitionMaterialRule.Custom,
                    Cancellation = cts.Token,
                    MaterialOf = w => {
                        if (++calls == totalCalls) cts.Cancel();
                        for (int m = 0; m < w.Length; ++m) if (w[m] > 0) return m + 1;
                        return 0;
                    }
                };
                Assert.False(p.Compute());
                Assert.Equal(PartitionStatus.Cancelled, p.Status);
                Assert.Equal(totalCalls, calls);
                Assert.False(p.RoundingClean);
                Assert.Null(p.Complex);
                Assert.Empty(p.MaterialIds);
                Assert.Empty(p.ExactMaterialVolumes);
            }
        }

        [Fact]
        public void B1_InsideOutTinyTetTip_NeverReportedClean()
        {
            // Minimal repro from tier-L review (B1): flat tet tip just above a tilted box top rounds inside-out
            // without creating any crossing or degenerate triangle. Exact orientation audit MUST catch it!
            var rot = new Quaterniond(new Vector3d(-0.4112801700796736, -0.44284139037547204, 0.7967057955541391), 37.4566351400952);
            var boxB = new GridBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(3, 3, 1)), EdgeVertices = 2 }.Generate().MakeDMesh();
            MeshTransforms.Rotate(boxB, Vector3d.Zero, rot);
            MeshTransforms.Translate(boxB, new Vector3d(0.125, 0.25, -1));

            var P = new Vector3d(1.063783051644427, 0.11520864507639227, 0.44931627762301596);
            var Q0 = new Vector3d(1.2616597502820914, 0.3387979863807363, 0.47851591103421687);
            var Q1 = new Vector3d(0.7902790230357921, 0.17039325479155337, 0.33908830846168053);
            var Q2 = new Vector3d(1.1394103816157009, -0.16356530594327243, 0.5303446133723184);
            if (ExactPredicates.Orient3d(Q0, Q1, Q2, P) > 0) {
                Vector3d tmp = Q1; Q1 = Q2; Q2 = tmp;
            }
            var tetA = new DMesh3();
            int vp = tetA.AppendVertex(P);
            int v0 = tetA.AppendVertex(Q0);
            int v1 = tetA.AppendVertex(Q1);
            int v2 = tetA.AppendVertex(Q2);
            tetA.AppendTriangle(v0, v1, v2);
            tetA.AppendTriangle(v0, v2, vp);
            tetA.AppendTriangle(v2, v1, vp);
            tetA.AppendTriangle(v1, v0, vp);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(tetA));

            // 1. AbsorbThinCells=false, StrictRounding=true MUST refuse (never return inside-out as clean!).
            var pNoAbsorbStrict = new ExactMeshPartition(new[] { tetA, boxB }) {
                Rule = PartitionMaterialRule.HighestIndexWins,
                AbsorbThinCells = false,
                StrictRounding = true
            };
            Assert.False(pNoAbsorbStrict.Compute());
            Assert.Equal(PartitionStatus.RoundingNotClean, pNoAbsorbStrict.Status);
            Assert.False(pNoAbsorbStrict.RoundingClean);
            Assert.Null(pNoAbsorbStrict.Complex);

            // 2. AbsorbThinCells=false, StrictRounding=false returns Success with RoundingClean=false (honest!).
            var pNoAbsorbNonStrict = new ExactMeshPartition(new[] { tetA, boxB }) {
                Rule = PartitionMaterialRule.HighestIndexWins,
                AbsorbThinCells = false,
                StrictRounding = false
            };
            Assert.True(pNoAbsorbNonStrict.Compute());
            Assert.False(pNoAbsorbNonStrict.RoundingClean);

            // 3. Default AbsorbThinCells=true with StrictRounding=true MUST absorb the sub-4-ulp inverted tip cleanly
            //    (kills dropping step 2 inverted-shell candidates in try_absorb_thin_defect_cells!).
            var pDefaultStrict = new ExactMeshPartition(new[] { tetA, boxB }) {
                Rule = PartitionMaterialRule.HighestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true
            };
            Assert.True(pDefaultStrict.Compute(), $"B1 default absorb should succeed cleanly: {pDefaultStrict.Error}");
            Assert.True(pDefaultStrict.RoundingClean);
            Assert.NotEmpty(pDefaultStrict.AbsorbedCells);
            AuditComplexExactClean(pDefaultStrict, out int d, out int c, out int s3, "B1_TinyTetTip");
            Assert.Equal(0, d);
            Assert.Equal(0, c);
            Assert.Equal(0, s3);
            foreach (int m in pDefaultStrict.MaterialIds)
                Assert.Equal("", MeshRobustRepair.NotCleanReason(pDefaultStrict.ExtractMaterial(m)));
        }

        [Theory]
        [InlineData(199)]
        [InlineData(-199)]
        [InlineData(220)]
        [InlineData(-220)]
        public void B2_ScaleRange200Boundary_InRangeCleanAndOutOfRangeRefused(int exp2)
        {
            // B2: MeshRoundingRepair supports [2^-200, 2^200]. At 2^±199 shared=3 tet absorbs cleanly;
            // at 2^±220 Stage 1 reports OutsideRange and partition MUST refuse under StrictRounding=true
            // and report RoundingClean=false under StrictRounding=false (even for an axis-aligned clean fixture!).
            double ulp1 = ExactInterval.Up(1.0) - 1.0;
            double scale = ExactMeshBoolean.ldexp_exact(1.0, exp2);
            DMesh3[] scaled = MakeShared3TetrahedronFixture(ulp1).Select(m => {
                var c = new DMesh3(m);
                foreach (int vid in c.VertexIndices())
                    c.SetVertex(vid, c.GetVertex(vid) * scale);
                return c;
            }).ToArray();

            var pStrict = new ExactMeshPartition(scaled) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                AbsorbThinCells = true,
                StrictRounding = true
            };

            if (Math.Abs(exp2) <= 199) {
                Assert.True(pStrict.Compute(), $"2^{exp2} should be in range and clean: {pStrict.Error}");
                Assert.True(pStrict.RoundingClean);
                Assert.NotEmpty(pStrict.AbsorbedCells);
                AuditComplexExactClean(pStrict, out int d, out int c, out int s3, $"Scale_2^{exp2}");
                Assert.Equal(0, d);
                Assert.Equal(0, c);
                Assert.Equal(0, s3);
            } else {
                Assert.False(pStrict.Compute(), $"2^{exp2} outside [2^-200, 2^200] must be refused under StrictRounding=true");
                Assert.Equal(PartitionStatus.RoundingNotClean, pStrict.Status);
                Assert.False(pStrict.RoundingClean);
                Assert.Null(pStrict.Complex);
                Assert.Contains("range", pStrict.Error, StringComparison.OrdinalIgnoreCase);

                var pNonStrict = new ExactMeshPartition(scaled) {
                    Rule = PartitionMaterialRule.LowestIndexWins,
                    AbsorbThinCells = true,
                    StrictRounding = false
                };
                Assert.True(pNonStrict.Compute());
                Assert.False(pNonStrict.RoundingClean);

                // Axis-aligned dyadic boxes scaled by 2^±220 round with zero geometric defects; only the Stage 1
                // OutsideRange early return marks SafeRounding=true unclean (kills dropping the early return!).
                DMesh3[] cleanBoxes = new[] {
                    MakeBox(Vector3d.Zero, new Vector3d(2 * scale, 2 * scale, 2 * scale)),
                    MakeBox(new Vector3d(scale, scale, scale), new Vector3d(3 * scale, 3 * scale, 3 * scale))
                };
                var pCleanSafeStrict = new ExactMeshPartition(cleanBoxes) {
                    Rule = PartitionMaterialRule.LowestIndexWins,
                    SafeRounding = true,
                    StrictRounding = true
                };
                Assert.False(pCleanSafeStrict.Compute(), $"Axis-aligned 2^{exp2} must be refused under SafeRounding=true, StrictRounding=true");
                Assert.Equal(PartitionStatus.RoundingNotClean, pCleanSafeStrict.Status);
                Assert.False(pCleanSafeStrict.RoundingClean);
                Assert.Null(pCleanSafeStrict.Complex);
                Assert.Contains("range", pCleanSafeStrict.Error, StringComparison.OrdinalIgnoreCase);

                var pCleanSafeNonStrict = new ExactMeshPartition(cleanBoxes) {
                    Rule = PartitionMaterialRule.LowestIndexWins,
                    SafeRounding = true,
                    StrictRounding = false
                };
                Assert.True(pCleanSafeNonStrict.Compute());
                Assert.False(pCleanSafeNonStrict.RoundingClean);

                // Documented contract: SafeRounding=false skips Stage 1 (and its [2^-200, 2^200] range gate) while
                // still running exact global & orientation audits, so exact dyadic boxes succeed cleanly.
                var pCleanRaw = new ExactMeshPartition(cleanBoxes) {
                    Rule = PartitionMaterialRule.LowestIndexWins,
                    SafeRounding = false,
                    StrictRounding = true
                };
                Assert.True(pCleanRaw.Compute(), $"Axis-aligned 2^{exp2} with SafeRounding=false should succeed cleanly: {pCleanRaw.Error}");
                Assert.True(pCleanRaw.RoundingClean);
                AuditComplexExactClean(pCleanRaw, out int rd, out int rc, out int rs3, $"RawClean_2^{exp2}");
                Assert.Equal(0, rd);
                Assert.Equal(0, rc);
                Assert.Equal(0, rs3);
            }
        }

        [Fact]
        public void ThinCellAbsorbability_ZeroAndNegativeVolumeSignNeverAbsorbed()
        {
            // Kills volSign <= 0 -> volSign < 0 mutant: zero-volume and exterior/cavity (negative-volume)
            // cell groups must NEVER be absorbable regardless of thickness!
            double ulp1 = ExactInterval.Up(1.0) - 1.0;
            var tinyVol = new ExactInterval(ulp1 * 0.5, ulp1);
            var unitArea = new ExactInterval(1.0, 1.0);

            Assert.False(ExactMeshPartition.IsCellThicknessAbsorbable(0, tinyVol, unitArea, 1.0));
            Assert.False(ExactMeshPartition.IsCellThicknessAbsorbable(-1, tinyVol, unitArea, 1.0));
            Assert.True(ExactMeshPartition.IsCellThicknessAbsorbable(1, tinyVol, unitArea, 1.0));
            // Above 4*ulp(1): thickness = 2*3*ulp1 / 1 = 6*ulp1 > 4*ulp1 -> not absorbable.
            Assert.False(ExactMeshPartition.IsCellThicknessAbsorbable(1, new ExactInterval(3.0 * ulp1, 3.0 * ulp1), unitArea, 1.0));
            // Zero area lower bound -> cannot certify finite thickness.
            Assert.False(ExactMeshPartition.IsCellThicknessAbsorbable(1, tinyVol, new ExactInterval(0.0, 1.0), 1.0));
        }

        // Exact comparison of finite IEEE-754 double d against rational num/den * 2^pow2 (den > 0).
        // Returns -1 if d < exact, 0 if d == exact, +1 if d > exact.
        static int CompareDoubleToExactRationalPow2(double d, BigInteger num, BigInteger den, int pow2)
        {
            long bits = BitConverter.DoubleToInt64Bits(d);
            bool neg = bits < 0;
            int rawExp = (int)((bits >> 52) & 0x7FFL);
            long frac = bits & ((1L << 52) - 1);
            BigInteger m;
            int e;
            if (rawExp == 0) {
                if (frac == 0) {
                    m = BigInteger.Zero;
                    e = 0;
                } else {
                    m = new BigInteger(frac);
                    e = -1074;
                }
            } else {
                m = new BigInteger((1L << 52) | frac);
                e = rawExp - 1075;
            }
            if (neg) m = -m;

            // Compare m * 2^e against (num / den) * 2^pow2  <=>  m * den * 2^(e - pow2) vs num.
            int shift = e - pow2;
            BigInteger lhs = m * den;
            BigInteger rhs = num;
            if (shift > 0) lhs <<= shift;
            else if (shift < 0) rhs <<= -shift;
            return lhs.CompareTo(rhs);
        }

        [Fact]
        public void ExactMaterialVolumes_NonRepresentableRationalAndSubnormalScale_StrictlyEnclose()
        {
            // Kills removing ExactInterval.Down / ExactInterval.Up in enclose_rational AND scale_iv slow path!
            // Box A = [0,1]^3; integer-vertex prism B has slanted face 3x + y = 1 through (1,-2) and (-1,4),
            // creating exact implicit intersection vertices at (1/3, 0, 0) and (1/3, 0, 1).
            // Exact volumes: V(A \cap B) = 1/6 (double rounds DOWN) and V(A \setminus B) = 5/6 (double rounds UP).
            var boxA = MakeBox(Vector3d.Zero, Vector3d.One);
            var prismB = MakeTriangularPrism(
                new Vector2d(-1, -1), new Vector2d(1, -2), new Vector2d(-1, 4), -1.0, 2.0);

            // 1. Unit scale (exercises enclose_rational Down/Up on exact rational 1/3, volumes 1/6 and 5/6).
            var pUnit = new ExactMeshPartition(new[] { boxA, prismB }) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                StrictRounding = true
            };
            Assert.True(pUnit.Compute(), pUnit.Error);
            int matAB = pUnit.MaterialIds.Single(m => pUnit.OccupancyMaskOfMaterial[m][0] && pUnit.OccupancyMaskOfMaterial[m][1]);
            int matAOnly = pUnit.MaterialIds.Single(m => pUnit.OccupancyMaskOfMaterial[m][0] && !pUnit.OccupancyMaskOfMaterial[m][1]);
            var ivAB = pUnit.ExactMaterialVolumes[matAB];
            var ivAOnly = pUnit.ExactMaterialVolumes[matAOnly];
            Assert.True(CompareDoubleToExactRationalPow2(ivAB.Lo, 1, 6, 0) < 0, $"Unit V(A∩B).Lo={ivAB.Lo:R} must be < 1/6");
            Assert.True(CompareDoubleToExactRationalPow2(ivAB.Hi, 1, 6, 0) > 0, $"Unit V(A∩B).Hi={ivAB.Hi:R} must be > 1/6");
            Assert.True(CompareDoubleToExactRationalPow2(ivAOnly.Lo, 5, 6, 0) < 0, $"Unit V(A\\B).Lo={ivAOnly.Lo:R} must be < 5/6");
            Assert.True(CompareDoubleToExactRationalPow2(ivAOnly.Hi, 5, 6, 0) > 0, $"Unit V(A\\B).Hi={ivAOnly.Hi:R} must be > 5/6");

            // 2. Subnormal volume scale: coordinates scaled by 2^-345 => volumes are (1/6)*2^-1035 and (5/6)*2^-1035,
            //    both strictly subnormal doubles (< 2^-1022), hitting scale_iv's slow path Down/Up!
            const int coordExp = -345;
            double s = ExactMeshBoolean.ldexp_exact(1.0, coordExp);
            var scaledInputs = new[] { boxA, prismB }.Select(m => {
                var c = new DMesh3(m);
                foreach (int vid in c.VertexIndices())
                    c.SetVertex(vid, c.GetVertex(vid) * s);
                return c;
            }).ToArray();

            var pSub = new ExactMeshPartition(scaledInputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = false,
                StrictRounding = false
            };
            Assert.True(pSub.Compute(), pSub.Error);
            int sMatAB = pSub.MaterialIds.Single(m => pSub.OccupancyMaskOfMaterial[m][0] && pSub.OccupancyMaskOfMaterial[m][1]);
            int sMatAOnly = pSub.MaterialIds.Single(m => pSub.OccupancyMaskOfMaterial[m][0] && !pSub.OccupancyMaskOfMaterial[m][1]);
            var sIvAB = pSub.ExactMaterialVolumes[sMatAB];
            var sIvAOnly = pSub.ExactMaterialVolumes[sMatAOnly];
            Assert.True(sIvAB.Hi < 2.2250738585072014e-308, "Expected subnormal volume enclosure");
            Assert.True(CompareDoubleToExactRationalPow2(sIvAB.Lo, 1, 6, 3 * coordExp) < 0, $"Subnormal V(A∩B).Lo={sIvAB.Lo:R} must be < (1/6)*2^-1035");
            Assert.True(CompareDoubleToExactRationalPow2(sIvAB.Hi, 1, 6, 3 * coordExp) > 0, $"Subnormal V(A∩B).Hi={sIvAB.Hi:R} must be > (1/6)*2^-1035");
            Assert.True(CompareDoubleToExactRationalPow2(sIvAOnly.Lo, 5, 6, 3 * coordExp) < 0, $"Subnormal V(A\\B).Lo={sIvAOnly.Lo:R} must be < (5/6)*2^-1035");
            Assert.True(CompareDoubleToExactRationalPow2(sIvAOnly.Hi, 5, 6, 3 * coordExp) > 0, $"Subnormal V(A\\B).Hi={sIvAOnly.Hi:R} must be > (5/6)*2^-1035");

            // 3. Direct exact-BigInteger soundness checks on enclose_rational and scale_iv slow path (kills removing Down or Up directly,
            //    without later interval-division slack masking a 1-ulp error):
            //    - 1/3 rounds DOWN in binary64 => requires Up(x) so Hi > 1/3.
            //    - 5/6 rounds UP in binary64 => requires Down(x) so Lo < 5/6.
            ExactInterval rDown = ExactMeshPartition.enclose_rational(1, 3, 0);
            Assert.True(CompareDoubleToExactRationalPow2(rDown.Lo, 1, 3, 0) < 0, $"enclose_rational(1/3).Lo={rDown.Lo:R} must be < 1/3");
            Assert.True(CompareDoubleToExactRationalPow2(rDown.Hi, 1, 3, 0) > 0, $"enclose_rational(1/3).Hi={rDown.Hi:R} must be > 1/3");

            ExactInterval rUp = ExactMeshPartition.enclose_rational(5, 6, 0);
            Assert.True(CompareDoubleToExactRationalPow2(rUp.Lo, 5, 6, 0) < 0, $"enclose_rational(5/6).Lo={rUp.Lo:R} must be < 5/6");
            Assert.True(CompareDoubleToExactRationalPow2(rUp.Hi, 5, 6, 0) > 0, $"enclose_rational(5/6).Hi={rUp.Hi:R} must be > 5/6");

            //    - Subnormal scale_iv slow path: (1 + ulp1) * 2^-1023 rounds DOWN to 2^-1023 (requires Up),
            //      and (1 + 3*ulp1) * 2^-1024 rounds UP to (1 + 4*ulp1) * 2^-1024 (requires Down).
            double ulp1 = ExactInterval.Up(1.0) - 1.0;
            BigInteger mantDown = (BigInteger.One << 52) + 1; // (1 + 1*ulp1) = mantDown * 2^-52
            ExactInterval sDown = ExactMeshPartition.scale_iv(ExactInterval.Of(1.0 + ulp1), -1023);
            Assert.True(CompareDoubleToExactRationalPow2(sDown.Lo, mantDown, 1, -52 - 1023) < 0, $"scale_iv(down).Lo must be < exact");
            Assert.True(CompareDoubleToExactRationalPow2(sDown.Hi, mantDown, 1, -52 - 1023) > 0, $"scale_iv(down).Hi must be > exact");

            BigInteger mantUp = (BigInteger.One << 52) + 3; // (1 + 3*ulp1) = mantUp * 2^-52
            ExactInterval sUp = ExactMeshPartition.scale_iv(ExactInterval.Of(1.0 + 3.0 * ulp1), -1024);
            Assert.True(CompareDoubleToExactRationalPow2(sUp.Lo, mantUp, 1, -52 - 1024) < 0, $"scale_iv(up).Lo must be < exact");
            Assert.True(CompareDoubleToExactRationalPow2(sUp.Hi, mantUp, 1, -52 - 1024) > 0, $"scale_iv(up).Hi must be > exact");
        }

        static DMesh3 MakeTriangularPrism(Vector2d p0, Vector2d p1, Vector2d p2, double zMin, double zMax)
        {
            if (ExactPredicates.Orient2d(p0, p1, p2) < 0) {
                Vector2d tmp = p1; p1 = p2; p2 = tmp;
            }
            var m = new DMesh3();
            int b0 = m.AppendVertex(new Vector3d(p0.x, p0.y, zMin));
            int b1 = m.AppendVertex(new Vector3d(p1.x, p1.y, zMin));
            int b2 = m.AppendVertex(new Vector3d(p2.x, p2.y, zMin));
            int t0 = m.AppendVertex(new Vector3d(p0.x, p0.y, zMax));
            int t1 = m.AppendVertex(new Vector3d(p1.x, p1.y, zMax));
            int t2 = m.AppendVertex(new Vector3d(p2.x, p2.y, zMax));
            m.AppendTriangle(b0, b2, b1);
            m.AppendTriangle(t0, t1, t2);
            m.AppendTriangle(b0, b1, t1); m.AppendTriangle(b0, t1, t0);
            m.AppendTriangle(b1, b2, t2); m.AppendTriangle(b1, t2, t1);
            m.AppendTriangle(b2, b0, t0); m.AppendTriangle(b2, t0, t2);
            return m;
        }

        [Fact]
        public void CoplanarRegionClipping_FlatEdgeStack_NeverDoubleCountsWinding()
        {
            // Kills dropping `region_listed_before` in compute_back_winding!
            // Box A (EdgeVertices=2) stacked on / coinciding with subdivided box B (EdgeVertices=3, 8 triangles per face
            // sharing one RegionKey) yields representative pieces (frontW != null) whose coplanar stacks contain two
            // triangles of B's same RegionKey (centroid on B's flat internal grid edge). Dropping region_listed_before
            // double-counts B's crossing (producing w[1] == 2 or w[1] == -1).
            var gA = new GridBox3Generator { Box = new Box3d(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)), EdgeVertices = 2 }.Generate().MakeDMesh();
            var gB = new GridBox3Generator { Box = new Box3d(new Vector3d(0.5, 0.5, 1.5), new Vector3d(0.5, 0.5, 0.5)), EdgeVertices = 3 }.Generate().MakeDMesh();

            bool sawBadWinding = false;
            var pRc = new ExactMeshPartition(new[] { gA, gB }) {
                RegionClipping = true,
                Rule = PartitionMaterialRule.Custom,
                StrictRounding = true,
                MaterialOf = w => {
                    // If region_listed_before is dropped, w[1] is double-counted (< 0 or > 1)!
                    if (w[0] < 0 || w[0] > 1 || w[1] < 0 || w[1] > 1) {
                        sawBadWinding = true;
                        return 99;
                    }
                    return (w[0] > 0 ? 1 : 0) + (w[1] > 0 ? 2 : 0);
                }
            };
            Assert.True(pRc.Compute(), pRc.Error);
            Assert.True(pRc.RoundingClean);
            Assert.False(sawBadWinding, "Coplanar stack double-counted a RegionClipping region");
            Assert.Equal(new[] { 1, 2 }, pRc.MaterialIds);
            Assert.True(pRc.ExactMaterialVolumes[1].Lo <= 1.0 && pRc.ExactMaterialVolumes[1].Hi >= 1.0);
            Assert.True(pRc.ExactMaterialVolumes[2].Lo <= 1.0 && pRc.ExactMaterialVolumes[2].Hi >= 1.0);
            AuditComplexExactClean(pRc, out int d, out int c, out int s3, "CoplanarRegionClipping");
            Assert.Equal(0, d);
            Assert.Equal(0, c);
            Assert.Equal(0, s3);
        }

        [Fact]
        public void ExtractMaterial_SelfContactPinchedEdgeAndCheckerboard_ClosedAndManifold()
        {
            // 1. 3D checkerboard with a pinch vertex (two cubes of material 1 touching ONLY at corner (1,1,1))
            //    and two cubes of material 2 touching at (1,1,1): extracted materials must be closed & manifold.
            var c1a = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1));
            var c1b = MakeBox(new Vector3d(1, 1, 1), new Vector3d(2, 2, 2));
            var c2a = MakeBox(new Vector3d(1, 0, 0), new Vector3d(2, 1, 1));
            var c2b = MakeBox(new Vector3d(0, 1, 1), new Vector3d(1, 2, 2));
            var pPinch = new ExactMeshPartition(new[] { c1a, c1b, c2a, c2b }) {
                Rule = PartitionMaterialRule.Custom,
                StrictRounding = true,
                MaterialOf = w => {
                    if (w[0] > 0 || w[1] > 0) return 1;
                    if (w[2] > 0 || w[3] > 0) return 2;
                    return 0;
                }
            };
            Assert.True(pPinch.Compute(), pPinch.Error);
            Assert.True(pPinch.RoundingClean);
            foreach (int m in pPinch.MaterialIds) {
                DMesh3 ex = pPinch.ExtractMaterial(m);
                Assert.True(ex.IsClosed());
                Assert.Empty(MeshIterators.BowtieVertices(ex));
                Assert.Equal("", MeshRobustRepair.NotCleanReason(ex, checkSelfIntersections: false));
            }

            // 2. Pinched-edge bridge solid: two cubes of material 1 touching along edge (1,1,0)-(1,1,1) AND
            //    reconnected around both endpoints via top and bottom slabs so distinct pairs share the same
            //    vertex IDs at both endpoints (exercises pair_nonmanifold_rounded_edge + midpoint splitAt!).
            var m1a = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1));
            var m1b = MakeBox(new Vector3d(1, 1, 0), new Vector3d(2, 2, 1));
            var topSlab = MakeBox(new Vector3d(0, 0, 1), new Vector3d(2, 2, 2));
            var botSlab = MakeBox(new Vector3d(0, 0, -1), new Vector3d(2, 2, 0));
            var filler = MakeBox(new Vector3d(1, 0, 0), new Vector3d(2, 1, 1));
            var pBridge = new ExactMeshPartition(new[] { m1a, m1b, topSlab, botSlab, filler }) {
                Rule = PartitionMaterialRule.Custom,
                StrictRounding = true,
                MaterialOf = w => {
                    if (w[0] > 0 || w[1] > 0 || w[2] > 0 || w[3] > 0) return 1;
                    if (w[4] > 0) return 2;
                    return 0;
                }
            };
            Assert.True(pBridge.Compute(), pBridge.Error);
            Assert.True(pBridge.RoundingClean);
            foreach (int m in pBridge.MaterialIds) {
                DMesh3 ex = pBridge.ExtractMaterial(m);
                Assert.True(ex.IsClosed(), $"Pinched-edge bridge mat {m} must be closed");
                Assert.Empty(MeshIterators.BowtieVertices(ex));
                Assert.Equal("", MeshRobustRepair.NotCleanReason(ex, checkSelfIntersections: false));
            }
        }

        static DMesh3 MakeExactBox2078(Vector3d min, Vector3d max)
        {
            var m = new DMesh3();
            m.AppendVertex(new Vector3d(min.x, min.y, min.z));
            m.AppendVertex(new Vector3d(max.x, min.y, min.z));
            m.AppendVertex(new Vector3d(max.x, max.y, min.z));
            m.AppendVertex(new Vector3d(min.x, max.y, min.z));
            m.AppendVertex(new Vector3d(min.x, min.y, max.z));
            m.AppendVertex(new Vector3d(max.x, min.y, max.z));
            m.AppendVertex(new Vector3d(max.x, max.y, max.z));
            m.AppendVertex(new Vector3d(min.x, max.y, max.z));
            m.AppendTriangle(0, 3, 2); m.AppendTriangle(0, 2, 1);
            m.AppendTriangle(4, 5, 6); m.AppendTriangle(4, 6, 7);
            m.AppendTriangle(0, 1, 5); m.AppendTriangle(0, 5, 4);
            m.AppendTriangle(3, 7, 6); m.AppendTriangle(3, 6, 2);
            m.AppendTriangle(0, 4, 7); m.AppendTriangle(0, 7, 3);
            m.AppendTriangle(1, 2, 6); m.AppendTriangle(1, 6, 5);
            return m;
        }

        static void RotateTranslate2078(DMesh3 m, Vector3d t, double rx, double ry)
        {
            double cx = Math.Cos(rx), sx = Math.Sin(rx), cy = Math.Cos(ry), sy = Math.Sin(ry);
            foreach (int v in m.VertexIndices()) {
                var p = m.GetVertex(v);
                m.SetVertex(v, new Vector3d(
                    cy * p.x + sy * sx * p.y + sy * cx * p.z + t.x,
                    cx * p.y - sx * p.z + t.y,
                    -sy * p.x + cy * sx * p.y + cy * cx * p.z + t.z));
            }
        }

        static DMesh3[] BuildIssue2078SlabScene()
        {
            var g = new double[] {
                0.84999410186428292, -0.036891726980401079, 0.77679026274792395,
                0.010555114313287248, -0.0017164115336334405, -0.018904612119730848
            };
            var off = new Vector3d(500000.0, 5712043.5, 100.0);
            var boxA = MakeExactBox2078(Vector3d.Zero, new Vector3d(1, 1, 1));
            var boxB = MakeExactBox2078(new Vector3d(-0.2, -0.2, 0.0), new Vector3d(1.2, 1.2, 0.5));
            var boxC = MakeExactBox2078(new Vector3d(-0.1, -0.1, 0.0), new Vector3d(1.1, 1.1, 0.5));
            RotateTranslate2078(boxB, new Vector3d(0, 0, g[2]), g[3], g[4]);
            RotateTranslate2078(boxC, new Vector3d(g[0] * 0.1, g[1] * 0.1, g[2] + g[5]), g[3] * 0.5, g[4] * 0.5);
            foreach (var m in new[] { boxA, boxB, boxC })
                foreach (int v in m.VertexIndices())
                    m.SetVertex(v, m.GetVertex(v) + off);
            return new[] { boxA, boxB, boxC };
        }

        static ulong HashComplex2078(NTMesh3 c)
        {
            ulong h = 14695981039346656037UL;
            void Mix(long v)
            {
                h ^= (ulong)v;
                h *= 1099511628211UL;
            }
            Mix(c.VertexCount);
            Mix(c.TriangleCount);
            for (int vid = 0; vid < c.MaxVertexID; ++vid) {
                if (!c.IsVertex(vid)) continue;
                var p = c.GetVertex(vid);
                Mix(BitConverter.DoubleToInt64Bits(p.x));
                Mix(BitConverter.DoubleToInt64Bits(p.y));
                Mix(BitConverter.DoubleToInt64Bits(p.z));
            }
            for (int tid = 0; tid < c.MaxTriangleID; ++tid) {
                if (!c.IsTriangle(tid)) continue;
                var t = c.GetTriangle(tid);
                Mix(t.a); Mix(t.b); Mix(t.c);
            }
            return h;
        }

        [Fact]
        public void Issue2078_ThreeBoxUtmSlab_BoundedCandidatesPhaseTimingsAndBitIdenticalComplex()
        {
            var p = new ExactMeshPartition(BuildIssue2078SlabScene()) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true
            };
            Assert.True(p.Compute(), p.Error);
            Assert.Equal(PartitionStatus.Success, p.Status);
            Assert.False(p.RoundingClean);
            Assert.Single(p.SharedThreeWitnesses);
            Assert.Empty(p.AbsorbedCells);
            Assert.Equal(54, p.Complex.VertexCount);
            Assert.Equal(156, p.Complex.TriangleCount);

            // Rounding phases must be reported in PhaseMilliseconds.
            Assert.True(p.PhaseMilliseconds.ContainsKey("stage1"));
            Assert.True(p.PhaseMilliseconds.ContainsKey("audit"));
            Assert.True(p.PhaseMilliseconds.ContainsKey("policy_r2"));
            Assert.True(p.PhaseMilliseconds.ContainsKey("absorption"));
            Assert.True(p.PhaseMilliseconds["stage1"] >= 0);
            Assert.True(p.PhaseMilliseconds["audit"] >= 0);
            Assert.True(p.PhaseMilliseconds["policy_r2"] >= 0);
            Assert.True(p.PhaseMilliseconds["absorption"] >= 0);

            // Policy R2 candidate work must be reported and bounded (down from 1,528 on master).
            Assert.True(p.Counts.TryGetValue("partition_r2_candidates", out long cands));
            Assert.True(cands > 0 && cands <= 26 * 5 * 4, $"Expected 0 < partition_r2_candidates <= 520, got {cands}");
            Assert.True(p.Counts.TryGetValue("partition_r2_work_cap_hits", out long capHits));
            Assert.Equal(0L, capHits);

            // Result complex must stay bit-for-bit identical to origin/master (8199934c).
            for (int vid = 0; vid < p.Complex.MaxVertexID; ++vid) {
                if (!p.Complex.IsVertex(vid)) continue;
                var v = p.Complex.GetVertex(vid);
                Assert.True(!double.IsNaN(v.x) && !double.IsInfinity(v.x));
                Assert.True(!double.IsNaN(v.y) && !double.IsInfinity(v.y));
                Assert.True(!double.IsNaN(v.z) && !double.IsInfinity(v.z));
            }
            Assert.Equal(0xa593c76c24fe8217UL, HashComplex2078(p.Complex));

            // SafeRounding = false must still report the rounding phase keys with 0 R2 candidates and 0 policy_r2 ms.
            var pUnsafe = new ExactMeshPartition(BuildIssue2078SlabScene()) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = false,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true
            };
            Assert.True(pUnsafe.Compute(), pUnsafe.Error);
            Assert.Equal(0L, pUnsafe.PhaseMilliseconds["policy_r2"]);
            Assert.True(pUnsafe.PhaseMilliseconds["stage1"] >= 0);
            Assert.True(pUnsafe.PhaseMilliseconds["audit"] >= 0);
            Assert.Equal(0L, pUnsafe.PhaseMilliseconds["absorption"]);
            Assert.Equal(0L, pUnsafe.Counts["partition_r2_candidates"]);
            Assert.Equal(0L, pUnsafe.Counts["partition_r2_work_cap_hits"]);
        }

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Issue2078_ThreeBoxUtmSlab_SimilarityAll_InvarianceAndPow2BitIdentical(string similarityName)
        {
            Similarity sim = Similarity.ByName(similarityName);
            var baseInputs = BuildIssue2078SlabScene();
            var xformed = baseInputs.Select(m => TransformMesh(m, sim)).ToArray();

            var part = new ExactMeshPartition(xformed) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true
            };
            Assert.True(part.Compute(), $"{similarityName}: {part.Error}");
            Assert.Equal(PartitionStatus.Success, part.Status);
            Assert.True(part.PhaseMilliseconds.ContainsKey("stage1"));
            Assert.True(part.PhaseMilliseconds.ContainsKey("audit"));
            Assert.True(part.PhaseMilliseconds.ContainsKey("policy_r2"));
            Assert.True(part.PhaseMilliseconds.ContainsKey("absorption"));
            Assert.True(part.Counts.ContainsKey("partition_r2_candidates"));
            Assert.True(part.Counts.ContainsKey("partition_r2_work_cap_hits"));
            for (int vid = 0; vid < part.Complex.MaxVertexID; ++vid) {
                if (!part.Complex.IsVertex(vid)) continue;
                var v = part.Complex.GetVertex(vid);
                Assert.True(!double.IsNaN(v.x) && !double.IsInfinity(v.x));
                Assert.True(!double.IsNaN(v.y) && !double.IsInfinity(v.y));
                Assert.True(!double.IsNaN(v.z) && !double.IsInfinity(v.z));
            }

            if (sim.IsExact) {
                var refPart = new ExactMeshPartition(baseInputs) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = true,
                    StrictRounding = false,
                    AbsorbThinCells = true,
                    SimplifyFlatRegions = true
                };
                Assert.True(refPart.Compute(), refPart.Error);
                Assert.Equal(refPart.RoundingClean, part.RoundingClean);
                Assert.Equal(refPart.SharedThreeWitnesses.Count, part.SharedThreeWitnesses.Count);
                Assert.Equal(refPart.Counts["partition_r2_candidates"], part.Counts["partition_r2_candidates"]);
                Assert.Equal(refPart.Counts["partition_r2_work_cap_hits"], part.Counts["partition_r2_work_cap_hits"]);
                AssertBitIdenticalScaled(refPart, part, 1.0 / sim.Scale);
            }
        }

        [Fact]
        public void Issue2078_ThreeBoxUtmSlab_Reuse_ResetsCountsAndMatchesFreshBitForBit()
        {
            var inputs = BuildIssue2078SlabScene();
            var reused = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true
            };
            Assert.True(reused.Compute(), reused.Error);
            long firstCands = reused.Counts["partition_r2_candidates"];
            Assert.True(firstCands > 0 && firstCands <= 520);

            // Second run with SafeRounding disabled, then third run back to true: no stale accumulation.
            reused.SafeRounding = false;
            Assert.True(reused.Compute(), reused.Error);
            Assert.Equal(0L, reused.Counts["partition_r2_candidates"]);

            reused.SafeRounding = true;
            Assert.True(reused.Compute(), reused.Error);
            Assert.Equal(firstCands, reused.Counts["partition_r2_candidates"]);
            Assert.Equal(0L, reused.Counts["partition_r2_work_cap_hits"]);

            var fresh = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true
            };
            Assert.True(fresh.Compute(), fresh.Error);
            Assert.Equal(fresh.Counts["partition_r2_candidates"], reused.Counts["partition_r2_candidates"]);
            AssertBitIdenticalPartitions(fresh, reused);
        }


        static DMesh3 MakeExactBox(Vector3d min, Vector3d max)
        {
            var m = new DMesh3();
            m.AppendVertex(new Vector3d(min.x, min.y, min.z));
            m.AppendVertex(new Vector3d(max.x, min.y, min.z));
            m.AppendVertex(new Vector3d(max.x, max.y, min.z));
            m.AppendVertex(new Vector3d(min.x, max.y, min.z));
            m.AppendVertex(new Vector3d(min.x, min.y, max.z));
            m.AppendVertex(new Vector3d(max.x, min.y, max.z));
            m.AppendVertex(new Vector3d(max.x, max.y, max.z));
            m.AppendVertex(new Vector3d(min.x, max.y, max.z));
            m.AppendTriangle(0, 3, 2); m.AppendTriangle(0, 2, 1);
            m.AppendTriangle(4, 5, 6); m.AppendTriangle(4, 6, 7);
            m.AppendTriangle(0, 1, 5); m.AppendTriangle(0, 5, 4);
            m.AppendTriangle(3, 7, 6); m.AppendTriangle(3, 6, 2);
            m.AppendTriangle(0, 4, 7); m.AppendTriangle(0, 7, 3);
            m.AppendTriangle(1, 2, 6); m.AppendTriangle(1, 6, 5);
            return m;
        }

        static DMesh3[] BuildIssue2077SlabScene(double[] g)
        {
            var off = new Vector3d(500000.0, 5712043.5, 100.0); // ulp(y) = 9.3132e-10
            var boxA = MakeExactBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            var boxB = MakeExactBox(new Vector3d(-0.2, -0.2, 0.0), new Vector3d(1.2, 1.2, 0.5));
            var boxC = MakeExactBox(new Vector3d(-0.1, -0.1, 0.0), new Vector3d(1.1, 1.1, 0.5));
            static void RotateTranslate(DMesh3 m, Vector3d t, double rx, double ry)
            {
                double cx = Math.Cos(rx), sx = Math.Sin(rx), cy = Math.Cos(ry), sy = Math.Sin(ry);
                foreach (int v in m.VertexIndices()) {
                    Vector3d p = m.GetVertex(v);
                    m.SetVertex(v, new Vector3d(
                        cy * p.x + sy * sx * p.y + sy * cx * p.z + t.x,
                        cx * p.y - sx * p.z + t.y,
                        -sy * p.x + cy * sx * p.y + cy * cx * p.z + t.z));
                }
            }
            RotateTranslate(boxB, new Vector3d(0, 0, g[2]), g[3], g[4]);
            RotateTranslate(boxC, new Vector3d(g[0] * 0.1, g[1] * 0.1, g[2] + g[5]), g[3] * 0.5, g[4] * 0.5);
            foreach (var m in new[] { boxA, boxB, boxC })
                foreach (int v in m.VertexIndices())
                    m.SetVertex(v, m.GetVertex(v) + off);
            return new[] { boxA, boxB, boxC };
        }

        static DMesh3[] BuildIssue2077DegenerateOnlyWafer(int thicknessUlps)
        {
            const double y0 = 5712043.5;
            double ulp = ExactInterval.Up(y0) - y0;
            double dy = thicknessUlps * ulp;
            const double big = 100.0;
            const double w = 1e-3;
            var boxA = MakeExactBox(new Vector3d(500000.0, y0 - big, 100.0), new Vector3d(500000.0 + big, y0, 100.0 + big));
            var boxB = MakeExactBox(new Vector3d(500001.0, y0 - dy, 101.0), new Vector3d(500001.0 + w, y0 + 1.0, 101.0 + w));
            return new[] { boxA, boxB };
        }

        // Policy R2 on the 3-box UTM slab takes ~3.9 s solo until #2078 bounds R2 candidate work.
        [Fact]
        [Trait("Category", "Slow")]
        public void Issue2077_SubUlpDegenerateSlab_ResolvesCleanly_AndConservesExactVolume()
        {
            var g = new double[] { 0, 0, 0.5, 1e-9, 0, 1e-9 };
            DMesh3[] inputs = BuildIssue2077SlabScene(g);

            // Reference pre-absorption exact volume sum via SafeRounding=false, AbsorbThinCells=false.
            var pRaw = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = false,
                StrictRounding = false,
                AbsorbThinCells = false,
                SimplifyFlatRegions = true
            };
            Assert.True(pRaw.Compute(), pRaw.Error);
            Assert.False(pRaw.RoundingClean);
            Assert.Empty(pRaw.AbsorbedCells);
            double preLo = 0, preHi = 0;
            foreach (var kv in pRaw.ExactMaterialVolumes) {
                preLo += kv.Value.Lo;
                preHi += kv.Value.Hi;
            }
            Assert.True(preLo > 1.47 && preHi < 1.49);

            // Narrowed SafeRounding gate (#2091 review #3): SafeRounding=false with AbsorbThinCells=true
            // preserves pre-#2077 absorption on shared=3 / inverted-shell defects (only degen/crossing seeding requires SafeRounding).
            var pRawInvertedAbsorb = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = false,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true
            };
            Assert.True(pRawInvertedAbsorb.Compute(), pRawInvertedAbsorb.Error);
            Assert.NotEmpty(pRawInvertedAbsorb.AbsorbedCells);

            // With SafeRounding = true and AbsorbThinCells = true (default), StrictRounding = true must succeed
            // with every extracted material closed, 2-manifold, and clean (fails on master: RoundingNotClean).
            var pOn = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true
            };
            Assert.True(pOn.Compute(), pOn.Error);
            Assert.Equal(PartitionStatus.Success, pOn.Status);
            Assert.True(pOn.RoundingClean);
            Assert.Empty(pOn.SharedThreeWitnesses);
            Assert.NotEmpty(pOn.AbsorbedCells);
            Assert.Equal(pOn.AbsorbedCells.Count, pOn.AbsorbedCells.Distinct().Count());

            double postLo = 0, postHi = 0;
            foreach (int m in pOn.MaterialIds) {
                DMesh3 ex = pOn.ExtractMaterial(m);
                Assert.True(ex.TriangleCount > 0, $"Mat {m} must be non-empty");
                Assert.True(ex.IsClosed(), $"Mat {m} must be closed");
                Assert.Empty(MeshIterators.BowtieVertices(ex));
                Assert.Equal("", MeshRobustRepair.NotCleanReason(ex, checkSelfIntersections: true));
                var iv = pOn.ExactMaterialVolumes[m];
                Assert.True(iv.Lo > 0 && iv.Lo <= iv.Hi);
                postLo += iv.Lo;
                postHi += iv.Hi;
            }
            double slack = 1e-13 * Math.Max(1.0, Math.Max(preHi, postHi));
            Assert.True(postLo <= preHi + slack && preLo <= postHi + slack,
                $"Volume sum mismatch: pre=[{preLo:G17},{preHi:G17}], post=[{postLo:G17},{postHi:G17}]");
        }

        [Fact]
        public void Issue2077_DegenerateOnlySubUlpWafer_AbsorbsViaDefectSheetGate_AndRefusesAbove4Ulp()
        {
            // Positive cases (1 ulp and 3 ulp <= 4 ulp): only degenerate sidewalls exist (zero shared=3, zero inverted shells).
            // Directly kills removing Step 3 from try_absorb_thin_defect_cells or skipping degenerate defect boxes.
            foreach (int k in new[] { 1, 3 }) {
                DMesh3[] inputs = BuildIssue2077DegenerateOnlyWafer(k);

                var pOff = new ExactMeshPartition(inputs) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = true,
                    StrictRounding = false,
                    AbsorbThinCells = false,
                    RoundingMaxDisplacement = 0.0
                };
                Assert.True(pOff.Compute(), pOff.Error);
                Assert.False(pOff.RoundingClean);
                Assert.Empty(pOff.SharedThreeWitnesses);
                Assert.False(pOff.Counts.TryGetValue("partition_inverted_shells", out long invOff) && invOff > 0);
                Assert.Empty(pOff.AbsorbedCells);
                double preLo = 0, preHi = 0;
                foreach (var kv in pOff.ExactMaterialVolumes) {
                    preLo += kv.Value.Lo;
                    preHi += kv.Value.Hi;
                }

                // With AbsorbThinCells = true and StrictRounding = true, the sub-4-ulp cell is absorbed cleanly.
                var pOn = new ExactMeshPartition(inputs) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = true,
                    StrictRounding = true,
                    AbsorbThinCells = true,
                    RoundingMaxDisplacement = 0.0
                };
                Assert.True(pOn.Compute(), $"k={k} ulp wafer failed: {pOn.Error}");
                Assert.Equal(PartitionStatus.Success, pOn.Status);
                Assert.True(pOn.RoundingClean);
                Assert.Empty(pOn.SharedThreeWitnesses);
                Assert.NotEmpty(pOn.AbsorbedCells);
                Assert.Equal(2, pOn.MaterialIds.Length);
                double postLo = 0, postHi = 0;
                foreach (int m in pOn.MaterialIds) {
                    DMesh3 ex = pOn.ExtractMaterial(m);
                    Assert.True(ex.IsClosed());
                    Assert.Empty(MeshIterators.BowtieVertices(ex));
                    Assert.Equal("", MeshRobustRepair.NotCleanReason(ex, checkSelfIntersections: true));
                    postLo += pOn.ExactMaterialVolumes[m].Lo;
                    postHi += pOn.ExactMaterialVolumes[m].Hi;
                }
                double slack = 1e-13 * Math.Max(1.0, Math.Max(preHi, postHi));
                Assert.True(postLo <= preHi + slack && preLo <= postHi + slack);

                // SafeRounding = false must skip degenerate/crossing defect-sheet absorption even when AbsorbThinCells = true.
                var pRaw = new ExactMeshPartition(inputs) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = false,
                    StrictRounding = false,
                    AbsorbThinCells = true,
                    RoundingMaxDisplacement = 0.0
                };
                Assert.True(pRaw.Compute(), pRaw.Error);
                Assert.False(pRaw.RoundingClean);
                Assert.Empty(pRaw.AbsorbedCells);
            }

            // Combined SafeRounding=false regression (#2091 review blocking #1): when a scene has BOTH inverted
            // shells (which trigger absorption even with SafeRounding=false) AND a disjoint degenerate-only 1-ulp
            // wafer, Step 3 must NOT run and the disjoint degenerate-only wafer must stay unabsorbed.
            {
                DMesh3[] invScene = BuildIssue2077SlabScene(new double[] { 0, 0, 0.5, 1e-9, 0, 1e-9 });
                DMesh3[] degScene = BuildIssue2077DegenerateOnlyWafer(1);
                for (int i = 0; i < degScene.Length; ++i)
                    MeshTransforms.Translate(degScene[i], new Vector3d(500.0, 0.0, 0.0));
                var invAlone = new ExactMeshPartition(invScene) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = false,
                    StrictRounding = false,
                    AbsorbThinCells = true,
                    SimplifyFlatRegions = true
                };
                Assert.True(invAlone.Compute(), invAlone.Error);
                Assert.NotEmpty(invAlone.AbsorbedCells);

                var combined = new List<DMesh3>(invScene);
                combined.AddRange(degScene);
                var pCombinedRaw = new ExactMeshPartition(combined) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = false,
                    StrictRounding = false,
                    AbsorbThinCells = true,
                    SimplifyFlatRegions = true
                };
                Assert.True(pCombinedRaw.Compute(), pCombinedRaw.Error);
                Assert.Equal(invAlone.AbsorbedCells.Count, pCombinedRaw.AbsorbedCells.Count);
                // The disjoint degenerate-only wafer (inputs[3] && inputs[4]) must still be present as a live material.
                bool waferAlive = pCombinedRaw.MaterialIds.Any(m =>
                    pCombinedRaw.OccupancyMaskOfMaterial[m][3] && pCombinedRaw.OccupancyMaskOfMaterial[m][4]);
                Assert.True(waferAlive, "SafeRounding=false must not absorb a disjoint degenerate-only cell even when another component has inverted shells");
            }

            // Negative controls (5 ulp and 6 ulp > 4 ulp): degenerate-only cell above 4 ulp MUST NOT be absorbed.
            foreach (int k in new[] { 5, 6 }) {
                DMesh3[] inputs = BuildIssue2077DegenerateOnlyWafer(k);

                var pNonStrict = new ExactMeshPartition(inputs) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = true,
                    StrictRounding = false,
                    AbsorbThinCells = true,
                    RoundingMaxDisplacement = 0.0
                };
                Assert.True(pNonStrict.Compute(), pNonStrict.Error);
                Assert.False(pNonStrict.RoundingClean);
                Assert.Empty(pNonStrict.SharedThreeWitnesses);
                Assert.Empty(pNonStrict.AbsorbedCells);
                Assert.Equal(3, pNonStrict.MaterialIds.Length);

                var pStrict = new ExactMeshPartition(inputs) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = true,
                    StrictRounding = true,
                    AbsorbThinCells = true,
                    RoundingMaxDisplacement = 0.0
                };
                Assert.False(pStrict.Compute());
                Assert.Equal(PartitionStatus.RoundingNotClean, pStrict.Status);
                Assert.Null(pStrict.Complex);
                Assert.Empty(pStrict.AbsorbedCells);
            }
        }

        static DMesh3[] BuildIssue2077CrossingOnlyScene()
        {
            // Three 12-triangle rotated boxes at UTM coordinates (5712043.5) with a ~1.5-ulp gap and tiny relative
            // tilt: after Stage 1 + Policy R2 with AbsorbThinCells=false, ZERO degenerate triangles, ZERO shared=3
            // faces, and ZERO inverted shells remain — ONLY crossing pairs on a single <= 4 ulp cell (#2091 review #2).
            const double x0 = 5712043.5;
            const double rx = -22.49157671467009, ry = 0.020161033617405177, rz = -26.20690293433466;
            const double gap = 1.373889028054646E-09, tilt = -7.686681373830273E-10;
            var baseT = new Vector3d(x0, x0, x0);

            void ApplyRotTrans(DMesh3 m, Vector3d t, double ax, double ay, double az)
            {
                var q = Quaterniond.AxisAngleD(Vector3d.AxisZ, az)
                    * Quaterniond.AxisAngleD(Vector3d.AxisY, ay)
                    * Quaterniond.AxisAngleD(Vector3d.AxisX, ax);
                foreach (int v in m.VertexIndices())
                    m.SetVertex(v, q * m.GetVertex(v) + t);
            }

            var a = MakeExactBox(new Vector3d(-1, -1, -1), new Vector3d(0, 1, 1));
            var b = MakeExactBox(new Vector3d(-gap, -1, -1), new Vector3d(1, 1, 1));
            var c = MakeExactBox(new Vector3d(-0.6, -0.5, -0.5), new Vector3d(0.6, 0.7, 0.7));
            ApplyRotTrans(a, baseT, rx, ry, rz);
            ApplyRotTrans(b, baseT, rx + tilt, ry - tilt, rz);
            ApplyRotTrans(c, baseT + new Vector3d(0, 0.1, -0.1), rx + 25.0, ry + 17.0, rz + 11.0);
            return new[] { a, b, c };
        }

        [Fact]
        public void Issue2077_CrossingOnlySubUlpCell_AbsorbsViaCrossingSeed()
        {
            DMesh3[] inputs = BuildIssue2077CrossingOnlyScene();

            // 1. AbsorbThinCells = false: verify ONLY crossing pairs remain (0 degenerate, 0 shared=3, 0 inverted).
            var pOff = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = false,
                RoundingMaxDisplacement = 0.0
            };
            Assert.True(pOff.Compute(), pOff.Error);
            Assert.False(pOff.RoundingClean);
            Assert.Empty(pOff.SharedThreeWitnesses);
            Assert.Empty(pOff.AbsorbedCells);
            Assert.False(pOff.Counts.TryGetValue("partition_inverted_shells", out long invOff) && invOff > 0);
            AuditComplexExactClean(pOff.Complex, out int degOff, out int crossOff, out int s3Off);
            Assert.Equal(0, degOff);
            Assert.Equal(0, s3Off);
            Assert.True(crossOff > 0, "Expected crossing pairs on the unabsorbed <= 4 ulp cell");
            double diag = pOff.Complex.CachedBounds.DiagonalLength;
            foreach (int tid in pOff.Complex.TriangleIndices()) {
                Index3i t = pOff.Complex.GetTriangle(tid);
                var tri = new Triangle3d(pOff.Complex.GetVertex(t.a), pOff.Complex.GetVertex(t.b), pOff.Complex.GetVertex(t.c));
                Assert.True(tri.Area >= 1e-12 * diag * diag, $"Expected zero area-degenerate triangles, found tid={tid} area={tri.Area}");
            }
            double preLo = 0, preHi = 0;
            foreach (var kv in pOff.ExactMaterialVolumes) {
                preLo += kv.Value.Lo;
                preHi += kv.Value.Hi;
            }

            // 2. AbsorbThinCells = true + StrictRounding = true: crossing-pair seeding MUST absorb the <= 4 ulp cell cleanly
            //    (directly kills deleting add_defect_tri_box(..., cp.a/cp.b) in ExactMeshPartition.cs).
            var pOn = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = true,
                RoundingMaxDisplacement = 0.0
            };
            Assert.True(pOn.Compute(), $"Crossing-only <= 4 ulp cell failed: {pOn.Error}");
            Assert.Equal(PartitionStatus.Success, pOn.Status);
            Assert.True(pOn.RoundingClean);
            Assert.Empty(pOn.SharedThreeWitnesses);
            Assert.Single(pOn.AbsorbedCells);
            AuditComplexExactClean(pOn, out int degOn, out int crossOn, out int s3On, "Issue2077_CrossingOnly");
            Assert.Equal(0, degOn);
            Assert.Equal(0, crossOn);
            Assert.Equal(0, s3On);
            double postLo = 0, postHi = 0;
            foreach (int m in pOn.MaterialIds) {
                DMesh3 ex = pOn.ExtractMaterial(m);
                Assert.True(ex.IsClosed());
                Assert.Empty(MeshIterators.BowtieVertices(ex));
                Assert.Equal("", MeshRobustRepair.NotCleanReason(ex, checkSelfIntersections: true));
                postLo += pOn.ExactMaterialVolumes[m].Lo;
                postHi += pOn.ExactMaterialVolumes[m].Hi;
            }
            double slack = 1e-13 * Math.Max(1.0, Math.Max(preHi, postHi));
            Assert.True(postLo <= preHi + slack && preLo <= postHi + slack);

            // 3. SafeRounding = false must skip crossing-pair defect-sheet seeding even when AbsorbThinCells = true.
            var pRaw = new ExactMeshPartition(inputs) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = false,
                StrictRounding = false,
                AbsorbThinCells = true,
                RoundingMaxDisplacement = 0.0
            };
            Assert.True(pRaw.Compute(), pRaw.Error);
            Assert.False(pRaw.RoundingClean);
            Assert.Empty(pRaw.AbsorbedCells);
        }

        [Fact]
        public void Issue2077_AdjacentSubUlpWafersInVoid_DoNotOscillateOrSwap()
        {
            // Two touching 1-ulp thin slabs in void (1000 x 1 ulp x 1e-3): endcap sidewalls are degenerate
            // (area ~ 4.65e-13 << 1e-12 * 1000^2 = 1e-6), and each wafer's only non-void neighbor is the other wafer.
            // Without the per-pass adjacent-group deferral guard, both cells swap materials 1 <-> 2 for maxAbsorbIter
            // passes and fail RoundingNotClean; with it, pass 1 merges wafer 1 into wafer 2 (2 ulp) and pass 2 absorbs
            // the merged 2-ulp cell cleanly into void.
            const double y0 = 5712043.5;
            double ulp = ExactInterval.Up(y0) - y0;
            var wafer1 = MakeExactBox(new Vector3d(500000.0, y0, 100.0), new Vector3d(501000.0, y0 + ulp, 100.0 + 1e-3));
            var wafer2 = MakeExactBox(new Vector3d(500000.0, y0 + ulp, 100.0), new Vector3d(501000.0, y0 + 2.0 * ulp, 100.0 + 1e-3));

            var p = new ExactMeshPartition(new[] { wafer1, wafer2 }) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = true,
                RoundingMaxDisplacement = 0.0
            };
            Assert.True(p.Compute(), p.Error);
            Assert.Equal(PartitionStatus.Success, p.Status);
            Assert.True(p.RoundingClean);
            Assert.Empty(p.SharedThreeWitnesses);
            Assert.Equal(2, p.AbsorbedCells.Count);
            Assert.Empty(p.MaterialIds);
            Assert.Equal(0, p.Complex.TriangleCount);
        }

        [Fact]
        public void Issue2077_DefectSheetSpatialLocality_DoesNotAbsorbCleanDisjointThinCellOnSameSheet()
        {
            // Two disjoint sub-4-ulp overlap cells sharing the EXACT same material (3) and sheets (3,1)/(3,2):
            // - Tiny wafer (1e-3 x 1 ulp x 1e-3): degenerate sidewalls -> MUST be absorbed.
            // - Wide slab (90 x 3 ulp x 90): clean, non-degenerate sidewalls -> MUST NOT be absorbed.
            // Kills mutating boxes_intersect(cellBoxes[g], dsb.Box) to always true.
            const double y0 = 5712043.5;
            double ulp = ExactInterval.Up(y0) - y0;
            var boxA = MakeExactBox(new Vector3d(500000.0, y0 - 100.0, 100.0), new Vector3d(500100.0, y0, 200.0));
            var boxB = MakeExactBox(new Vector3d(500001.0, y0 - ulp, 101.0), new Vector3d(500001.0 + 1e-3, y0 + 1.0, 101.0 + 1e-3));
            var boxB_wide = MakeExactBox(new Vector3d(500002.0, y0 - 3.0 * ulp, 102.0), new Vector3d(500092.0, y0 + 1.0, 192.0));
            MeshEditor.Append(boxB, boxB_wide);

            var p = new ExactMeshPartition(new[] { boxA, boxB }) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = true,
                RoundingMaxDisplacement = 0.0
            };
            Assert.True(p.Compute(), p.Error);
            Assert.True(p.RoundingClean);
            Assert.Single(p.AbsorbedCells);
            // Overlap material (mask 1,1) survives because the clean 90x90 3-ulp slab was NOT absorbed.
            Assert.Equal(3, p.MaterialIds.Length);
            foreach (int m in p.MaterialIds) {
                DMesh3 ex = p.ExtractMaterial(m);
                Assert.True(ex.IsClosed());
                Assert.Equal("", MeshRobustRepair.NotCleanReason(ex, checkSelfIntersections: true));
            }
        }

        [Fact]
        public void Issue2077_DegenerateOnlyWafer_SimilarityInvariance()
        {
            static DMesh3[] TransformInputs(DMesh3[] src, Similarity s)
            {
                var dst = new DMesh3[src.Length];
                for (int i = 0; i < src.Length; ++i) {
                    var c = new DMesh3(src[i]);
                    foreach (int vid in c.VertexIndices())
                        c.SetVertex(vid, s.Apply(c.GetVertex(vid)));
                    dst[i] = c;
                }
                return dst;
            }

            DMesh3[] waferBase = BuildIssue2077DegenerateOnlyWafer(1);
            ExactMeshPartition waferRef = null;
            foreach (Similarity s in Similarity.All()) {
                DMesh3[] xf = TransformInputs(waferBase, s);
                var p = new ExactMeshPartition(xf) {
                    Rule = PartitionMaterialRule.ExactOccupancyMask,
                    SafeRounding = true,
                    StrictRounding = true,
                    AbsorbThinCells = true,
                    RoundingMaxDisplacement = 0.0
                };
                Assert.True(p.Compute(), $"Wafer Similarity {s.Name} failed: {p.Error}");
                Assert.Equal(PartitionStatus.Success, p.Status);
                Assert.True(p.RoundingClean);
                Assert.Empty(p.SharedThreeWitnesses);
                foreach (int m in p.MaterialIds) {
                    DMesh3 ex = p.ExtractMaterial(m);
                    Assert.True(ex.IsClosed());
                    Assert.Equal("", MeshRobustRepair.NotCleanReason(ex, checkSelfIntersections: true));
                }
                if (s == Similarity.Identity) {
                    waferRef = p;
                } else if (s.IsExact) {
                    Assert.Equal(waferRef.AbsorbedCells, p.AbsorbedCells);
                    Assert.Equal(waferRef.MaterialIds, p.MaterialIds);
                    Assert.Equal(waferRef.Complex.VertexCount, p.Complex.VertexCount);
                    Assert.Equal(waferRef.Complex.TriangleCount, p.Complex.TriangleCount);
                    for (int v = 0; v < waferRef.Complex.MaxVertexID; ++v) {
                        if (!waferRef.Complex.IsVertex(v)) continue;
                        Vector3d expected = s.Apply(waferRef.Complex.GetVertex(v));
                        Vector3d actual = p.Complex.GetVertex(v);
                        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.x), BitConverter.DoubleToInt64Bits(actual.x));
                        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.y), BitConverter.DoubleToInt64Bits(actual.y));
                        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.z), BitConverter.DoubleToInt64Bits(actual.z));
                    }
                }
            }
        }

        [Fact]
        public void Issue2077_DegenerateOnlyWafer_Reuse()
        {
            DMesh3[] waferBase = BuildIssue2077DegenerateOnlyWafer(1);
            var fresh = new ExactMeshPartition(waferBase) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = true,
                RoundingMaxDisplacement = 0.0
            };
            Assert.True(fresh.Compute(), fresh.Error);
            Assert.True(fresh.RoundingClean);

            // Reuse: failure -> success -> success on one instance matches fresh bit-for-bit.
            var reuse = new ExactMeshPartition(waferBase) {
                Rule = PartitionMaterialRule.ExactOccupancyMask,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = false,
                RoundingMaxDisplacement = 0.0
            };
            Assert.False(reuse.Compute());
            Assert.Equal(PartitionStatus.RoundingNotClean, reuse.Status);
            Assert.Empty(reuse.AbsorbedCells);

            reuse.AbsorbThinCells = true;
            Assert.True(reuse.Compute(), reuse.Error);
            AssertBitIdenticalPartitions(fresh, reuse);

            Assert.True(reuse.Compute(), reuse.Error);
            AssertBitIdenticalPartitions(fresh, reuse);
        }


        static void AssertBitIdenticalPartitions(ExactMeshPartition a, ExactMeshPartition b)
        {
            Assert.Equal(a.Status, b.Status);
            Assert.Equal(a.RoundingClean, b.RoundingClean);
            Assert.Equal(a.MaterialIds, b.MaterialIds);
            Assert.Equal(a.AbsorbedCells, b.AbsorbedCells);
            Assert.Equal(a.SharedThreeWitnesses.Count, b.SharedThreeWitnesses.Count);
            Assert.Equal(a.Complex.VertexCount, b.Complex.VertexCount);
            Assert.Equal(a.Complex.TriangleCount, b.Complex.TriangleCount);
            Assert.Equal(a.InterfaceMaterials.Length, b.InterfaceMaterials.Length);

            for (int v = 0; v < a.Complex.MaxVertexID; ++v) {
                Assert.Equal(a.Complex.IsVertex(v), b.Complex.IsVertex(v));
                if (!a.Complex.IsVertex(v)) continue;
                Vector3d va = a.Complex.GetVertex(v), vb = b.Complex.GetVertex(v);
                Assert.Equal(BitConverter.DoubleToInt64Bits(va.x), BitConverter.DoubleToInt64Bits(vb.x));
                Assert.Equal(BitConverter.DoubleToInt64Bits(va.y), BitConverter.DoubleToInt64Bits(vb.y));
                Assert.Equal(BitConverter.DoubleToInt64Bits(va.z), BitConverter.DoubleToInt64Bits(vb.z));
            }
            for (int t = 0; t < a.Complex.MaxTriangleID; ++t) {
                Assert.Equal(a.Complex.IsTriangle(t), b.Complex.IsTriangle(t));
                if (!a.Complex.IsTriangle(t)) continue;
                Assert.Equal(a.Complex.GetTriangle(t), b.Complex.GetTriangle(t));
                Assert.Equal(a.Complex.GetTriangleGroup(t), b.Complex.GetTriangleGroup(t));
                Assert.Equal(a.InterfaceMaterials[t], b.InterfaceMaterials[t]);
                if (a.ResultProvenance != null) {
                    Assert.Equal(a.ResultProvenance[t].MeshIndex, b.ResultProvenance[t].MeshIndex);
                    Assert.Equal(a.ResultProvenance[t].SourceTriangle, b.ResultProvenance[t].SourceTriangle);
                    Assert.Equal(a.ResultProvenance[t].Reversed, b.ResultProvenance[t].Reversed);
                }
            }
            foreach (int m in a.MaterialIds) {
                Assert.Equal(BitConverter.DoubleToInt64Bits(a.ExactMaterialVolumes[m].Lo),
                             BitConverter.DoubleToInt64Bits(b.ExactMaterialVolumes[m].Lo));
                Assert.Equal(BitConverter.DoubleToInt64Bits(a.ExactMaterialVolumes[m].Hi),
                             BitConverter.DoubleToInt64Bits(b.ExactMaterialVolumes[m].Hi));

                DMesh3 ma = a.ExtractMaterial(m), mb = b.ExtractMaterial(m);
                Assert.Equal(ma.VertexCount, mb.VertexCount);
                Assert.Equal(ma.TriangleCount, mb.TriangleCount);
                for (int v = 0; v < ma.MaxVertexID; ++v) {
                    if (!ma.IsVertex(v)) continue;
                    Vector3d va = ma.GetVertex(v), vb = mb.GetVertex(v);
                    Assert.Equal(BitConverter.DoubleToInt64Bits(va.x), BitConverter.DoubleToInt64Bits(vb.x));
                    Assert.Equal(BitConverter.DoubleToInt64Bits(va.y), BitConverter.DoubleToInt64Bits(vb.y));
                    Assert.Equal(BitConverter.DoubleToInt64Bits(va.z), BitConverter.DoubleToInt64Bits(vb.z));
                }
            }
        }

        struct BitVec3 : IComparable<BitVec3>
        {
            public long X, Y, Z;
            public BitVec3(Vector3d p)
            {
                X = BitConverter.DoubleToInt64Bits(p.x);
                Y = BitConverter.DoubleToInt64Bits(p.y);
                Z = BitConverter.DoubleToInt64Bits(p.z);
            }
            public int CompareTo(BitVec3 o)
            {
                int c = X.CompareTo(o.X);
                if (c != 0) return c;
                c = Y.CompareTo(o.Y);
                return c != 0 ? c : Z.CompareTo(o.Z);
            }
            public override string ToString() => $"(0x{X:X16}, 0x{Y:X16}, 0x{Z:X16})";
        }

        struct BitTriKey : IComparable<BitTriKey>
        {
            public BitVec3 A, B, C;
            public int BackMat, FrontMat;
            public int CompareTo(BitTriKey o)
            {
                int c = BackMat.CompareTo(o.BackMat);
                if (c != 0) return c;
                c = FrontMat.CompareTo(o.FrontMat);
                if (c != 0) return c;
                c = A.CompareTo(o.A);
                if (c != 0) return c;
                c = B.CompareTo(o.B);
                return c != 0 ? c : C.CompareTo(o.C);
            }
            public override string ToString() => $"[{BackMat},{FrontMat} {A} {B} {C}]";
        }

        static DMesh3 MakeExactBox2079(Vector3d min, Vector3d max)
        {
            var m = new DMesh3();
            m.AppendVertex(new Vector3d(min.x, min.y, min.z));
            m.AppendVertex(new Vector3d(max.x, min.y, min.z));
            m.AppendVertex(new Vector3d(max.x, max.y, min.z));
            m.AppendVertex(new Vector3d(min.x, max.y, min.z));
            m.AppendVertex(new Vector3d(min.x, min.y, max.z));
            m.AppendVertex(new Vector3d(max.x, min.y, max.z));
            m.AppendVertex(new Vector3d(max.x, max.y, max.z));
            m.AppendVertex(new Vector3d(min.x, max.y, max.z));
            m.AppendTriangle(0, 3, 2); m.AppendTriangle(0, 2, 1);
            m.AppendTriangle(4, 5, 6); m.AppendTriangle(4, 6, 7);
            m.AppendTriangle(0, 1, 5); m.AppendTriangle(0, 5, 4);
            m.AppendTriangle(3, 7, 6); m.AppendTriangle(3, 6, 2);
            m.AppendTriangle(0, 4, 7); m.AppendTriangle(0, 7, 3);
            m.AppendTriangle(1, 2, 6); m.AppendTriangle(1, 6, 5);
            return m;
        }

        static List<DMesh3> BuildIssue2079ClusterA()
        {
            var gb = new GridBox3Generator { Box = new Box3d(new Vector3d(12.22, -0.14, 0.13), new Vector3d(1.6, 1.6, 1.2)), EdgeVertices = 6 };
            gb.Generate();

            var s1 = new Sphere3Generator_NormalizedCube { Radius = 1.1, EdgeVertices = 8 };
            s1.Generate();
            var m1 = s1.MakeDMesh();
            MeshTransforms.Translate(m1, new Vector3d(13.1, 0.3, 0.2));

            var s2 = new Sphere3Generator_NormalizedCube { Radius = 1.05, EdgeVertices = 8 };
            s2.Generate();
            var m2 = s2.MakeDMesh();
            MeshTransforms.Translate(m2, new Vector3d(11.0, 0.6, -0.15));

            var cyl = new CappedCylinderGenerator { BaseRadius = 0.9f, TopRadius = 0.9f, Height = 2.2f, Slices = 24 };
            cyl.Generate();
            var m3 = cyl.MakeDMesh();
            MeshTransforms.Translate(m3, new Vector3d(0, -1.1, 0));
            MeshTransforms.Rotate(m3, Vector3d.Zero, Quaterniond.AxisAngleD(Vector3d.AxisX, 90.0));
            MeshTransforms.Translate(m3, new Vector3d(12.1, -1.1, 0.0));

            return new List<DMesh3> { gb.MakeDMesh(), m1, m2, m3 };
        }

        static void ExtractRegionBitSets(
            ExactMeshPartition part, Func<Vector3d, bool> inRegion,
            out List<BitVec3> verts, out List<BitTriKey> tris)
        {
            verts = new List<BitVec3>();
            tris = new List<BitTriKey>();
            NTMesh3 c = part.Complex;
            for (int vid = 0; vid < c.MaxVertexID; ++vid) {
                if (!c.IsVertex(vid)) continue;
                Vector3d p = c.GetVertex(vid);
                if (inRegion(p))
                    verts.Add(new BitVec3(p));
            }
            verts.Sort();

            for (int tid = 0; tid < c.MaxTriangleID; ++tid) {
                if (!c.IsTriangle(tid)) continue;
                Index3i t = c.GetTriangle(tid);
                Vector3d pa = c.GetVertex(t.a), pb = c.GetVertex(t.b), pc = c.GetVertex(t.c);
                if (!inRegion(pa) || !inRegion(pb) || !inRegion(pc)) continue;
                // Canonicalize cyclic rotation of (pa, pb, pc) while preserving orientation.
                var ba = new BitVec3(pa);
                var bb = new BitVec3(pb);
                var bc = new BitVec3(pc);
                BitVec3 r0 = ba, r1 = bb, r2 = bc;
                if (bb.CompareTo(r0) < 0) { r0 = bb; r1 = bc; r2 = ba; }
                if (bc.CompareTo(r0) < 0) { r0 = bc; r1 = ba; r2 = bb; }
                Index2i mats = part.InterfaceMaterials[tid];
                tris.Add(new BitTriKey { A = r0, B = r1, C = r2, BackMat = mats.a, FrontMat = mats.b });
            }
            tris.Sort();
        }

        static void AssertRegionBitIdentical(ExactMeshPartition expectedAlone, ExactMeshPartition combined, Func<Vector3d, bool> inRegion)
        {
            ExtractRegionBitSets(expectedAlone, _ => true, out List<BitVec3> expV, out List<BitTriKey> expT);
            ExtractRegionBitSets(combined, inRegion, out List<BitVec3> actV, out List<BitTriKey> actT);
            Assert.Equal(expV.Count, actV.Count);
            for (int i = 0; i < expV.Count; ++i)
                Assert.Equal(expV[i], actV[i]);
            Assert.Equal(expT.Count, actT.Count);
            for (int i = 0; i < expT.Count; ++i)
                Assert.Equal(expT[i], actT[i]);
        }

        [Fact]
        public void Issue2079_DistantDisjointComponent_DoesNotChangeClusterBitForBit()
        {
            // 1. Exact #2079 reproducer: separate material for far box.
            var a = new ExactMeshPartition(BuildIssue2079ClusterA()) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(a.Compute(), a.Error);
            Assert.True(a.RoundingClean);

            var withFar = BuildIssue2079ClusterA();
            withFar.Add(MakeExactBox2079(new Vector3d(100, 0, 0), new Vector3d(120, 20, 20)));
            var b = new ExactMeshPartition(withFar) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(b.Compute(), b.Error);
            Assert.True(b.RoundingClean);

            foreach (int m in b.MaterialIds) {
                DMesh3 ex = b.ExtractMaterial(m);
                Assert.True(ex.IsClosed());
                Assert.Equal("", MeshRobustRepair.NotCleanReason(ex));
            }
            AssertRegionBitIdentical(a, b, p => p.x <= 50.0);

            // 2. Same-material far box sharing sheet (1, 0) with Cluster A + provenance enabled:
            //    verifies Stage 1 per-(sheet, component) splitting isolates components even on the same sheet key.
            Func<int[], int> sameMatRule = w => {
                if (w[0] > 0 || (w.Length > 4 && w[4] > 0)) return 1;
                if (w[1] > 0) return 2;
                if (w[2] > 0) return 3;
                if (w[3] > 0) return 4;
                return 0;
            };
            var aSame = new ExactMeshPartition(BuildIssue2079ClusterA()) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = sameMatRule,
                SafeRounding = true,
                StrictRounding = true,
                TrackFaceProvenance = true
            };
            Assert.True(aSame.Compute(), aSame.Error);
            Assert.True(aSame.RoundingClean);

            var withFarSame = BuildIssue2079ClusterA();
            withFarSame.Add(MakeExactBox2079(new Vector3d(100, 0, 0), new Vector3d(120, 20, 20)));
            var bSame = new ExactMeshPartition(withFarSame) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = sameMatRule,
                SafeRounding = true,
                StrictRounding = true,
                TrackFaceProvenance = true
            };
            Assert.True(bSame.Compute(), bSame.Error);
            Assert.True(bSame.RoundingClean);
            Assert.NotNull(bSame.ResultProvenance);
            foreach (int m in bSame.MaterialIds) {
                DMesh3 ex = bSame.ExtractMaterial(m);
                Assert.True(ex.IsClosed());
                // FindDefects(ex) uses the combined bounding-box diagonal across disjoint components;
                // per-component degenerate-triangle cleanliness is checked by NotCleanReason(comp) below.
                Assert.Equal(MeshRobustRepair.Defects.None,
                    MeshRobustRepair.FindDefects(ex) & ~MeshRobustRepair.Defects.DegenerateTriangles);
                foreach (DMesh3 comp in MeshConnectedComponents.Separate(ex))
                    Assert.Equal("", MeshRobustRepair.NotCleanReason(comp));
            }
            AssertRegionBitIdentical(aSame, bSame, p => p.x <= 50.0);

            // Verify provenance on both components of the split sheet (1, 0):
            // (a) every far-box triangle (p.x > 50) maps back to input mesh 4 with matching triangle normal/orientation;
            // (b) every Cluster A triangle (p.x <= 50) has identical ResultProvenance to aSame.
            var aProvByTri = new Dictionary<BitTriKey, TriangleProvenance>();
            for (int tid = 0; tid < aSame.Complex.MaxTriangleID; ++tid) {
                if (!aSame.Complex.IsTriangle(tid)) continue;
                Index3i t = aSame.Complex.GetTriangle(tid);
                BitTriKey key = MakeCanonicalBitTriKey(
                    aSame.Complex.GetVertex(t.a), aSame.Complex.GetVertex(t.b), aSame.Complex.GetVertex(t.c),
                    aSame.InterfaceMaterials[tid]);
                aProvByTri[key] = aSame.ResultProvenance[tid];
            }

            int farTriCount = 0;
            int clusterTriCount = 0;
            DMesh3 farInput = withFarSame[4];
            for (int tid = 0; tid < bSame.Complex.MaxTriangleID; ++tid) {
                if (!bSame.Complex.IsTriangle(tid)) continue;
                Index3i t = bSame.Complex.GetTriangle(tid);
                Vector3d pa = bSame.Complex.GetVertex(t.a);
                Vector3d pb = bSame.Complex.GetVertex(t.b);
                Vector3d pc = bSame.Complex.GetVertex(t.c);
                TriangleProvenance prov = bSame.ResultProvenance[tid];
                if (pa.x > 50.0 && pb.x > 50.0 && pc.x > 50.0) {
                    farTriCount++;
                    Assert.Equal(4, prov.MeshIndex);
                    Assert.True(farInput.IsTriangle(prov.SourceTriangle));
                    Vector3d triN = (pb - pa).Cross(pc - pa);
                    Vector3d srcN = farInput.GetTriNormal(prov.SourceTriangle);
                    double dot = triN.Dot(srcN);
                    Assert.True(prov.Reversed ? dot < 0 : dot > 0,
                        $"Far-box provenance orientation mismatch on tid={tid}: reversed={prov.Reversed}, dot={dot}");
                } else {
                    clusterTriCount++;
                    BitTriKey key = MakeCanonicalBitTriKey(pa, pb, pc, bSame.InterfaceMaterials[tid]);
                    Assert.True(aProvByTri.TryGetValue(key, out TriangleProvenance expProv));
                    Assert.Equal(expProv.MeshIndex, prov.MeshIndex);
                    Assert.Equal(expProv.SourceTriangle, prov.SourceTriangle);
                    Assert.Equal(expProv.Reversed, prov.Reversed);
                }
            }
            Assert.Equal(12, farTriCount);
            Assert.Equal(aProvByTri.Count, clusterTriCount);
        }

        static BitTriKey MakeCanonicalBitTriKey(Vector3d pa, Vector3d pb, Vector3d pc, Index2i mats)
        {
            var ba = new BitVec3(pa);
            var bb = new BitVec3(pb);
            var bc = new BitVec3(pc);
            BitVec3 r0 = ba, r1 = bb, r2 = bc;
            if (bb.CompareTo(r0) < 0) { r0 = bb; r1 = bc; r2 = ba; }
            if (bc.CompareTo(r0) < 0) { r0 = bc; r1 = ba; r2 = bb; }
            return new BitTriKey { A = r0, B = r1, C = r2, BackMat = mats.a, FrontMat = mats.b };
        }

        [Fact]
        public void Issue2079_ThinCellAbsorption_PerComponentBoxPad_IsolatedFromHugeDisjointBox()
        {
            // B1 regression test: EnsureCellBox in try_absorb_thin_defect_cells must pad each merged cell group
            // by its own component's D2 bound, NOT a global maxBound inflated by an unrelated huge component.
            //
            // Component 1 at x in [1e6, 1e6 + 2]: clean axis-aligned wafer of material 2 with thickness 2*ulp(1e6)
            // (<= 4*ulp(cellMaxAbs), so absorbable if matched, yet non-degenerate and all-seam so Stage 1 leaves it clean).
            // Component 2 at x in [1e6 + 10, 1e6 + 12]: shared=3 tetrahedron fixture on the SAME sheets (2,1) and (3,2).
            // Component 3 at x in [1e6 + 1000, 1e6 + 1000 + 2e6]: huge disjoint box whose D2 ~= 34.6 >> 10.
            // With a global pad, Component 1's box would expand across the gap of 8 into Component 2's shared=3 hit
            // and falsely absorb Component 1's clean wafer. With per-component D2 padding, only Component 2 is absorbed.
            const double x0 = 1000000.0;
            double ulpX0 = ExactInterval.Up(x0) - x0; // 2^-33
            double waferH = 2.0 * ulpX0;              // 2^-32: exact at z=1, <= 4*ulp(x0+2), non-degenerate side area
            double ulp1 = ExactInterval.Up(1.0) - 1.0;

            DMesh3[] BuildTwoComponents()
            {
                // Component 1: clean 3-layer stack [x0, x0+2] x [0, 2] x [0, 2]
                var c1Bot = MakeExactBox2079(new Vector3d(x0, 0, 0), new Vector3d(x0 + 2, 2, 1.0));
                var c1Mid = MakeExactBox2079(new Vector3d(x0, 0, 1.0), new Vector3d(x0 + 2, 2, 1.0 + waferH));
                var c1Top = MakeExactBox2079(new Vector3d(x0, 0, 1.0 + waferH), new Vector3d(x0 + 2, 2, 2.0));

                // Component 2: shared=3 collapsing tet wafer translated to x in [x0+10, x0+12]
                DMesh3[] c2 = MakeShared3TetrahedronFixture(ulp1);
                var shift = new Vector3d(x0 + 10.0, 0, 0);
                for (int i = 0; i < c2.Length; ++i)
                    MeshTransforms.Translate(c2[i], shift);

                return new[] { c1Bot, c1Mid, c1Top, c2[0], c2[1], c2[2] };
            }

            Func<int[], int> rule = w => {
                if (w[0] > 0 || w[3] > 0) return 1;
                if (w[1] > 0 || w[4] > 0) return 2;
                if (w[2] > 0 || w[5] > 0) return 3;
                if (w.Length > 6 && w[6] > 0) return 4;
                return 0;
            };

            var pWithoutHuge = new ExactMeshPartition(BuildTwoComponents()) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = rule,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = true
            };
            Assert.True(pWithoutHuge.Compute(), pWithoutHuge.Error);
            Assert.True(pWithoutHuge.RoundingClean);
            Assert.Single(pWithoutHuge.AbsorbedCells);
            Assert.Contains(2, pWithoutHuge.MaterialIds);

            var withHugeList = new List<DMesh3>(BuildTwoComponents());
            withHugeList.Add(MakeExactBox2079(
                new Vector3d(x0 + 1000.0, 0, 0),
                new Vector3d(x0 + 1000.0 + 2000000.0, 2000000.0, 2000000.0)));
            var pWithHuge = new ExactMeshPartition(withHugeList) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = rule,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = true
            };
            Assert.True(pWithHuge.Compute(), pWithHuge.Error);
            Assert.True(pWithHuge.RoundingClean);
            Assert.Single(pWithHuge.AbsorbedCells);
            Assert.Contains(2, pWithHuge.MaterialIds);
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(pWithoutHuge.ExactMaterialVolumes[2].Lo),
                BitConverter.DoubleToInt64Bits(pWithHuge.ExactMaterialVolumes[2].Lo));
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(pWithoutHuge.ExactMaterialVolumes[2].Hi),
                BitConverter.DoubleToInt64Bits(pWithHuge.ExactMaterialVolumes[2].Hi));
            foreach (int m in pWithHuge.MaterialIds) {
                DMesh3 ex = pWithHuge.ExtractMaterial(m);
                Assert.True(ex.IsClosed());
                Assert.Equal("", MeshRobustRepair.NotCleanReason(ex));
            }
            AssertRegionBitIdentical(pWithoutHuge, pWithHuge, p => p.x <= x0 + 500.0);
        }

        [Fact]
        public void Issue2079_DistantDisjointComponent_MultipleDistancesAndSizes_UnchangedBitForBit()
        {
            var a = new ExactMeshPartition(BuildIssue2079ClusterA()) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(a.Compute(), a.Error);
            Assert.True(a.RoundingClean);

            var farBoxes = new[] {
                new[] { new Vector3d(60, 0, 0), new Vector3d(70, 10, 10) },
                new[] { new Vector3d(100, 0, 0), new Vector3d(120, 20, 20) },
                new[] { new Vector3d(1000, 0, 0), new Vector3d(1500, 500, 500) },
                new[] { new Vector3d(-500, 200, -300), new Vector3d(-400, 300, -200) }
            };

            foreach (var fb in farBoxes) {
                var withFar = BuildIssue2079ClusterA();
                withFar.Add(MakeExactBox2079(fb[0], fb[1]));
                var b = new ExactMeshPartition(withFar) {
                    Rule = PartitionMaterialRule.LowestIndexWins,
                    SafeRounding = true,
                    StrictRounding = true
                };
                Assert.True(b.Compute(), b.Error);
                Assert.True(b.RoundingClean);
                AssertRegionBitIdentical(a, b, p => p.x >= 0.0 && p.x <= 50.0);
            }
        }

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Issue2079_CombinedScene_SimilarityAll_CleanLocalAndPow2BitIdentical(string similarityName)
        {
            Similarity sim = Similarity.ByName(similarityName);
            var baseCombined = BuildIssue2079ClusterA();
            baseCombined.Add(MakeExactBox2079(new Vector3d(100, 0, 0), new Vector3d(120, 20, 20)));
            var xCombined = baseCombined.Select(m => TransformMesh(m, sim)).ToArray();

            var part = new ExactMeshPartition(xCombined) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(part.Compute(), $"{similarityName}: {part.Error}");
            Assert.True(part.RoundingClean);
            foreach (int m in part.MaterialIds) {
                DMesh3 mm = part.ExtractMaterial(m);
                Assert.True(mm.TriangleCount > 0, $"{similarityName}: material {m} empty");
                Assert.True(mm.IsClosed(), $"{similarityName}: material {m} not closed");
            }
            for (int vid = 0; vid < part.Complex.MaxVertexID; ++vid) {
                if (!part.Complex.IsVertex(vid)) continue;
                var v = part.Complex.GetVertex(vid);
                Assert.True(!double.IsNaN(v.x) && !double.IsInfinity(v.x));
                Assert.True(!double.IsNaN(v.y) && !double.IsInfinity(v.y));
                Assert.True(!double.IsNaN(v.z) && !double.IsInfinity(v.z));
            }

            var xAlone = BuildIssue2079ClusterA().Select(m => TransformMesh(m, sim)).ToArray();
            var alonePart = new ExactMeshPartition(xAlone) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(alonePart.Compute(), $"{similarityName} alone: {alonePart.Error}");
            AssertRegionBitIdentical(alonePart, part, p => sim.Inverse(p).x <= 50.0);

            if (sim.IsExact) {
                var refPart = new ExactMeshPartition(baseCombined) {
                    Rule = PartitionMaterialRule.LowestIndexWins,
                    SafeRounding = true,
                    StrictRounding = true
                };
                Assert.True(refPart.Compute(), refPart.Error);
                AssertBitIdenticalScaled(refPart, part, 1.0 / sim.Scale);
            }
        }

        [Fact]
        public void Issue2079_CombinedScene_Reuse_BitIdenticalToFreshAndClusterAlone()
        {
            var alone = new ExactMeshPartition(BuildIssue2079ClusterA()) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(alone.Compute(), alone.Error);

            var combined = BuildIssue2079ClusterA();
            combined.Add(MakeExactBox2079(new Vector3d(100, 0, 0), new Vector3d(120, 20, 20)));
            var reused = new ExactMeshPartition(combined) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(reused.Compute(), reused.Error);
            reused.Rule = PartitionMaterialRule.HighestIndexWins;
            Assert.True(reused.Compute(), reused.Error);
            reused.Rule = PartitionMaterialRule.LowestIndexWins;
            Assert.True(reused.Compute(), reused.Error);

            var fresh = new ExactMeshPartition(combined) {
                Rule = PartitionMaterialRule.LowestIndexWins,
                SafeRounding = true,
                StrictRounding = true
            };
            Assert.True(fresh.Compute(), fresh.Error);
            AssertBitIdenticalPartitions(fresh, reused);
            AssertRegionBitIdentical(alone, reused, p => p.x <= 50.0);
        }

        [Fact]
        public void Issue2079_DrainWorklist_ReEnqueuesRewrittenSliverInSamePass()
        {
            // PR #2091 review follow-up + #2079 per-component compDiag isolation:
            // Component 0 (compDiag = 1.0) has two initial slivers T_s1=(0,2,1) and T_s2=(0,3,2)
            // plus an initially healthy neighbor T_new=(4,1,2) (area ~2.5e-11 > 1e-12).
            // Collapsing edge (0,2) via 2->0 eliminates T_s1 and T_s2 and rewrites T_new to (4,1,0)
            // (area ~5e-22 < 1e-12, still strictly CCW), which must be re-enqueued into workQueue
            // and collapsed via 1->0 in the SAME try_coupled_edge_collapse pass.
            // Component 1 (compDiag = 1e6) is a disjoint large triangle whose scale must not
            // contaminate Component 0's sliver area floor or d2 bound.
            var pos = new Vector3d[] {
                new Vector3d(0.5,         1e-13, 0.0),   // 0: R  (keepV)
                new Vector3d(0.5 - 1e-8,  1e-13, 0.0),   // 1: S1 (dropped in collapse 2)
                new Vector3d(0.5 + 1e-11, 1e-10, 0.0),   // 2: Q  (dropped in collapse 1)
                new Vector3d(0.5 + 1e-8,  1e-13, 0.0),   // 3: S2
                new Vector3d(0.0,         2e-13, 0.0),   // 4: A  (keeps rewritten (4,1,0) strictly CCW)
                new Vector3d(1.0,         0.5,   0.0),   // 5: B
                new Vector3d(0.0,         1.0,   0.0),   // 6: TL
                new Vector3d(1.0,         1.0,   0.0),   // 7: TR
                new Vector3d(0.5,        -1.0,   0.0),   // 8: BL
                new Vector3d(1e6,         0.0,   0.0),   // 9:  comp 1
                new Vector3d(2e6,         0.0,   0.0),   // 10: comp 1
                new Vector3d(1.5e6,       1e6,   0.0),   // 11: comp 1
            };
            var initTris = new Index3i[] {
                new Index3i(0, 2, 1),   // 0: T_s1  (initial sliver, area ~5e-19)
                new Index3i(0, 3, 2),   // 1: T_s2  (initial sliver, area ~5e-19)
                new Index3i(4, 1, 2),   // 2: T_new (initially healthy ~2.5e-11; rewritten to sliver (4,1,0))
                new Index3i(3, 5, 2),   // 3: T_right
                new Index3i(4, 2, 6),   // 4: T_topL
                new Index3i(6, 2, 7),   // 5: T_topM
                new Index3i(7, 2, 5),   // 6: T_topR
                new Index3i(4, 8, 1),   // 7: T_botL
                new Index3i(1, 8, 0),   // 8: T_bot1 (area ~5e-9 > 1e-12; removed in collapse 2)
                new Index3i(0, 8, 3),   // 9: T_bot2 (area ~5e-9 > 1e-12)
                new Index3i(3, 8, 5),   // 10: T_botR
                new Index3i(9, 10, 11), // 11: comp 1 large disjoint triangle
            };
            var initSheets = new int[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 };
            var vComp = new int[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1 };
            var compMaxAbs = new double[] { 1.0, 2e6 };
            var compDiag = new double[] { 1.0, 1e6 };

            const System.Reflection.BindingFlags NPInst =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            const System.Reflection.BindingFlags NPStatic =
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;

            var tPart = typeof(ExactMeshPartition);
            var miBuildVertTris = tPart.GetMethod("build_vert_tris", NPStatic);
            var miBuildTree = tPart.GetMethod("build_padded_tri_tree", NPInst);
            var miIsDegen = tPart.GetMethod("is_degenerate_tri", NPStatic);
            var miDrain = tPart.GetMethod("try_coupled_edge_collapse", NPInst);
            Assert.NotNull(miBuildVertTris);
            Assert.NotNull(miBuildTree);
            Assert.NotNull(miIsDegen);
            Assert.NotNull(miDrain);

            // Verify initial degeneracy classification under per-component compDiag:
            // only T_s1 (0) and T_s2 (1) are degenerate initially; T_new (2) is healthy.
            for (int ti = 0; ti < initTris.Length; ++ti) {
                Index3i t = initTris[ti];
                bool deg = (bool)miIsDegen.Invoke(null, new object[] {
                    pos[t.a], pos[t.b], pos[t.c], compDiag[vComp[t.a]]
                });
                Assert.Equal(ti == 0 || ti == 1, deg);
            }

            // Run one single try_coupled_edge_collapse drain pass.
            var part = new ExactMeshPartition(Array.Empty<DMesh3>());
            var tris = (Index3i[])initTris.Clone();
            var sheets = (int[])initSheets.Clone();
            TriangleProvenance[] prov = null;
            var mergedVerts = new List<int>[pos.Length];
            var vertTris = (List<int>[])miBuildVertTris.Invoke(null, new object[] { pos.Length, tris });
            object tree = miBuildTree.Invoke(part, new object[] { pos, pos, vComp, compMaxAbs, compDiag, tris });
            var degenTris = new List<int> { 0, 1 };
            var queryBuf = new List<int>(64);

            object[] args = new object[] {
                pos, pos, vComp, compMaxAbs, compDiag,
                mergedVerts,
                tris, sheets, prov,
                degenTris, vertTris, tree, queryBuf
            };
            bool collapsed = (bool)miDrain.Invoke(part, args);
            Assert.True(collapsed);

            var outTris = (Index3i[])args[6];
            var outSheets = (int[])args[7];

            // Collapse 1 (2->0) removes T_s1 and T_s2 (12 -> 10 tris) and rewrites T_new=(4,1,2) to sliver (4,1,0).
            // Re-enqueueing T_new in the same pass triggers Collapse 2 (1->0), removing T_new and T_bot1 (10 -> 8 tris).
            Assert.Equal(8, outTris.Length);
            Assert.Equal(8, outSheets.Length);

            int comp1Count = 0;
            for (int ti = 0; ti < outTris.Length; ++ti) {
                Index3i t = outTris[ti];
                Assert.NotEqual(1, t.a); Assert.NotEqual(1, t.b); Assert.NotEqual(1, t.c);
                Assert.NotEqual(2, t.a); Assert.NotEqual(2, t.b); Assert.NotEqual(2, t.c);
                bool deg = (bool)miIsDegen.Invoke(null, new object[] {
                    pos[t.a], pos[t.b], pos[t.c], compDiag[vComp[t.a]]
                });
                Assert.False(deg, $"Remaining triangle {ti} ({t.a},{t.b},{t.c}) should not be degenerate");
                if (outSheets[ti] == 1) {
                    Assert.Equal(new Index3i(9, 10, 11), t);
                    comp1Count++;
                }
            }
            Assert.Equal(1, comp1Count);
            Assert.NotNull(mergedVerts[0]);
            Assert.Contains(2, mergedVerts[0]);
            Assert.Contains(1, mergedVerts[0]);
        }

        [Fact]
        public void Issue2079_Stage1AndPolicyR2Cap_SmallComponentNotRelaxedByHugeDisjointComponent()
        {
            // Component 0 (compDiag = sqrt(3) ~ 1.732): unit cube [0,1]^3 unioned with a small protrusion
            // [0.25, 0.25 + 1e-3]^2 x [0.5, 1.0 + 1e-10] on the same material (single sheet (0,1), so all
            // protrusion vertices are non-seam interior vertices). Its 4 vertical side walls have area
            // 5e-14 < 1e-12 * 3 = 3e-12 (degenerate) and shortest edge length 1e-10.
            // With RoundingMaxDisplacement = 1e-11:
            //   - Component 0 cap = max(1e-11 * 1.732, 256 * ulp(1)) ~ 1.732e-11 < 1e-10 (cannot collapse).
            //   - Huge disjoint Component 1 [1e4, 2e4]^3 cap = 1e-11 * 1.732e4 ~ 1.732e-7 >> 1e-10.
            // Neither Stage 1 (cDiag = compDiag[compId]) nor Policy R2 (vert_d2_bound) may relax Component 0's
            // displacement cap to Component 1's scale.
            Func<int[], int> rule = occ => {
                if (occ[0] != 0 || occ[1] != 0) return 1;
                if (occ.Length > 2 && occ[2] != 0) return 2;
                return 0;
            };

            List<DMesh3> BuildSmallProtrusion() => new List<DMesh3> {
                MakeExactBox2079(new Vector3d(0.0, 0.0, 0.0), new Vector3d(1.0, 1.0, 1.0)),
                MakeExactBox2079(new Vector3d(0.25, 0.25, 0.5), new Vector3d(0.25 + 1e-3, 0.25 + 1e-3, 1.0 + 1e-10))
            };

            // Positive control: relaxing RoundingMaxDisplacement to 1e-8 (cap ~ 1.732e-8 >> 1e-10) repairs cleanly in Stage 1.
            var partRelaxed = new ExactMeshPartition(BuildSmallProtrusion()) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = rule,
                SafeRounding = true,
                StrictRounding = true,
                AbsorbThinCells = false,
                RoundingMaxDisplacement = 1e-8
            };
            Assert.True(partRelaxed.Compute(), partRelaxed.Error);
            Assert.True(partRelaxed.RoundingClean);
            Assert.True(!partRelaxed.Counts.TryGetValue("partition_stage1_unclean_sheets", out long relaxedUnclean) || relaxedUnclean == 0);

            // Component 0 alone under tight cap 1e-11: Stage 1 and Policy R2 both refuse to exceed cap0 (~1.732e-11 < 1e-10).
            var partAlone = new ExactMeshPartition(BuildSmallProtrusion()) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = rule,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = false,
                RoundingMaxDisplacement = 1e-11
            };
            Assert.True(partAlone.Compute(), partAlone.Error);
            Assert.False(partAlone.RoundingClean);
            Assert.True(partAlone.Counts.TryGetValue("partition_stage1_unclean_sheets", out long aloneUnclean) && aloneUnclean >= 1);

            // Combined with huge disjoint Component 1 [1e4, 2e4]^3 (cap1 ~ 1.732e-7 >> 1e-10):
            // Stage 1 must still leave Component 0 unclean (kills Stage 1 global maxCompDiag mutant),
            // Policy R2 must still refuse (kills vert_d2_bound global maxCompDiag mutant),
            // and Component 0 output must stay bit-identical to partAlone.
            var combined = BuildSmallProtrusion();
            combined.Add(MakeExactBox2079(new Vector3d(1e4, 1e4, 1e4), new Vector3d(2e4, 2e4, 2e4)));
            var partCombined = new ExactMeshPartition(combined) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = rule,
                SafeRounding = true,
                StrictRounding = false,
                AbsorbThinCells = false,
                RoundingMaxDisplacement = 1e-11
            };
            Assert.True(partCombined.Compute(), partCombined.Error);
            Assert.False(partCombined.RoundingClean);
            Assert.True(partCombined.Counts.TryGetValue("partition_stage1_unclean_sheets", out long combUnclean) && combUnclean >= 1);
            AssertRegionBitIdentical(partAlone, partCombined, p => p.x <= 10.0);
        }

        [Fact]
        public void Issue2079_VertD2Bound_UsesOwnComponentDiagAndMaxAbs()
        {
            const System.Reflection.BindingFlags NPInst =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            const System.Reflection.BindingFlags NPStatic =
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;

            var tPart = typeof(ExactMeshPartition);
            var miBound = tPart.GetMethod("vert_d2_bound", NPInst);
            var miWithin = tPart.GetMethod("within_orig_bounds", NPInst);
            var miUlp = tPart.GetMethod("ulp_exact", NPStatic);
            Assert.NotNull(miBound);
            Assert.NotNull(miWithin);
            Assert.NotNull(miUlp);

            var vComp = new int[] { 0, 1 };
            var compDiag = new double[] { 1.0, 1e6 };
            var compMaxAbs = new double[] { 1.0, 2e6 };
            var origPos = new Vector3d[] { new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5e6, 0.0, 0.0) };
            var mergedVerts = new List<int>[2];

            // Default RoundingMaxDisplacement = 1e-5: relative term dominates for both components.
            var part = new ExactMeshPartition(Array.Empty<DMesh3>()) { RoundingMaxDisplacement = 1e-5 };
            double ulp0 = (double)miUlp.Invoke(null, new object[] { compMaxAbs[0] });
            double ulp1 = (double)miUlp.Invoke(null, new object[] { compMaxAbs[1] });
            double expected0 = MathUtil.MaxExact(1e-5 * compDiag[0], 256.0 * ulp0);
            double expected1 = MathUtil.MaxExact(1e-5 * compDiag[1], 256.0 * ulp1);

            double b0 = (double)miBound.Invoke(part, new object[] { 0, vComp, compMaxAbs, compDiag });
            double b1 = (double)miBound.Invoke(part, new object[] { 1, vComp, compMaxAbs, compDiag });
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected0), BitConverter.DoubleToInt64Bits(b0));
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected1), BitConverter.DoubleToInt64Bits(b1));

            // A 1e-3 move exceeds component 0's 1e-5 bound (must reject) but fits component 1's 10.0 bound (must accept).
            bool ok0 = (bool)miWithin.Invoke(part, new object[] {
                0, origPos[0] + new Vector3d(1e-3, 0, 0), origPos, vComp, compMaxAbs, compDiag, mergedVerts
            });
            bool ok1 = (bool)miWithin.Invoke(part, new object[] {
                1, origPos[1] + new Vector3d(1e-3, 0, 0), origPos, vComp, compMaxAbs, compDiag, mergedVerts
            });
            Assert.False(ok0);
            Assert.True(ok1);

            // With RoundingMaxDisplacement = 0: ulp term governs and must use each component's own compMaxAbs.
            part.RoundingMaxDisplacement = 0.0;
            double b0Ulp = (double)miBound.Invoke(part, new object[] { 0, vComp, compMaxAbs, compDiag });
            double b1Ulp = (double)miBound.Invoke(part, new object[] { 1, vComp, compMaxAbs, compDiag });
            Assert.Equal(BitConverter.DoubleToInt64Bits(256.0 * ulp0), BitConverter.DoubleToInt64Bits(b0Ulp));
            Assert.Equal(BitConverter.DoubleToInt64Bits(256.0 * ulp1), BitConverter.DoubleToInt64Bits(b1Ulp));
        }
    }
}
