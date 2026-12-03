using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using g3;
using gs;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage 5 Commit 3 coplanar_stack tests matching stryker-mesh-boolean-2's ExactBooleanCellGraphTests filter.
    /// Exercises active-plane coplanar_stack point location (certified TrapMap + non-embedded grid tree +
    /// legacy src.Coplanar + ascending deduplicated merge_sort_ints + CoplanarBoxFilter true/false).
    /// </summary>
    public class ExactBooleanCellGraphTestsStage5CoplanarStack
    {
        static string MeshHash(DMesh3 mesh)
        {
            if (mesh == null)
                return "null";
            using (var sha = SHA256.Create()) {
                var buf = new List<byte>(mesh.VertexCount * 24 + mesh.TriangleCount * 12 + 16);
                void PutInt(int v)
                {
                    buf.Add((byte)v); buf.Add((byte)(v >> 8)); buf.Add((byte)(v >> 16)); buf.Add((byte)(v >> 24));
                }
                void PutDouble(double d)
                {
                    long bits = BitConverter.DoubleToInt64Bits(d);
                    for (int s = 0; s < 64; s += 8)
                        buf.Add((byte)(bits >> s));
                }
                PutInt(mesh.VertexCount);
                PutInt(mesh.TriangleCount);
                foreach (int vid in mesh.VertexIndices()) {
                    PutInt(vid);
                    Vector3d p = mesh.GetVertex(vid);
                    PutDouble(p.x); PutDouble(p.y); PutDouble(p.z);
                }
                foreach (int tid in mesh.TriangleIndices()) {
                    PutInt(tid);
                    Index3i t = mesh.GetTriangle(tid);
                    PutInt(t.a); PutInt(t.b); PutInt(t.c);
                }
                return BitConverter.ToString(sha.ComputeHash(buf.ToArray())).Replace("-", "");
            }
        }

        static DMesh3 FineBox(double x0, double y0, double z0, double x1, double y1, double z1, int n)
        {
            return new GridBox3Generator() {
                Box = new Box3d(
                    new Vector3d((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2),
                    new Vector3d((x1 - x0) / 2, (y1 - y0) / 2, (z1 - z0) / 2)),
                EdgeVertices = n
            }.Generate().MakeDMesh();
        }

        static DMesh3 Appended(DMesh3 a, DMesh3 b)
        {
            var r = new DMesh3(a);
            new MeshEditor(r).AppendMesh(b);
            return r;
        }

        [Fact]
        public void ActiveCoplanarPlane_CoplanarStack_MatchesLegacyForCertifiedNonEmbeddedAndMixedLayers()
        {
            // 4-layer stack on z=1: two certified FineBoxes + one non-embedded overlapping mesh + one small box.
            // Forces merge_sort_ints with >= 3 partners, deduplication between TrapMap/NonEmbGridTree/src.Coplanar,
            // representative flag (ui < ot.Source), and CoplanarBoxFilter true & false.
            DMesh3 a = FineBox(0, 0, 0, 2, 2, 1, 4);
            DMesh3 b = FineBox(0.25, 0.25, 1, 2.25, 2.25, 2, 4);
            DMesh3 c = Appended(FineBox(0.5, 0.5, 0.5, 1.5, 1.5, 1, 3), FineBox(0.75, 0.5, 0.5, 1.75, 1.5, 1, 3));
            DMesh3 d = FineBox(0.1, 0.4, 0.2, 1.9, 1.6, 1, 3);
            var inputs = new List<DMesh3> { a, b, c, d };

            foreach (bool filter in new[] { true, false }) {
                foreach (Ops op in new[] { Ops.Union, Ops.Difference }) {
                    var leg = new ExactMeshBoolean(inputs, op) {
                        CoplanarBoxFilter = filter,
                        RecordStacks = true,
                        ArrangementLinearCoplanarPairs = false
                    };
                    var lin = new ExactMeshBoolean(inputs, op) {
                        CoplanarBoxFilter = filter,
                        RecordStacks = true,
                        ArrangementLinearCoplanarPairs = true
                    };
                    Assert.True(leg.Compute(), leg.Error);
                    Assert.True(lin.Compute(), lin.Error);
                    Assert.True(lin.Arrangement.HasActiveCoplanarPlanes);
                    Assert.Equal(MeshHash(leg.Result), MeshHash(lin.Result));
                    Assert.Equal(leg.StacksPerPiece.Length, lin.StacksPerPiece.Length);
                    int multiStack = 0;
                    for (int i = 0; i < leg.StacksPerPiece.Length; ++i) {
                        List<int> ls = leg.StacksPerPiece[i];
                        List<int> rs = lin.StacksPerPiece[i];
                        if (ls == null)
                            Assert.Null(rs);
                        else {
                            Assert.NotNull(rs);
                            Assert.Equal(ls, rs);
                            if (rs.Count >= 3)
                                multiStack++;
                        }
                    }
                    Assert.True(multiStack > 0);
                }
            }
        }
    }
}
