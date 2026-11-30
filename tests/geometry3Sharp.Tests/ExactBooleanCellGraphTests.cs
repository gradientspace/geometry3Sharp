using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using g3;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage 3A (4A-1, docs/design/EXACT_MESH_PARTITION.md §2, §5.1):
    /// Differential bit-identity tests comparing Patch-Level Cell-Graph DFS (4A-1 ON) against per-patch
    /// ray casting (4A-1 OFF) across dense spheres, coplanar stacks (same and opposite orientations,
    /// self-cancelling double covers, RegionClipping flat-edge stacks), connected-chain dedup (open chains
    /// and closed junction-free loops), Fast Case 1 / Fast Case 2 / radial_order fallbacks, nested shells &
    /// cavities, disjoint components, non-union operations & activation gates, Similarity.All() invariance,
    /// reuse, serial vs parallel determinism, cancellation, and static RederiveProvenance.
    /// </summary>
    public class ExactBooleanCellGraphTests
    {
        public static IEnumerable<object[]> SimilarityNames() => Similarity.Names();

        struct Ball { public Vector3d C; public double R; public Ball(Vector3d c, double r) { C = c; R = r; } }

        static DMesh3 MakeSphere(Vector3d c, double r, int edgeVerts = 5)
        {
            var m = new Sphere3Generator_NormalizedCube { EdgeVertices = edgeVerts, Radius = r }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, c);
            return m;
        }

        internal static DMesh3[] MakeDense104(int n, int edgeVerts = 5)
        {
            double[] palette = { 0.60, 0.76, 0.775, 0.85, 0.90 };
            var rng = new Random(104);
            var balls = new List<Ball>(n) { new Ball(Vector3d.Zero, 0.85) };
            while (balls.Count < n) {
                double r = palette[rng.Next(palette.Length)];
                Ball anchor = balls[rng.Next(balls.Count)];
                double u = 2.0 * rng.NextDouble() - 1.0;
                double phi = 2.0 * Math.PI * rng.NextDouble();
                double s = Math.Sqrt(1.0 - u * u);
                var dir = new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), u);
                double frac = 0.55 + 0.30 * rng.NextDouble();
                Vector3d c = anchor.C + dir * (frac * (anchor.R + r));
                if (balls.All(b => b.C.Distance(c) > 0.35 * Math.Min(b.R, r)))
                    balls.Add(new Ball(c, r));
            }
            return balls.Select(b => MakeSphere(b.C, b.R, edgeVerts)).ToArray();
        }

        static DMesh3 MakeBox(Vector3d min, Vector3d max, int sub = 1)
        {
            Vector3d center = 0.5 * (min + max);
            Vector3d extents = 0.5 * (max - min);
            var m = new GridBox3Generator { Box = new Box3d(center, extents), EdgeVertices = sub + 1 }.Generate().MakeDMesh();
            return m;
        }

        static DMesh3 MakeWedge(double angleStartRad, double angleEndRad, double radius = 2.0, double zMin = -1.0, double zMax = 1.0)
        {
            // Closed triangular prism sharing the vertical z-axis edge (0, 0, zMin) -> (0, 0, zMax).
            var m = new DMesh3();
            int b0 = m.AppendVertex(new Vector3d(0, 0, zMin));
            int b1 = m.AppendVertex(new Vector3d(radius * Math.Cos(angleStartRad), radius * Math.Sin(angleStartRad), zMin));
            int b2 = m.AppendVertex(new Vector3d(radius * Math.Cos(angleEndRad), radius * Math.Sin(angleEndRad), zMin));
            int t0 = m.AppendVertex(new Vector3d(0, 0, zMax));
            int t1 = m.AppendVertex(new Vector3d(radius * Math.Cos(angleStartRad), radius * Math.Sin(angleStartRad), zMax));
            int t2 = m.AppendVertex(new Vector3d(radius * Math.Cos(angleEndRad), radius * Math.Sin(angleEndRad), zMax));
            // Bottom (outward -z)
            m.AppendTriangle(b0, b2, b1);
            // Top (outward +z)
            m.AppendTriangle(t0, t1, t2);
            // Side 0-1
            m.AppendTriangle(b0, b1, t1);
            m.AppendTriangle(b0, t1, t0);
            // Side 1-2
            m.AppendTriangle(b1, b2, t2);
            m.AppendTriangle(b1, t2, t1);
            // Side 2-0
            m.AppendTriangle(b2, b0, t0);
            m.AppendTriangle(b2, t0, t2);
            return m;
        }

        static DMesh3[] CloneAll(IReadOnlyList<DMesh3> meshes)
        {
            var res = new DMesh3[meshes.Count];
            for (int i = 0; i < meshes.Count; ++i)
                res[i] = new DMesh3(meshes[i]);
            return res;
        }

        internal static void AssertValidClosedMesh(DMesh3 mesh, bool allowEmpty = false)
        {
            Assert.NotNull(mesh);
            if (!allowEmpty)
                Assert.True(mesh.TriangleCount > 0);
            if (mesh.TriangleCount > 0)
                Assert.True(mesh.IsClosed());
            Assert.True(mesh.CheckValidity(true, FailMode.ReturnOnly));
            foreach (Vector3d p in mesh.Vertices())
                Assert.True(p.IsFinite);
        }

        internal static string MeshBits(DMesh3 mesh)
        {
            var sb = new StringBuilder();
            sb.Append(mesh.VertexCount).Append(':').Append(mesh.TriangleCount).Append('|');
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d p = mesh.GetVertex(vid);
                sb.Append(vid).Append(':')
                  .Append(BitConverter.DoubleToInt64Bits(p.x)).Append(',')
                  .Append(BitConverter.DoubleToInt64Bits(p.y)).Append(',')
                  .Append(BitConverter.DoubleToInt64Bits(p.z)).Append(';');
            }
            sb.Append('|');
            foreach (int tid in mesh.TriangleIndices()) {
                Index3i t = mesh.GetTriangle(tid);
                sb.Append(tid).Append(':').Append(t.a).Append(',').Append(t.b).Append(',').Append(t.c).Append(';');
            }
            return sb.ToString();
        }

        static string ProvenanceBits(TriangleProvenance[] prov)
        {
            if (prov == null) return "null";
            var sb = new StringBuilder();
            sb.Append(prov.Length).Append('|');
            for (int i = 0; i < prov.Length; ++i)
                sb.Append(prov[i].MeshIndex).Append(':').Append(prov[i].SourceTriangle).Append(':').Append(prov[i].Reversed ? '1' : '0').Append(';');
            return sb.ToString();
        }

        internal static void AssertBitIdentical(ExactMeshBoolean on, ExactMeshBoolean off, bool allowEmpty = false)
        {
            Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, off.Status);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, on.Status);
            Assert.True(on.UsedCellGraph, "Expected 4A-1 cell-graph path to activate");
            Assert.False(off.UsedCellGraph, "Expected reference run to use per-patch ray casting");
            Assert.True(on.CellGraphCells > 0);
            Assert.True(on.CellGraphAnchorRays > 0);
            Assert.Equal(on.CellGraphCells, on.Counts["cell_graph_cells"]);
            Assert.Equal(on.CellGraphAnchorRays, on.Counts["cell_graph_anchors"]);
            Assert.False(off.Counts.ContainsKey("cell_graph_cells"));

            Assert.Equal(off.CertificateKeep.Length, on.CertificateKeep.Length);
            Assert.Equal(off.CertificateKeep, on.CertificateKeep);
            Assert.Equal(off.CertificateFlip, on.CertificateFlip);
            Assert.Equal(off.CertificateFront.Length, on.CertificateFront.Length);
            for (int i = 0; i < off.CertificateFront.Length; ++i)
                Assert.Equal(off.CertificateFront[i], on.CertificateFront[i]);

            AssertValidClosedMesh(on.Result, allowEmpty);
            Assert.Equal(MeshBits(off.Result), MeshBits(on.Result));
            Assert.Equal(ProvenanceBits(off.ResultProvenance), ProvenanceBits(on.ResultProvenance));
        }

        static (ExactMeshBoolean on, ExactMeshBoolean off) RunDifferential(
            IReadOnlyList<DMesh3> meshes,
            Ops op = Ops.Union,
            int minMeshes = 1,
            int minPatches = 1,
            bool chainDedup = true,
            bool disableFilters = false,
            bool regionClipping = true,
            bool cullOutsideA = false,
            bool trackProvenance = true,
            Func<int[], bool> predicate = null)
        {
            ExactMeshBoolean Make(bool enableCellGraph)
            {
                var b = new ExactMeshBoolean(CloneAll(meshes), op) {
                    RecordCertificate = true,
                    TrackFaceProvenance = trackProvenance,
                    RegionClipping = regionClipping,
                    CullOutsideA = cullOutsideA,
                    WindingPredicate = predicate,
                    CellGraphMinMeshes = enableCellGraph ? minMeshes : int.MaxValue,
                    CellGraphMinPatches = enableCellGraph ? minPatches : int.MaxValue,
                    CellGraphChainDedup = chainDedup,
                    DisableFilters = disableFilters
                };
                Assert.True(b.Compute(), b.Error ?? b.Status.ToString());
                return b;
            }
            return (Make(true), Make(false));
        }

        [Theory]
        [InlineData(6)]
        [InlineData(12)]
        public void Dense104_6And12Balls_CellGraphMatchesPerPatchBitForBit(int count)
        {
            DMesh3[] balls = MakeDense104(count);
            // Default thresholds (3 meshes, 64 patches) activate automatically on 12 dense balls; 6 balls has < 64 patches so lower minPatches.
            int minPatches = count >= 12 ? 64 : 1;
            var (on, off) = RunDifferential(balls, Ops.Union, minMeshes: 3, minPatches: minPatches);
            AssertBitIdentical(on, off);
            Assert.True(on.CellGraphAnchorRays < on.Patches, $"Expected far fewer anchor rays ({on.CellGraphAnchorRays}) than patches ({on.Patches})");
            Assert.True(on.CellGraphChainReused > 0, "Expected connected-chain curve dedup reuse on dense spheres");
            Assert.True(on.CellGraphFastCase1 + on.CellGraphFastCase2 > 0, "Expected degree-4 Orient3d fast path hits");
        }

        [Fact]
        public void ChainDedup_OpenChainsAndClosedLoops_MatchUndeduplicatedAndExactRadialOrder()
        {
            // (a) Closed junction-free loop: 2 intersecting spheres forced onto 4A-1 (intersection curve is one closed loop).
            DMesh3[] twoBalls = { MakeSphere(Vector3d.Zero, 1.0, 6), MakeSphere(new Vector3d(1.0, 0, 0), 1.0, 6) };
            var (loopDedup, loopOff) = RunDifferential(twoBalls, Ops.Union, minMeshes: 2, minPatches: 1, chainDedup: true);
            var (loopNoDedup, _) = RunDifferential(twoBalls, Ops.Union, minMeshes: 2, minPatches: 1, chainDedup: false);
            var (loopExact, _) = RunDifferential(twoBalls, Ops.Union, minMeshes: 2, minPatches: 1, chainDedup: false, disableFilters: true);
            AssertBitIdentical(loopDedup, loopOff);
            AssertBitIdentical(loopNoDedup, loopOff);
            AssertBitIdentical(loopExact, loopOff);
            Assert.True(loopDedup.CellGraphChainReused > 0, "Expected closed-loop chain reuse");
            Assert.Equal(0, loopNoDedup.CellGraphChainReused);
            Assert.Equal(0, loopExact.CellGraphFastCase1);
            Assert.Equal(0, loopExact.CellGraphFastCase2);
            Assert.True(loopExact.CellGraphRadialFallbacks > 0);

            // (b) Open chains terminated by triple junctions: 3 mutually overlapping spheres.
            DMesh3[] threeBalls = {
                MakeSphere(new Vector3d(0, 0, 0), 1.0, 6),
                MakeSphere(new Vector3d(0.9, 0, 0), 1.0, 6),
                MakeSphere(new Vector3d(0.45, 0.75, 0), 1.0, 6)
            };
            var (openDedup, openOff) = RunDifferential(threeBalls, Ops.Union, minMeshes: 3, minPatches: 1, chainDedup: true);
            var (openNoDedup, _) = RunDifferential(threeBalls, Ops.Union, minMeshes: 3, minPatches: 1, chainDedup: false);
            var (openExact, _) = RunDifferential(threeBalls, Ops.Union, minMeshes: 3, minPatches: 1, chainDedup: false, disableFilters: true);
            AssertBitIdentical(openDedup, openOff);
            AssertBitIdentical(openNoDedup, openOff);
            AssertBitIdentical(openExact, openOff);
            Assert.True(openDedup.CellGraphChainReused > 0, "Expected open-chain reuse between triple junctions");
            Assert.Equal(0, openNoDedup.CellGraphChainReused);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CoplanarStacks_SameAndOppositeOrientations_AndRegionClipping_MatchPerPatch(bool regionClipping)
        {
            // Box A [0,1]^3 and Box B [1,2]x[0,1]x[0,1] share an opposite-facing coplanar face at x = 1;
            // Box C [0.5,1.5]x[0.25,0.75]x[-0.5,1.5] cuts transversally across the opposite-facing coplanar seam
            // (exercises Fast Case 1's exact ExactLimbSigns.Dot normal-orientation guard and multi-entry stack deltas),
            // and Box D [0,1]x[0,1]x[0,0.5] shares same-orientation coplanar faces with Box A (subdivided for RegionClipping flat edges).
            DMesh3[] boxes = {
                MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1), sub: 2),
                MakeBox(new Vector3d(1, 0, 0), new Vector3d(2, 1, 1), sub: 2),
                MakeBox(new Vector3d(0.5, 0.25, -0.5), new Vector3d(1.5, 0.75, 1.5), sub: 2),
                MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 0.5), sub: 3)
            };
            var (on, off) = RunDifferential(boxes, Ops.Union, minMeshes: 1, minPatches: 1, regionClipping: regionClipping);
            AssertBitIdentical(on, off);

            // Also check Intersection and Difference on the same coplanar stack fixture.
            var (onDiff, offDiff) = RunDifferential(boxes, Ops.Difference, minMeshes: 1, minPatches: 1, regionClipping: regionClipping);
            AssertBitIdentical(onDiff, offDiff);
        }

        [Fact]
        public void FastCase1_OppositeNormalOppositeHalfPlanes_FiresAndMatchesPerPatch()
        {
            // Box A [0,1]x[0,1]x[0,1] (bottom face on z=0, y>0, normal -z) and inverted Box B [0,1]x[-1,0]x[0,1]
            // (bottom face on z=0, y<0, normal +z because reversed!) meet along edge (0,0,0)->(1,0,0) with SAME
            // CanonicalPlane, OPPOSITE half-planes, opposite source normals (ndot = -1), and SAME edge direction (di*dj = +1).
            // Box C [0,1]x[0,1]x[-1,0] provides the second opposite-half-plane pair on y=0 (z>0 vs z<0).
            // Fast Case 1 fires on (0,0,0)->(1,0,0) ONLY when cg_opposite_half_planes checks ndot * (di * dj) < 0.
            DMesh3 a = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1));
            DMesh3 b = MakeBox(new Vector3d(0, -1, 0), new Vector3d(1, 0, 1));
            b.ReverseOrientation(false);
            DMesh3 c = MakeBox(new Vector3d(0, 0, -1), new Vector3d(1, 1, 0));

            var (on, off) = RunDifferential(new[] { a, b, c }, Ops.Union, minMeshes: 3, minPatches: 1, chainDedup: false);
            AssertBitIdentical(on, off);
            Assert.True(on.CellGraphFastCase1 > 0, "Expected Fast Case 1 hit on opposite-normal opposite-half-plane edge");
        }

        static DMesh3 MakeCubeWithDiagonals(double lo, double hi, bool flipDiagonals)
        {
            var m = new DMesh3();
            // 8 corners of [lo, hi]^3
            int v000 = m.AppendVertex(new Vector3d(lo, lo, lo));
            int v100 = m.AppendVertex(new Vector3d(hi, lo, lo));
            int v110 = m.AppendVertex(new Vector3d(hi, hi, lo));
            int v010 = m.AppendVertex(new Vector3d(lo, hi, lo));
            int v001 = m.AppendVertex(new Vector3d(lo, lo, hi));
            int v101 = m.AppendVertex(new Vector3d(hi, lo, hi));
            int v111 = m.AppendVertex(new Vector3d(hi, hi, hi));
            int v011 = m.AppendVertex(new Vector3d(lo, hi, hi));
            void Quad(int a, int b, int c, int d)
            {
                if (!flipDiagonals) {
                    m.AppendTriangle(a, b, c);
                    m.AppendTriangle(a, c, d);
                } else {
                    m.AppendTriangle(a, b, d);
                    m.AppendTriangle(b, c, d);
                }
            }
            // Outward CCW quads on all 6 faces
            Quad(v000, v010, v110, v100); // -z
            Quad(v001, v101, v111, v011); // +z
            Quad(v000, v100, v101, v001); // -y
            Quad(v010, v011, v111, v110); // +y
            Quad(v000, v001, v011, v010); // -x
            Quad(v100, v110, v111, v101); // +x
            return m;
        }

        [Fact]
        public void RegionClipping_CentroidOnFlatDiagonal_DoesNotDoubleCountStack()
        {
            // Congruent cubes [0,2]^3 with opposite diagonals on every face: every representative face triangle of mesh 0
            // has its centroid strictly ON mesh 1's uncut flat diagonal under RegionClipping=true, so both triangles of
            // mesh 1's face land in stack[i]. Mesh 2 touches only the +z face (z=2), leaving the -z face (lowest patch id)
            // completely uncut so DFS crosses the -z opposite-diagonal wall FIRST into the interior cell; without
            // region_listed_before, w[1] is double-counted as 2 instead of 1.
            DMesh3 a = MakeCubeWithDiagonals(0, 2, flipDiagonals: false);
            DMesh3 b = MakeCubeWithDiagonals(0, 2, flipDiagonals: true);
            DMesh3 c = MakeBox(new Vector3d(0.4, 0.4, 1.2), new Vector3d(1.6, 1.6, 2.0));

            var (on, off) = RunDifferential(new[] { a, b, c }, Ops.Union, minMeshes: 3, minPatches: 1, regionClipping: true);
            AssertBitIdentical(on, off);
            var (onPred, offPred) = RunDifferential(new[] { a, b, c }, Ops.Union, minMeshes: 3, minPatches: 1, regionClipping: true,
                predicate: w => w[0] == 1 && w[1] == 1 && w[2] == 0);
            AssertBitIdentical(onPred, offPred);
        }

        [Fact]
        public void OppositeFacingExactDuplicateStack_ZeroNetDelta_MatchesPerPatch()
        {
            // Two identical boxes with opposite orientations (net stack delta = 0 everywhere on their shared boundary)
            // plus a third overlapping box.
            DMesh3 a = MakeBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            DMesh3 b = MakeBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            b.ReverseOrientation(false);
            DMesh3 c = MakeBox(new Vector3d(0.4, 0.4, 0.4), new Vector3d(1.4, 1.4, 1.4));
            var (on, off) = RunDifferential(new[] { a, b, c }, Ops.Union, minMeshes: 1, minPatches: 1);
            AssertBitIdentical(on, off);
        }

        [Fact]
        public void FastCase2ConvexCrease_AndReflexAndHighDegreeFallbacks_MatchPerPatch()
        {
            // (a) Convex transverse degree-4 crease: two wedges sharing the z-axis edge (0,0,-1)->(0,0,1)
            // at non-collinear angles 0°, 80°, 170°, 260° (all four dihedral gaps < 180°, no opposite half-plane pairs -> Fast Case 2!).
            DMesh3 w1 = MakeWedge(0.0, 80.0 * Math.PI / 180.0);
            DMesh3 w2 = MakeWedge(170.0 * Math.PI / 180.0, 260.0 * Math.PI / 180.0);
            DMesh3 crossBox = MakeBox(new Vector3d(-0.5, -0.5, -0.4), new Vector3d(0.5, 0.5, 0.4));
            var (onFc2, offFc2) = RunDifferential(new[] { w1, w2, crossBox }, Ops.Union, minMeshes: 1, minPatches: 1);
            AssertBitIdentical(onFc2, offFc2);
            Assert.True(onFc2.CellGraphFastCase2 > 0, "Expected Fast Case 2 convex degree-4 crease hits");

            // (b) Reflex dihedral gap (> 180°): wedges at [0°, 30°] and [50°, 80°] leave a 280° reflex gap -> must fall back to radial_order.
            DMesh3 r1 = MakeWedge(0.0, 30.0 * Math.PI / 180.0);
            DMesh3 r2 = MakeWedge(50.0 * Math.PI / 180.0, 80.0 * Math.PI / 180.0);
            var (onRef, offRef) = RunDifferential(new[] { r1, r2 }, Ops.Union, minMeshes: 2, minPatches: 1);
            AssertBitIdentical(onRef, offRef);
            Assert.True(onRef.CellGraphRadialFallbacks > 0, "Expected radial_order fallback on reflex degree-4 edge");

            // (c) High-degree (>= 6) edge: 3 wedges sharing the z-axis edge.
            DMesh3 h1 = MakeWedge(0.0, 50.0 * Math.PI / 180.0);
            DMesh3 h2 = MakeWedge(110.0 * Math.PI / 180.0, 160.0 * Math.PI / 180.0);
            DMesh3 h3 = MakeWedge(220.0 * Math.PI / 180.0, 280.0 * Math.PI / 180.0);
            var (onHi, offHi) = RunDifferential(new[] { h1, h2, h3 }, Ops.Union, minMeshes: 3, minPatches: 1);
            AssertBitIdentical(onHi, offHi);
            Assert.True(onHi.CellGraphRadialFallbacks > 0, "Expected radial_order fallback on degree-6 edge");
        }

        [Fact]
        public void NestedConcentricShells_AndDisjointClusters_AnchorEveryComponentExactly()
        {
            // Concentric shell 0: [0,10]^3, inner cavity shell 1: [2,8]^3 (reversed), core shell 2: [4,6]^3,
            // plus a disjoint overlapping cluster 3 & 4 far away at x in [20, 23].
            DMesh3 outer = MakeBox(new Vector3d(0, 0, 0), new Vector3d(10, 10, 10));
            DMesh3 cavity = MakeBox(new Vector3d(2, 2, 2), new Vector3d(8, 8, 8));
            cavity.ReverseOrientation(false);
            DMesh3 core = MakeBox(new Vector3d(4, 4, 4), new Vector3d(6, 6, 6));
            DMesh3 far1 = MakeSphere(new Vector3d(20, 0, 0), 1.0, 4);
            DMesh3 far2 = MakeSphere(new Vector3d(21.1, 0, 0), 1.0, 4);

            var (on, off) = RunDifferential(new[] { outer, cavity, core, far1, far2 }, Ops.Union, minMeshes: 3, minPatches: 1);
            AssertBitIdentical(on, off);
            // 3 nested non-intersecting shells + 1 intersecting 2-sphere cluster = 4 connected cell-graph components.
            Assert.Equal(4, on.CellGraphAnchorRays);

            // Also test custom parity predicate that depends on every nested winding number.
            var (onXor, offXor) = RunDifferential(new[] { outer, cavity, core, far1, far2 }, Ops.Union, minMeshes: 3, minPatches: 1,
                predicate: w => ((w[0] + w[1] + w[2] + w[3] + w[4]) & 1) != 0);
            AssertBitIdentical(onXor, offXor);
        }

        [Fact]
        public void NonUnionOperations_AndActivationGates_WorkAsSpecified()
        {
            DMesh3[] boxes = {
                MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2)),
                MakeBox(new Vector3d(0.5, 0.5, 0.5), new Vector3d(2.5, 2.5, 2.5)),
                MakeBox(new Vector3d(1.0, 0.0, 0.5), new Vector3d(3.0, 2.0, 2.5))
            };

            // Intersection, Difference (CullOutsideA = false so 4A-1 runs), AtLeast(2), XOR
            var (onInt, offInt) = RunDifferential(boxes, Ops.Intersection, minMeshes: 3, minPatches: 1, cullOutsideA: false);
            AssertBitIdentical(onInt, offInt);

            var (onDiff, offDiff) = RunDifferential(boxes, Ops.Difference, minMeshes: 3, minPatches: 1, cullOutsideA: false);
            AssertBitIdentical(onDiff, offDiff);

            var (onAt2, offAt2) = RunDifferential(boxes, Ops.Union, minMeshes: 3, minPatches: 1,
                predicate: w => (w[0] > 0 ? 1 : 0) + (w[1] > 0 ? 1 : 0) + (w[2] > 0 ? 1 : 0) >= 2);
            AssertBitIdentical(onAt2, offAt2);

            var (onXor, offXor) = RunDifferential(boxes, Ops.Union, minMeshes: 3, minPatches: 1,
                predicate: w => ((w[0] > 0 ? 1 : 0) + (w[1] > 0 ? 1 : 0) + (w[2] > 0 ? 1 : 0)) % 2 == 1);
            AssertBitIdentical(onXor, offXor);

            // Gate 1: CullOutsideA = true with actually culled triangles (arr.CulledCount > 0) -> 4A-1 MUST NOT activate.
            DMesh3[] cullFixture = {
                MakeBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2)),
                MakeBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2)),
                MakeBox(new Vector3d(10, 10, 10), new Vector3d(12, 12, 12)) // entirely outside A -> culled!
            };
            var cullOp = new ExactMeshBoolean(CloneAll(cullFixture), Ops.Difference) {
                CullOutsideA = true, CellGraphMinMeshes = 3, CellGraphMinPatches = 1
            };
            Assert.True(cullOp.Compute());
            Assert.True(cullOp.Counts["t3a_culled"] > 0);
            Assert.False(cullOp.UsedCellGraph, "4A-1 must stay off when arr.CulledCount > 0");
            AssertValidClosedMesh(cullOp.Result);

            // Gate 2: Default binary boolean (nm == 2 < CellGraphMinMeshes == 3) -> 0% overhead, 4A-1 MUST NOT activate.
            DMesh3[] twoSpheres = { MakeSphere(Vector3d.Zero, 1.0, 6), MakeSphere(new Vector3d(0.8, 0, 0), 1.0, 6) };
            var binOp = new ExactMeshBoolean(twoSpheres[0], twoSpheres[1], Ops.Union);
            Assert.True(binOp.Compute());
            Assert.False(binOp.UsedCellGraph, "Binary booleans must not activate 4A-1 by default");
            AssertValidClosedMesh(binOp.Result);

            // Gate 3: Below CellGraphMinPatches -> 4A-1 MUST NOT activate.
            var smallOp = new ExactMeshBoolean(CloneAll(boxes), Ops.Union);
            Assert.True(smallOp.Compute());
            Assert.True(smallOp.Patches < smallOp.CellGraphMinPatches);
            Assert.False(smallOp.UsedCellGraph);
            AssertValidClosedMesh(smallOp.Result);

            // Gate 4: Open input -> 4A-1 MUST NOT activate.
            DMesh3 openBox = MakeBox(new Vector3d(0.5, 0.5, 0.5), new Vector3d(2.5, 2.5, 2.5));
            openBox.RemoveTriangle(0, false, false);
            var openOp = new ExactMeshBoolean(new[] { MakeBox(Vector3d.Zero, new Vector3d(2, 2, 2)), openBox, MakeBox(new Vector3d(1, 0, 0.5), new Vector3d(3, 2, 2.5)) }, Ops.Union) {
                AllowOpenMeshes = true, CellGraphMinMeshes = 3, CellGraphMinPatches = 1
            };
            Assert.True(openOp.Compute());
            Assert.False(openOp.UsedCellGraph, "4A-1 must stay off when any input is open");

            // Gate 5: Sheet role (sheetRole != null) with CullOutsideA = false -> 4A-1 MUST NOT activate.
            var sheet = new DMesh3();
            int s0 = sheet.AppendVertex(new Vector3d(-1, -1, 1));
            int s1 = sheet.AppendVertex(new Vector3d(3, -1, 1));
            int s2 = sheet.AppendVertex(new Vector3d(3, 3, 1));
            int s3 = sheet.AppendVertex(new Vector3d(-1, 3, 1));
            sheet.AppendTriangle(s0, s1, s2);
            sheet.AppendTriangle(s0, s2, s3);
            var sheetOp = new ExactMeshBoolean(new[] {
                MakeBox(Vector3d.Zero, new Vector3d(2, 2, 2)),
                sheet,
                MakeBox(new Vector3d(0.5, 0.5, 0.2), new Vector3d(1.5, 1.5, 1.8))
            }, Ops.Difference) {
                Roles = new List<ExactMeshBoolean.InputRole> { ExactMeshBoolean.InputRole.Solid, ExactMeshBoolean.InputRole.Sheet, ExactMeshBoolean.InputRole.Solid },
                CullOutsideA = false,
                CellGraphMinMeshes = 3,
                CellGraphMinPatches = 1
            };
            Assert.True(sheetOp.Compute(), sheetOp.Error ?? sheetOp.Status.ToString());
            Assert.False(sheetOp.UsedCellGraph, "4A-1 must stay off when sheetRole != null");
            AssertValidClosedMesh(sheetOp.Result);
        }

        [Fact]
        public void SelfTouchingDegree4Edge_ExcludedFromChainDedup_MatchesPerPatch()
        {
            // Two subdivided boxes touching edge-to-edge along the 3-segment vertical edge (1,1,0)->(1,1,2):
            // each segment along that edge has degree 4 with only 2 distinct cgPatch IDs (2 pieces from box A's single
            // cgPatch and 2 from box B's single cgPatch), exercising the §2.4 self-touching 4-distinct-cgPatch guard.
            DMesh3 a = MakeBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 2), sub: 3);
            DMesh3 b = MakeBox(new Vector3d(1, 1, 0), new Vector3d(2, 2, 2), sub: 3);
            DMesh3 c = MakeBox(new Vector3d(4, 4, 0), new Vector3d(5, 5, 1));

            var (on, off) = RunDifferential(new[] { a, b, c }, Ops.Union, minMeshes: 3, minPatches: 1, chainDedup: true);
            AssertBitIdentical(on, off);
            Assert.Equal(0, on.CellGraphChainReused);
            Assert.True(on.CellGraphFastCase1 + on.CellGraphFastCase2 + on.CellGraphRadialFallbacks > 0);
        }

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void SimilarityAll_CellGraphMatchesPerPatchBitForBit(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3[] raw = {
                MakeSphere(Vector3d.Zero, 1.0, 4),
                MakeSphere(new Vector3d(0.9, 0.2, 0.1), 1.0, 4),
                MakeSphere(new Vector3d(0.4, 0.8, -0.2), 1.0, 4)
            };
            DMesh3[] xformed = raw.Select(m => Invariance.Transformed(m, s)).ToArray();
            var (on, off) = RunDifferential(xformed, Ops.Union, minMeshes: 3, minPatches: 1);
            AssertBitIdentical(on, off);
        }

        [Fact]
        public void Reuse_AndSerialEqualsParallel_Determinism()
        {
            DMesh3[] balls = MakeDense104(6);
            var reused = new ExactMeshBoolean(CloneAll(balls), Ops.Union) {
                RecordCertificate = true,
                TrackFaceProvenance = true,
                CellGraphMinMeshes = 3,
                CellGraphMinPatches = 1
            };
            Assert.True(reused.Compute());
            Assert.True(reused.UsedCellGraph);
            string firstBits = MeshBits(reused.Result);
            int firstCells = reused.CellGraphCells;
            int firstAnchors = reused.CellGraphAnchorRays;

            // Toggle OFF on same instance -> stale cell-graph diagnostics must clear.
            reused.CellGraphMinMeshes = int.MaxValue;
            Assert.True(reused.Compute());
            Assert.False(reused.UsedCellGraph);
            Assert.Equal(0, reused.CellGraphCells);
            Assert.Equal(0, reused.CellGraphAnchorRays);
            Assert.False(reused.Counts.ContainsKey("cell_graph_cells"));
            Assert.Equal(firstBits, MeshBits(reused.Result));

            // Invalid input on same instance -> resets cleanly.
            reused.CellGraphMinMeshes = 3;
            reused.SkipMeshOutput = true;
            reused.RetainClassification = false;
            Assert.False(reused.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.InvalidInput, reused.Status);
            Assert.False(reused.UsedCellGraph);
            Assert.Equal(0, reused.CellGraphCells);

            // Toggle back ON with SkipMeshOutput = false -> bit-identical to first run.
            reused.SkipMeshOutput = false;
            Assert.True(reused.Compute());
            Assert.True(reused.UsedCellGraph);
            Assert.Equal(firstCells, reused.CellGraphCells);
            Assert.Equal(firstAnchors, reused.CellGraphAnchorRays);
            Assert.Equal(firstBits, MeshBits(reused.Result));

            // Serial vs parallel determinism.
            var serial = new ExactMeshBoolean(CloneAll(balls), Ops.Union) {
                RecordCertificate = true,
                TrackFaceProvenance = true,
                ArrangementSingleShard = true,
                CellGraphMinMeshes = 3,
                CellGraphMinPatches = 1
            };
            Assert.True(serial.Compute());
            Assert.True(serial.UsedCellGraph);
            Assert.Equal(firstBits, MeshBits(serial.Result));
            Assert.Equal(firstCells, serial.CellGraphCells);
            Assert.Equal(firstAnchors, serial.CellGraphAnchorRays);
        }

        [Fact]
        public void Cancellation_InCellGraph_StopsWithoutResult()
        {
            DMesh3[] balls = MakeDense104(12);
            var freeOp = new ExactMeshBoolean(CloneAll(balls), Ops.Union) {
                CellGraphMinMeshes = 3,
                CellGraphMinPatches = 64
            };
            Assert.True(freeOp.Compute());
            Assert.True(freeOp.UsedCellGraph);
            string freeBits = MeshBits(freeOp.Result);

            // Cancel asynchronously as soon as UsedCellGraph flips true (entering classify_cell_graph) across a few
            // short delays, so the cancellation checks inside classify_cell_graph are genuinely exercised.
            int[] delaysMs = { 0, 0, 1, 2 };
            for (int attempt = 0; attempt < delaysMs.Length; ++attempt) {
                using var cts = new CancellationTokenSource();
                var op = new ExactMeshBoolean(CloneAll(balls), Ops.Union) {
                    CellGraphMinMeshes = 3,
                    CellGraphMinPatches = 64,
                    Cancellation = cts.Token
                };
                int delay = delaysMs[attempt];
                bool done = false;
                var watcher = new Thread(() => {
                    while (!Volatile.Read(ref done)) {
                        if (op.UsedCellGraph) {
                            if (delay > 0)
                                Thread.Sleep(delay);
                            cts.Cancel();
                            return;
                        }
                        Thread.SpinWait(64);
                    }
                });
                watcher.IsBackground = true;
                watcher.Start();
                bool ok = op.Compute();
                Volatile.Write(ref done, true);
                watcher.Join();

                if (ok) {
                    Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, op.Status);
                    Assert.Equal(freeBits, MeshBits(op.Result));
                } else {
                    Assert.Equal(ExactMeshBoolean.BooleanStatus.Cancelled, op.Status);
                    Assert.Null(op.Result);
                    // Reuse the cancelled instance without cancellation -> must match free result bit-for-bit.
                    op.Cancellation = CancellationToken.None;
                    Assert.True(op.Compute());
                    Assert.True(op.UsedCellGraph);
                    Assert.Equal(freeBits, MeshBits(op.Result));
                }
            }
        }

        [Fact]
        public void RederiveProvenance_StaticHelper_MatchesInstanceAndPreservesGroups()
        {
            DMesh3 a = MakeBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            a.EnableTriangleGroups(10);
            DMesh3 b = MakeBox(new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 1.5));
            b.EnableTriangleGroups(20);
            var op = new ExactMeshBoolean(a, b, Ops.Union) {
                TrackFaceProvenance = true,
                PreserveTriangleGroups = true,
                GroupOffsets = new[] { 0, 100 }
            };
            Assert.True(op.Compute());
            AssertValidClosedMesh(op.Result);
            Assert.NotNull(op.ResultProvenance);

            var beforeTris = new Index3i[op.Result.MaxTriangleID];
            for (int tid = 0; tid < beforeTris.Length; ++tid)
                beforeTris[tid] = op.Result.IsTriangle(tid) ? op.Result.GetTriangle(tid) : new Index3i(-1, -1, -1);

            var copy = new DMesh3(op.Result);
            copy.EnableTriangleGroups(0);
            TriangleProvenance[] rederived = ExactMeshBoolean.RederiveProvenance(
                copy, new[] { a, b }, beforeTris, op.ResultProvenance, 0.0,
                preserveTriangleGroups: true, groupOffsets: new[] { 0, 100 });

            Assert.Equal(ProvenanceBits(op.ResultProvenance), ProvenanceBits(rederived));
            foreach (int tid in copy.TriangleIndices())
                Assert.Equal(op.Result.GetTriangleGroup(tid), copy.GetTriangleGroup(tid));
        }
    }
}
