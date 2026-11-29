using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    public class ExactMeshBooleanTests
    {
        static DMesh3 Box(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            var box = new Box3d(new Vector3d((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2), new Vector3d((x1 - x0) / 2, (y1 - y0) / 2, (z1 - z0) / 2));
            DMesh3 mesh = new TrivialBox3Generator() { Box = box }.Generate().MakeDMesh();
            // exact corners (center +- extent can round)
            foreach (int vid in mesh.VertexIndices().ToArray()) {
                Vector3d v = mesh.GetVertex(vid);
                mesh.SetVertex(vid, new Vector3d(v.x < box.Center.x ? x0 : x1, v.y < box.Center.y ? y0 : y1, v.z < box.Center.z ? z0 : z1));
            }
            Assert.True(Volume(mesh) > 0);
            return mesh;
        }

        static DMesh3 Sphere(Vector3d center, double radius, int edgeVertices = 12)
        {
            DMesh3 mesh = new Sphere3Generator_NormalizedCube() { Radius = radius, EdgeVertices = edgeVertices }.Generate().MakeDMesh();
            MeshTransforms.Translate(mesh, center);
            return mesh;
        }

        static double Volume(DMesh3 mesh)
        {
            return MeshMeasurements.VolumeArea(mesh, mesh.TriangleIndices(), mesh.GetVertex).x;
        }

        static DMesh3 Run(DMesh3 a, DMesh3 b, Ops op, bool expectClosed = true, int expectSelfPairs = -1)
        {
            var boolean = new ExactMeshBoolean(a, b, op);
            Assert.True(boolean.Compute(), boolean.Error);
            if (expectSelfPairs >= 0)
                Assert.Equal(expectSelfPairs, boolean.SelfIntersectingPairs);
            DMesh3 r = boolean.Result;
            Assert.True(r.CheckValidity(true, FailMode.ReturnOnly), "invalid mesh");
            // (DMesh3.IsClosed() is false for an empty mesh)
            if (expectClosed && r.TriangleCount > 0) {
                Assert.True(r.IsClosed(), $"{op}: {MeshIterators.BoundaryEdges(r).Count()} boundary edges");
                Assert.Equal(0, boolean.NonManifoldTriangles);
            }
            return r;
        }


        [Fact]
        public void Boxes_GeneralPosition_ExactVolumes()
        {
            DMesh3 a = Box(0, 0, 0, 1, 1, 1), b = Box(0.5, 0.25, -0.5, 1.5, 0.75, 0.5);
            // overlap 0.5 x 0.5 x 0.5
            Assert.Equal(1.0 + 0.5 - 0.125, Volume(Run(a, b, Ops.Union)), 12);
            Assert.Equal(0.125, Volume(Run(a, b, Ops.Intersection)), 12);
            Assert.Equal(1.0 - 0.125, Volume(Run(a, b, Ops.Difference)), 12);
            Assert.Equal(0.5 - 0.125, Volume(Run(b, a, Ops.Difference)), 12);
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(Run(a, b, Ops.Union)));
        }

        [Fact]
        public void Boxes_CoplanarFaces()
        {
            // b shares the planes y = 0, y = 1, z = 0, z = 1 with a
            DMesh3 a = Box(0, 0, 0, 1, 1, 1), b = Box(0.5, 0, 0, 1.5, 1, 1);
            DMesh3 union = Run(a, b, Ops.Union);
            Assert.Equal(1.5, Volume(union), 12);
            Assert.Equal(0.5, Volume(Run(a, b, Ops.Intersection)), 12);
            Assert.Equal(0.5, Volume(Run(a, b, Ops.Difference)), 12);
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(union));
            // the union is a box: all faces are axis-aligned and on its boundary
            foreach (int vid in union.VertexIndices()) {
                Vector3d v = union.GetVertex(vid);
                Assert.True(v.x == 0 || v.x == 1.5 || v.y == 0 || v.y == 1 || v.z == 0 || v.z == 1, v.ToString());
            }
        }

        [Fact]
        public void Boxes_PartlyCoplanar_Staircase()
        {
            // touching and coplanar in several planes at once
            DMesh3 a = Box(0, 0, 0, 2, 2, 1), b = Box(1, 1, 0, 3, 3, 2);
            Assert.Equal(4 + 8 - 1, Volume(Run(a, b, Ops.Union)), 12);
            Assert.Equal(1, Volume(Run(a, b, Ops.Intersection)), 12);
            Assert.Equal(3, Volume(Run(a, b, Ops.Difference)), 12);
            Assert.Equal(7, Volume(Run(b, a, Ops.Difference)), 12);
        }

        [Fact]
        public void IdenticalMeshes()
        {
            DMesh3 a = Sphere(Vector3d.Zero, 1);
            double v = Volume(a);
            Assert.Equal(v, Volume(Run(a, new DMesh3(a), Ops.Union)), 12);
            Assert.Equal(v, Volume(Run(a, new DMesh3(a), Ops.Intersection)), 12);
            DMesh3 diff = Run(a, new DMesh3(a), Ops.Difference);
            Assert.Equal(0, diff.TriangleCount);
        }

        [Fact]
        public void TouchingFaces()
        {
            DMesh3 a = Box(0, 0, 0, 1, 1, 1), b = Box(1, 0, 0, 2, 1, 1);
            DMesh3 union = Run(a, b, Ops.Union);
            Assert.Equal(2.0, Volume(union), 12);
            Assert.Equal(0, Run(a, b, Ops.Intersection).TriangleCount);
            Assert.Equal(1.0, Volume(Run(a, b, Ops.Difference)), 12);
        }

        [Fact]
        public void DisjointAndNested()
        {
            DMesh3 a = Sphere(Vector3d.Zero, 2), far = Sphere(new Vector3d(10, 0, 0), 1), inner = Sphere(new Vector3d(0.1, 0.2, 0.3), 1);
            double va = Volume(a), vf = Volume(far), vi = Volume(inner);
            Assert.Equal(va + vf, Volume(Run(a, far, Ops.Union)), 9);
            Assert.Equal(0, Run(a, far, Ops.Intersection).TriangleCount);
            Assert.Equal(va, Volume(Run(a, far, Ops.Difference)), 9);
            Assert.Equal(va, Volume(Run(a, inner, Ops.Union)), 9);
            Assert.Equal(vi, Volume(Run(a, inner, Ops.Intersection)), 9);
            DMesh3 shell = Run(a, inner, Ops.Difference);
            Assert.Equal(va - vi, Volume(shell), 9);
            Assert.Equal(a.TriangleCount + inner.TriangleCount, shell.TriangleCount);
            // a cavity, not a second part (volume and triangle count do not tell them apart)
            SolidBetti.AssertEqual(1, 0, 1, shell, "a - inner");
        }

        static Quaterniond RandomRotation(Random rand)
        {
            var axis = new Vector3d(rand.NextDouble() - 0.5, rand.NextDouble() - 0.5, rand.NextDouble() - 0.5).Normalized;
            return new Quaterniond(axis, rand.NextDouble() * 360);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        public void RotatedShapes_VolumeIdentities(int seed)
        {
            var rand = new Random(seed);
            DMesh3 a = (seed % 2 == 0) ? Sphere(Vector3d.Zero, 1, 10) : Box(-1, -1, -1, 1, 1, 1);
            DMesh3 b = Sphere(new Vector3d(0.6, 0.3, -0.2), 0.9, 8);
            MeshTransforms.Rotate(a, Vector3d.Zero, RandomRotation(rand));
            MeshTransforms.Rotate(b, new Vector3d(0.6, 0.3, -0.2), RandomRotation(rand));
            // clean inputs: neighbouring triangles only touch, no pair of a mesh intersects itself
            DMesh3 union = Run(a, b, Ops.Union, expectSelfPairs: 0), inter = Run(a, b, Ops.Intersection), diff = Run(a, b, Ops.Difference);
            double va = Volume(a), vb = Volume(b);
            // inclusion-exclusion holds exactly for the exact result, here up to the rounding of new vertices
            Assert.Equal(va + vb, Volume(union) + Volume(inter), 9);
            Assert.Equal(va, Volume(diff) + Volume(inter), 9);
            Assert.True(Volume(inter) > 0.1);
            foreach (DMesh3 r in new[] { union, inter, diff })
                Assert.Equal(0, MeshRepairMetrics.SelfIntersections(r));
        }

        [Fact]
        public void NearlyCoincident_ShiftedByOneUlp()
        {
            DMesh3 a = Sphere(Vector3d.Zero, 1, 8);
            DMesh3 b = new DMesh3(a);
            foreach (int vid in b.VertexIndices().ToArray()) {
                Vector3d v = b.GetVertex(vid);
                b.SetVertex(vid, new Vector3d(v.x + 1e-15, v.y, v.z));
            }
            double va = Volume(a);
            DMesh3 union = Run(a, b, Ops.Union), inter = Run(a, b, Ops.Intersection);
            Assert.Equal(va, Volume(union), 9);
            Assert.Equal(va, Volume(inter), 9);
        }

        [Fact]
        public void LargeCoordinates()
        {
            double x = 500000.123, y = 5700000.456;
            DMesh3 a = Box(x, y, 100, x + 10, y + 10, 110), b = Box(x + 5, y + 2.5, 105, x + 15, y + 7.5, 115);
            Assert.Equal(1000 + 500 - 125, Volume(Run(a, b, Ops.Union)), 6);
            Assert.Equal(125, Volume(Run(a, b, Ops.Intersection)), 6);
        }

        [Fact]
        public void TinyCoordinate_GridBeyondTheDoubleRange()
        {
            // a coordinate of 1e-300 makes the grid unit about 2^-1050: the grid coordinates of the other points
            // (and their approximations) are beyond the double range; coincident points from different
            // constructions (the coplanar faces) must still be merged
            DMesh3 a = Box(0, 0, 0, 2, 2, 1), b = Box(1, 1, 0, 3, 3, 2);
            MeshEditor.Append(a, Box(1e-300, 5, 5, 1, 6, 6));
            Assert.Equal(4 + 8 - 1 + 1, Volume(Run(a, b, Ops.Union)), 12);
            Assert.Equal(1, Volume(Run(a, b, Ops.Intersection)), 12);
            Assert.Equal(3 + 1, Volume(Run(a, b, Ops.Difference)), 12);
            Assert.Equal(7, Volume(Run(b, a, Ops.Difference)), 12);
        }

        [Fact]
        public void SharedVerticesAndEdges()
        {
            // b is a corner of a, cut out by a box with the same corner: shared vertex and coplanar faces
            DMesh3 a = Box(0, 0, 0, 1, 1, 1), b = Box(0, 0, 0, 0.5, 0.5, 0.5);
            Assert.Equal(1.0, Volume(Run(a, b, Ops.Union)), 12);
            Assert.Equal(0.125, Volume(Run(a, b, Ops.Intersection)), 12);
            Assert.Equal(0.875, Volume(Run(a, b, Ops.Difference)), 12);
        }

        static DMesh3 Tetra(Vector3d a, Vector3d b, Vector3d c, Vector3d d)
        {
            DMesh3 m = new DMesh3();
            foreach (Vector3d v in new[] { a, b, c, d }) m.AppendVertex(v);
            m.AppendTriangle(0, 2, 1); m.AppendTriangle(0, 1, 3); m.AppendTriangle(1, 2, 3); m.AppendTriangle(0, 3, 2);
            if (Volume(m) < 0) {
                m.ReverseOrientation();
            }
            return m;
        }

        [Fact]
        public void SameBox_DifferentTriangulation()
        {
            // mirrored copy: the same box, with the other face diagonals (coplanar crossing triangles everywhere)
            DMesh3 a = Box(0, 0, 0, 1, 1, 1), b = new DMesh3(a);
            foreach (int vid in b.VertexIndices().ToArray()) {
                Vector3d v = b.GetVertex(vid);
                b.SetVertex(vid, new Vector3d(1 - v.x, v.y, v.z));
            }
            b.ReverseOrientation();
            Assert.Equal(1.0, Volume(b), 12);
            Assert.Equal(1.0, Volume(Run(a, b, Ops.Union)), 12);
            Assert.Equal(1.0, Volume(Run(a, b, Ops.Intersection)), 12);
            Assert.Equal(0, Run(a, b, Ops.Difference).TriangleCount);
        }

        [Fact]
        public void TetraVertexOnFaceAndEdge()
        {
            DMesh3 cube = Box(0, 0, 0, 1, 1, 1);
            // one vertex exactly on the top face, one exactly on a top edge, penetrating
            DMesh3 t = Tetra(new Vector3d(0.5, 0.5, 1), new Vector3d(0.25, 0, 1), new Vector3d(0.75, 0.25, 0.5), new Vector3d(0.5, 0.5, 2));
            double vc = Volume(cube), vt = Volume(t);
            DMesh3 union = Run(cube, t, Ops.Union), inter = Run(cube, t, Ops.Intersection), diff = Run(cube, t, Ops.Difference);
            Assert.Equal(vc + vt, Volume(union) + Volume(inter), 12);
            Assert.Equal(vc, Volume(diff) + Volume(inter), 12);
            Assert.True(Volume(inter) > 0);
            foreach (DMesh3 r in new[] { union, inter, diff })
                Assert.Equal(0, MeshRepairMetrics.SelfIntersections(r));
        }

        [Fact]
        public void TouchingAtVertexOnly()
        {
            DMesh3 cube = Box(0, 0, 0, 1, 1, 1);
            DMesh3 t = Tetra(new Vector3d(0.5, 0.5, 1), new Vector3d(0, 0, 2), new Vector3d(1, 0, 2), new Vector3d(0.5, 1, 2));
            DMesh3 union = Run(cube, t, Ops.Union);
            Assert.Equal(Volume(cube) + Volume(t), Volume(union), 12);
            Assert.Equal(cube.TriangleCount + 2 + t.TriangleCount, union.TriangleCount);    // the top face gets the touching vertex
            Assert.Equal(0, Run(cube, t, Ops.Intersection).TriangleCount);
        }

        [Fact]
        public void CubesTouchingAlongAnEdge_Union()
        {
            // four triangles meet at the shared edge: the result is split there into two manifold sheets
            DMesh3 a = Box(0, 0, 0, 1, 1, 1), b = Box(1, 1, 0, 2, 2, 1);
            var boolean = new ExactMeshBoolean(a, b, Ops.Union);
            Assert.True(boolean.Compute());
            DMesh3 r = boolean.Result;
            Assert.Equal(2.0, Volume(r), 12);
            Assert.Equal(24, r.TriangleCount);
            Assert.True(r.IsClosed());
            Assert.Equal(1, boolean.NonManifoldEdges);
            Assert.Equal(0, boolean.NonManifoldTriangles);
            Assert.Equal(16, r.VertexCount);        // the two edge vertices are duplicated
            var comps = new MeshConnectedComponents(r);
            comps.FindConnectedT();
            Assert.Equal(2, comps.Count);
            long prediction = boolean.Counts["predicted_pieces"];
            boolean.EnableEarlyPieceBudgetCheck = true;
            boolean.RegionClipping = false;     // the early check runs only while region clipping is off
            boolean.ArrangementPreDecideCoplanar = false;
            boolean.MaxPieces = prediction;
            Assert.True(boolean.Compute(), boolean.Error);
            Assert.Equal("", Invariance.Difference(r, boolean.Result));
            boolean.MaxPieces = prediction - 1;
            Assert.False(boolean.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.BudgetExceeded, boolean.Status);
            Assert.Equal(prediction, boolean.Counts["piece_lower_bound"]);
            Assert.False(boolean.Counts.ContainsKey("predicted_pieces"));
            Assert.Null(boolean.Result);
        }

        // two unit cubes in a checkerboard (touching along the vertical edge x = y = 1) between two slabs that
        // overlap them: the solid is connected around both ends of the contact, so they cannot be duplicated
        internal static DMesh3[] PinchedSolid()
        {
            return new[] { Box(0, 0, 0, 1, 1, 1), Box(1, 1, 0, 2, 2, 1), Box(0, 0, -1, 2, 2, 0.25), Box(0, 0, 0.75, 2, 2, 2) };
        }
        const double PinchedVolume = 2 * 4 * 1.25 + 2 * 0.5;     // the slabs and the cubes between them

        static void AssertClosedManifold(ExactMeshBoolean boolean, double volume)
        {
            DMesh3 r = boolean.Result;
            Assert.True(r.IsClosed(), "open edges: " + r.EdgeIndices().Count(e => r.IsBoundaryEdge(e)));
            Assert.Equal(0, boolean.NonManifoldTriangles);
            Assert.True(boolean.SplitNonManifoldEdges > 0);
            Assert.True(r.CheckValidity(false, FailMode.ReturnOnly));
            Assert.Equal(volume, Volume(r), 9);
            Assert.True(ExactMeshBoolean.IsWindingClosed(r));
        }

        [Fact]
        public void SolidTouchingItselfAlongAnEdge_Resolve()
        {
            // the contact edge has four pieces whose pairs get the same end vertices: each pair gets the edge split
            // at a vertex of its own, instead of two pieces cut loose (a hole)
            var boolean = new ExactMeshBoolean(Merge(PinchedSolid()), new DMesh3(), Ops.Union);
            Assert.True(boolean.Compute());
            AssertClosedManifold(boolean, PinchedVolume);
            Assert.Equal(1, boolean.SplitNonManifoldEdges);
        }

        [Fact]
        public void SolidTouchingItselfAlongAnEdge_UnionOfTwoMeshes()
        {
            var parts = PinchedSolid();
            var boolean = new ExactMeshBoolean(Merge(parts[0], parts[2], parts[3]), parts[1], Ops.Union);
            Assert.True(boolean.Compute());
            AssertClosedManifold(boolean, PinchedVolume);
            // the difference (the second cube, which is inside the slabs and between them, removed) has no contact left
            var diff = new ExactMeshBoolean(Merge(parts[0], parts[2], parts[3]), parts[1], Ops.Difference);
            Assert.True(diff.Compute());
            Assert.True(diff.Result.IsClosed());
            Assert.Equal(0, diff.SplitNonManifoldEdges);
            Assert.Equal(PinchedVolume - 1, Volume(diff.Result), 9);
        }

        [Fact]
        public void SolidTouchingItselfAlongAnEdge_RobustRepairResolvesExactly()
        {
            // the repair separates the coincident split vertices (by 1e-4 of the distance to their neighbours): clean,
            // and the volume up to that
            var r = new gs.MeshRobustRepair(Merge(PinchedSolid())) { RepairF = (m) => new DMesh3(m) };
            Assert.True(r.Apply());
            Assert.True(r.UsedExactResolve, r.ExactResolveReason);
            Assert.Equal("", gs.MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.InRange(Volume(r.Mesh), PinchedVolume * (1 - 1e-5), PinchedVolume);
        }

        [Fact]
        public void SolidsTouchingAlongEdges_FromSelfIntersectingInput()
        {
            // the solid of four boxes in a 2 x 2 checkerboard (in z both layers): six edges where solids touch
            DMesh3 a = Merge(Box(0, 0, 0, 1, 1, 1), Box(1, 1, 0, 2, 2, 1), Box(0, 1, 1, 1, 2, 2), Box(1, 0, 1, 2, 1, 2));
            var boolean = new ExactMeshBoolean(a, new DMesh3(), Ops.Union);
            Assert.True(boolean.Compute());
            Assert.True(boolean.Result.IsClosed());
            Assert.Equal(4.0, Volume(boolean.Result), 12);
            Assert.True(boolean.NonManifoldEdges > 0);
        }

        internal static DMesh3 Merge(params DMesh3[] parts)
        {
            DMesh3 m = new DMesh3();
            foreach (DMesh3 p in parts)
                MeshEditor.Append(m, p);
            return m;
        }

        static DMesh3 Reversed(DMesh3 m)
        {
            DMesh3 r = new DMesh3(m);
            r.ReverseOrientation();
            return r;
        }

        // the solid of one mesh (where its winding number is positive), by a union with a far away box
        static DMesh3 SolidOf(DMesh3 m, out int farTris)
        {
            DMesh3 far = Box(100, 100, 100, 101, 101, 101);
            farTris = far.TriangleCount;
            return Run(m, far, Ops.Union);
        }

        [Fact]
        public void SelfIntersectingMesh_TwoOverlappingBoxes()
        {
            DMesh3 a = Merge(Box(0, 0, 0, 1, 1, 1), Box(0.5, 0.25, 0.25, 1.5, 0.75, 0.75));
            DMesh3 solid = SolidOf(a, out int farTris);
            Assert.Equal(1 + 0.25 - 0.125 + 1, Volume(solid), 12);      // + 1: the far box
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(solid));
            // and as the second operand
            DMesh3 b = Box(-0.5, -0.5, -0.5, 0.5, 0.5, 0.5);
            DMesh3 inter = Run(b, a, Ops.Intersection);
            Assert.Equal(0.125, Volume(inter), 12);
        }

        [Fact]
        public void NestedShells_SameOrientation_AndInverted()
        {
            DMesh3 outer = Box(0, 0, 0, 3, 3, 3), inner = Box(1, 1, 1, 2, 2, 2);
            // winding number 2 inside the inner box: still solid, the inner shell disappears
            DMesh3 nested = SolidOf(Merge(outer, inner), out int farTris);
            Assert.Equal(27 + 1, Volume(nested), 12);
            Assert.Equal(outer.TriangleCount + farTris, nested.TriangleCount);
            // inverted inner shell: a cavity (winding number 0)
            DMesh3 cavity = SolidOf(Merge(outer, Reversed(inner)), out farTris);
            Assert.Equal(27 - 1 + 1, Volume(cavity), 12);
            Assert.Equal(outer.TriangleCount + inner.TriangleCount + farTris, cavity.TriangleCount);
            // the hollow box and the far box, with one cavity
            SolidBetti.AssertEqual(2, 0, 1, cavity, "inverted inner shell");
        }

        [Fact]
        public void DuplicatedFaces_AreOutputOnce()
        {
            DMesh3 box = Box(0, 0, 0, 1, 1, 1);
            DMesh3 doubled = SolidOf(Merge(box, new DMesh3(box)), out int farTris);
            Assert.Equal(2.0, Volume(doubled), 12);
            Assert.Equal(box.TriangleCount + farTris, doubled.TriangleCount);
        }

        [Fact]
        public void DoubleSidedInnerSheet_IsRemoved()
        {
            // a square sheet inside the box, with both orientations: winding number unchanged across it
            DMesh3 sheet = new DMesh3();
            sheet.AppendVertex(new Vector3d(0.2, 0.2, 0.5)); sheet.AppendVertex(new Vector3d(0.8, 0.2, 0.5));
            sheet.AppendVertex(new Vector3d(0.8, 0.8, 0.5)); sheet.AppendVertex(new Vector3d(0.2, 0.8, 0.5));
            sheet.AppendTriangle(0, 1, 2); sheet.AppendTriangle(0, 2, 3);
            DMesh3 a = Merge(Box(0, 0, 0, 1, 1, 1), sheet, Reversed(sheet));
            Assert.True(ExactMeshBoolean.IsWindingClosed(a));
            Assert.False(a.IsClosed());
            DMesh3 solid = SolidOf(a, out int farTris);
            Assert.Equal(2.0, Volume(solid), 12);
            Assert.Equal(12 + farTris, solid.TriangleCount);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void SelfIntersectingInputs_VolumeIdentities(int seed)
        {
            // each operand is the union of two overlapping rotated boxes, merged without resolving
            var rand = new Random(seed);
            Func<Vector3d, double, DMesh3> rbox = (c, h) => {
                DMesh3 m = Box(c.x - h, c.y - h, c.z - h, c.x + h, c.y + h, c.z + h);
                MeshTransforms.Rotate(m, c, RandomRotation(rand));
                return m;
            };
            DMesh3 a = Merge(rbox(Vector3d.Zero, 1), rbox(new Vector3d(0.8, 0.3, 0), 0.7));
            DMesh3 b = Merge(rbox(new Vector3d(0.4, 0.9, 0.2), 0.8), rbox(new Vector3d(-0.3, 0.5, 0.6), 0.6));
            int ft;
            double va = Volume(SolidOf(a, out ft)) - 1, vb = Volume(SolidOf(b, out ft)) - 1;
            DMesh3 union = Run(a, b, Ops.Union), inter = Run(a, b, Ops.Intersection), diff = Run(a, b, Ops.Difference);
            Assert.Equal(va + vb, Volume(union) + Volume(inter), 9);
            Assert.Equal(va, Volume(diff) + Volume(inter), 9);
            Assert.True(Volume(inter) > 0.05);
            foreach (DMesh3 r in new[] { union, inter, diff })
                Assert.Equal(0, MeshRepairMetrics.SelfIntersections(r));
        }

        [Fact]
        public void InsideOutMesh_HasEmptySolid()
        {
            // winding number -1 inside: not part of the solid (like MeshWindingNumberBoolean, gwn > 0.5)
            DMesh3 solid = SolidOf(Reversed(Box(0, 0, 0, 1, 1, 1)), out int farTris);
            Assert.Equal(farTris, solid.TriangleCount);
            Assert.Equal(1.0, Volume(solid), 12);
        }

        // replace triangle (p, q, r) by (p, m, r), (m, q, r) with m the midpoint of p-q; the neighbour across p-q
        // keeps the whole edge (T-junction), a degenerate triangle (m, p, q) balances the edges
        static void SplitWithTJunction(DMesh3 mesh, int tid, int p, int q)
        {
            Index3i t = mesh.GetTriangle(tid);
            int r = t.a + t.b + t.c - p - q;
            int m = mesh.AppendVertex((mesh.GetVertex(p) + mesh.GetVertex(q)) / 2);
            mesh.RemoveTriangle(tid, false, false);
            Assert.True(mesh.AppendTriangle(p, m, r) >= 0);
            Assert.True(mesh.AppendTriangle(m, q, r) >= 0);
            Assert.True(mesh.AppendTriangle(m, p, q) >= 0);
            Assert.True(ExactMeshBoolean.IsWindingClosed(mesh));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void DegenerateTriangle_ClosingATJunction(bool onCrease)
        {
            // on the diagonal of the top face (coplanar neighbour), or on a box edge (neighbour on another face)
            DMesh3 box = Box(0, 0, 0, 1, 1, 1);
            int top = box.TriangleIndices().First(t => box.GetTriCentroid(t).z == 1);
            Index3i tri = box.GetTriangle(top);
            for (int k = 0; k < 3; ++k) {
                int p = tri[k], q = tri[(k + 1) % 3];
                Vector3d u = box.GetVertex(p), v = box.GetVertex(q);
                bool diagonal = u.x != v.x && u.y != v.y;
                if (diagonal != onCrease) {
                    SplitWithTJunction(box, top, p, q);
                    break;
                }
            }
            DMesh3 solid = SolidOf(box, out int farTris);
            Assert.Equal(2.0, Volume(solid), 12);
            Assert.Equal(12 + 1 + 1 + farTris, solid.TriangleCount);    // the split, and the neighbour split at m
        }

        [Fact]
        public void GeneralizedWinding_MatchesExactForClosedMeshes()
        {
            var rand = new Random(4);
            Func<Vector3d, double, DMesh3> rbox = (c, h) => {
                DMesh3 m = Box(c.x - h, c.y - h, c.z - h, c.x + h, c.y + h, c.z + h);
                MeshTransforms.Rotate(m, c, RandomRotation(rand));
                return m;
            };
            var cases = new List<Tuple<DMesh3, DMesh3>>() {
                Tuple.Create(Box(0, 0, 0, 1, 1, 1), Box(0.5, 0.25, -0.5, 1.5, 0.75, 0.5)),
                Tuple.Create(Box(0, 0, 0, 1, 1, 1), Box(0.5, 0, 0, 1.5, 1, 1)),                                 // coplanar
                Tuple.Create(Merge(Box(0, 0, 0, 3, 3, 3), Box(1, 1, 1, 2, 2, 2)), Box(1.5, 1.5, 1.5, 4, 4, 4)),     // nested
                Tuple.Create(Merge(rbox(Vector3d.Zero, 1), rbox(new Vector3d(0.8, 0.3, 0), 0.7)), Sphere(new Vector3d(0.3, 0.4, 0.2), 0.9, 8)),
            };
            foreach (var c in cases) {
                foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                    // (RegionClipping = false: the triangle counts are compared. The exact path culls the pieces outside the first mesh, which keeps the
                    // regions of a culled triangle on the old clips, the generalized path does not cull and clips whole regions: the same surface, a different
                    // triangulation, eg 12 against 21 triangles for the intersection of the coplanar boxes. The volumes are compared with the default below.)
                    var exact = new ExactMeshBoolean(c.Item1, c.Item2, op) { AllowOpenMeshes = true, RegionClipping = false };
                    // (both paths for meshes without exact winding numbers: fast winding numbers, and the Antipodal Method,
                    // which a mesh with no boundary segments takes by default; the coplanar case has stacks)
                    var gen = new ExactMeshBoolean(c.Item1, c.Item2, op) { AllowOpenMeshes = true, ForceGeneralizedWinding = true, AntipodalMaxBoundarySegments = 0, RegionClipping = false };
                    var ant = new ExactMeshBoolean(c.Item1, c.Item2, op) { AllowOpenMeshes = true, ForceGeneralizedWinding = true, RegionClipping = false };
                    var genOn = new ExactMeshBoolean(c.Item1, c.Item2, op) { AllowOpenMeshes = true, ForceGeneralizedWinding = true, AntipodalMaxBoundarySegments = 0 };
                    var antOn = new ExactMeshBoolean(c.Item1, c.Item2, op) { AllowOpenMeshes = true, ForceGeneralizedWinding = true };
                    Assert.True(exact.Compute() && gen.Compute() && ant.Compute() && genOn.Compute() && antOn.Compute());
                    // (the fast winding number counted a centroid on a flat edge of a region twice: the intersection of the coplanar boxes was open)
                    foreach (var on in new[] { genOn, antOn })
                        Assert.Equal(Volume(exact.Result), Volume(on.Result), 12);
                    // (the inputs are closed: the results are closed and manifold, not only as closed as the old rule's)
                    foreach (var on in new[] { genOn, antOn })
                        Assert.True(on.Result.IsClosed() && on.Result.CheckValidity(true, FailMode.ReturnOnly), $"case {cases.IndexOf(c)} {op}");
                    Assert.False(gen.ExactWindingA || gen.ExactWindingB);
                    Assert.Equal(0, gen.Counts["antipodal_meshes"]);
                    Assert.Equal(2, ant.Counts["antipodal_meshes"]);
                    foreach (var g in new[] { gen, ant }) {
                        Assert.Equal(exact.Result.TriangleCount, g.Result.TriangleCount);
                        Assert.Equal(Volume(exact.Result), Volume(g.Result), 12);
                    }
                }
            }
        }

        [Fact]
        public void Resolve_SelfIntersectingMesh()
        {
            DMesh3 a = Merge(Box(0, 0, 0, 1, 1, 1), Box(0.5, 0.25, 0.25, 1.5, 0.75, 0.75), Box(2, 2, 2, 3, 3, 3), Box(2.2, 2.2, 2.2, 2.8, 2.8, 2.8));
            DMesh3 r = ExactMeshBoolean.Resolve(a);
            Assert.True(r.IsClosed());
            Assert.True(r.CheckValidity(true, FailMode.ReturnOnly));
            Assert.Equal(1 + 0.25 - 0.125 + 1, Volume(r), 12);
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(r));
            // a clean mesh is returned unchanged
            DMesh3 box = Box(0, 0, 0, 1, 1, 1);
            Assert.Equal(box.TriangleCount, ExactMeshBoolean.Resolve(box).TriangleCount);
        }

        [Fact]
        public void FloatingPointFilters_DoNotChangeTheResult()
        {
            // nearly degenerate configurations, where the filters often cannot decide
            var rand = new Random(9);
            DMesh3 s1 = Sphere(Vector3d.Zero, 1, 10), s2 = Sphere(Vector3d.Zero, 1, 10);
            foreach (int vid in s2.VertexIndices().ToArray())
                s2.SetVertex(vid, s2.GetVertex(vid) + new Vector3d(1e-15, 0, 0));
            DMesh3 rot = Box(-1, -1, -1, 1, 1, 1);
            MeshTransforms.Rotate(rot, Vector3d.Zero, RandomRotation(rand));
            var cases = new List<Tuple<DMesh3, DMesh3>>() {
                Tuple.Create(Box(0, 0, 0, 1, 1, 1), Box(0.5, 0, 0, 1.5, 1, 1)),
                Tuple.Create(s1, s2),
                Tuple.Create(rot, Sphere(new Vector3d(0.5, 0.2, 0.1), 1, 9)),
                Tuple.Create(Box(500000, 5700000, 0, 500010, 5700010, 10), Box(500005, 5700002.5, 5, 500015, 5700007.5, 15)),
            };
            // exact volumes of the box cases: unit boxes overlapping by half, and boxes at UTM coordinates
            // overlapping in 5 x 5 x 5
            var volumes = new Dictionary<Tuple<int, Ops>, double>() {
                { Tuple.Create(0, Ops.Union), 1.5 }, { Tuple.Create(0, Ops.Difference), 0.5 },
                { Tuple.Create(3, Ops.Union), 1000 + 500 - 125 }, { Tuple.Create(3, Ops.Difference), 1000 - 125 },
            };
            for (int ci = 0; ci < cases.Count; ++ci) {
                var c = cases[ci];
                foreach (Ops op in new[] { Ops.Union, Ops.Difference }) {
                    var fast = new ExactMeshBoolean(c.Item1, c.Item2, op);
                    var exact = new ExactMeshBoolean(c.Item1, c.Item2, op) { DisableFilters = true };
                    Assert.True(fast.Compute() && exact.Compute());
                    DMesh3 a = fast.Result, b = exact.Result;
                    // (the difference of the sphere and its 1e-15 shifted copy may be empty)
                    if (b.TriangleCount > 0)
                        ResultChecks.AssertClosed(b, $"case {ci} {op}");
                    double vol;
                    if (volumes.TryGetValue(Tuple.Create(ci, op), out vol))
                        Assert.Equal(vol, ResultChecks.Volume(b), 6);
                    Assert.Equal(b.TriangleCount, a.TriangleCount);
                    Assert.Equal(b.VertexCount, a.VertexCount);
                    foreach (int vid in b.VertexIndices())
                        Assert.Equal(b.GetVertex(vid), a.GetVertex(vid));
                    foreach (int tid in b.TriangleIndices())
                        Assert.Equal(b.GetTriangle(tid), a.GetTriangle(tid));
                }
            }
        }

        [Fact]
        public void Result_IsDeterministic()
        {
            // the arrangement runs in parallel: the result must not depend on the thread timing
            var rand = new Random(12);
            DMesh3 a = Sphere(Vector3d.Zero, 1, 16), b = Box(-0.5, -0.5, -0.5, 0.5, 0.5, 0.5);
            MeshTransforms.Rotate(b, Vector3d.Zero, RandomRotation(rand));
            DMesh3 coplanarA = Box(0, 0, 0, 2, 2, 1), coplanarB = Box(1, 1, 0, 3, 3, 2);
            foreach (var c in new[] { Tuple.Create(a, b), Tuple.Create(coplanarA, coplanarB) }) {
                DMesh3 first = null;
                for (int run = 0; run < 4; ++run) {
                    var op = new ExactMeshBoolean(c.Item1, c.Item2, Ops.Union);
                    Assert.True(op.Compute());
                    if (first == null) {
                        first = op.Result;
                        ResultChecks.AssertClosed(first);
                        continue;
                    }
                    Assert.Equal(first.VertexCount, op.Result.VertexCount);
                    Assert.Equal(first.TriangleCount, op.Result.TriangleCount);
                    foreach (int vid in first.VertexIndices())
                        Assert.Equal(first.GetVertex(vid), op.Result.GetVertex(vid));
                    foreach (int tid in first.TriangleIndices())
                        Assert.Equal(first.GetTriangle(tid), op.Result.GetTriangle(tid));
                }
            }
        }

        // triangles as sorted list of coordinate triples (each rotated to start at its smallest vertex)
        static List<string> TriangleSet(DMesh3 m)
        {
            var list = new List<string>();
            foreach (int tid in m.TriangleIndices()) {
                Index3i t = m.GetTriangle(tid);
                var v = new[] { m.GetVertex(t.a), m.GetVertex(t.b), m.GetVertex(t.c) };
                int k = 0;
                for (int i = 1; i < 3; ++i)
                    if (v[i].x < v[k].x || (v[i].x == v[k].x && (v[i].y < v[k].y || (v[i].y == v[k].y && v[i].z < v[k].z)))) k = i;
                list.Add(string.Join(" ", Enumerable.Range(0, 3).Select(i => v[(k + i) % 3].ToString())));
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        [Fact]
        public void Result_DoesNotDependOnVertexOrder()
        {
            // tetrahedra touching the top face of a box with their tips at 12 cocircular grid points (radius 5):
            // the face's triangulation is ambiguous, the insertion order of the points decides; it must follow
            // the geometry, not the point ids (which follow the vertex order)
            DMesh3 a = Box(0, 0, 0, 16, 16, 1);
            var tips = new List<Vector2d>();
            foreach (var d in new[] { new Vector2d(5, 0), new Vector2d(0, 5), new Vector2d(3, 4), new Vector2d(4, 3) })
                foreach (var s in new[] { new Vector2d(1, 1), new Vector2d(-1, 1), new Vector2d(1, -1), new Vector2d(-1, -1) }) {
                    var p = new Vector2d(8 + s.x * d.x, 8 + s.y * d.y);
                    if (tips.Contains(p) == false) tips.Add(p);
                }
            Assert.Equal(12, tips.Count);
            DMesh3 b = Merge(tips.Select(t => Tetra(new Vector3d(t.x, t.y, 1), new Vector3d(t.x - 0.4, t.y - 0.3, 2),
                new Vector3d(t.x + 0.4, t.y - 0.3, 2), new Vector3d(t.x, t.y + 0.5, 2))).ToArray());
            var rand = new Random(3);
            int[] perm = b.VertexIndices().OrderBy(v => rand.Next()).ToArray();
            DMesh3 shuffled = new DMesh3();
            var map = new Dictionary<int, int>();
            foreach (int vid in perm) map[vid] = shuffled.AppendVertex(b.GetVertex(vid));
            foreach (int tid in b.TriangleIndices()) {
                Index3i t = b.GetTriangle(tid);
                shuffled.AppendTriangle(map[t.a], map[t.b], map[t.c]);
            }
            DMesh3 r1 = Run(a, b, Ops.Union), r2 = Run(a, shuffled, Ops.Union);
            Assert.Equal(a.TriangleCount + 2 * 12 + b.TriangleCount, r1.TriangleCount);
            Assert.Equal(TriangleSet(r1), TriangleSet(r2));
        }

        [Fact]
        public void OpenMesh_ReturnsError_IfNotAllowed()
        {
            DMesh3 a = Box(0, 0, 0, 1, 1, 1), b = Box(0.5, 0.5, 0.5, 2, 2, 2);
            b.RemoveTriangle(b.TriangleIndices().First(), true, false);
            var boolean = new ExactMeshBoolean(a, b, Ops.Union) { AllowOpenMeshes = false };
            Assert.False(boolean.Compute());
            Assert.Contains("closed", boolean.Error);
        }

        [Fact]
        public void OpenMesh_GeneralizedWindingNumber()
        {
            // a box without its top face: its generalized winding number is close to 1 near the bottom
            DMesh3 open = Box(0, 0, 0, 2, 2, 2);
            foreach (int tid in open.TriangleIndices().Where(t => open.GetTriCentroid(t).z == 2).ToArray())
                open.RemoveTriangle(tid, true, false);
            Assert.False(ExactMeshBoolean.IsWindingClosed(open));
            DMesh3 inner = Box(0.5, 0.5, 0.25, 1.5, 1.5, 0.75);
            var boolean = new ExactMeshBoolean(inner, open, Ops.Intersection) { AllowOpenMeshes = true };
            Assert.True(boolean.Compute(), boolean.Error);
            Assert.True(boolean.ExactWindingA);
            Assert.False(boolean.ExactWindingB);
            Assert.Equal(inner.TriangleCount, boolean.Result.TriangleCount);
            Assert.Equal(Volume(inner), Volume(boolean.Result), 12);
            // a box crossing the open box's bottom: the part above the bottom is inside
            DMesh3 crossing = Box(0.5, 0.5, -0.5, 1.5, 1.5, 0.5);
            var cross = new ExactMeshBoolean(crossing, open, Ops.Intersection) { AllowOpenMeshes = true };
            Assert.True(cross.Compute(), cross.Error);
            Assert.Equal(0.5, Volume(cross.Result), 12);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(cross.Result));
            // the default: an open input without a role is refused, and the error names it (#1211 S3; before 2026-11-23 the
            // default was true and this ran with the generalized winding number)
            var refused = new ExactMeshBoolean(inner, open, Ops.Intersection);
            Assert.False(refused.AllowOpenMeshes);
            Assert.False(refused.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.OpenInput, refused.Status);
            Assert.Null(refused.Result);
            Assert.StartsWith("input mesh 1 is not closed", refused.Error);
        }

        [Theory]
        [InlineData(Ops.Union)]
        [InlineData(Ops.Intersection)]
        [InlineData(Ops.Difference)]
        public void OpenInput_WithoutARoleOrAllowOpenMeshes_IsRefusedByDefault(Ops op)
        {
            // an open cutting surface as the second operand, and an open box as the first: OpenInput with the defaults, for the
            // two-mesh and the n-ary constructor; with AllowOpenMeshes = true the same inputs run
            DMesh3 cube = Box(0, 0, 0, 1, 1, 1);
            var sheet = new DMesh3();
            int a = sheet.AppendVertex(new Vector3d(-1, -1, 0.5)), b = sheet.AppendVertex(new Vector3d(2, -1, 0.5)), c = sheet.AppendVertex(new Vector3d(2, 2, 0.5)), d = sheet.AppendVertex(new Vector3d(-1, 2, 0.5));
            sheet.AppendTriangle(a, b, c);
            sheet.AppendTriangle(a, c, d);
            foreach (var pair in new[] { new[] { cube, sheet }, new[] { sheet, cube } }) {
                var two = new ExactMeshBoolean(pair[0], pair[1], op);
                Assert.False(two.Compute());
                Assert.Equal(ExactMeshBoolean.BooleanStatus.OpenInput, two.Status);
                Assert.Null(two.Result);
                Assert.StartsWith("input mesh " + (pair[0] == sheet ? 0 : 1) + " is not closed", two.Error);
                Assert.Empty(two.OpenInputsWithoutEffect);
                var many = new ExactMeshBoolean(new[] { pair[0], pair[1], Box(3, 3, 3, 4, 4, 4) }, op);
                Assert.False(many.Compute());
                Assert.Equal(ExactMeshBoolean.BooleanStatus.OpenInput, many.Status);
                Assert.Null(many.Result);
                Assert.StartsWith("input mesh " + (pair[0] == sheet ? 0 : 1) + " is not closed", many.Error);
                // stated: the flat sheet encloses nothing (its generalized winding number stays below 1/2)
                var allowed = new ExactMeshBoolean(pair[0], pair[1], op) { AllowOpenMeshes = true };
                Assert.True(allowed.Compute(), allowed.Error);
                bool sheetFirst = pair[0] == sheet;
                // (the cube comes back for a union, and for a difference with the sheet as the tool; otherwise nothing)
                double expected = op == Ops.Union || (op == Ops.Difference && !sheetFirst) ? 1 : 0;
                Assert.Equal(expected, Volume(allowed.Result), 12);
                if (expected > 0)
                    Assert.Equal("", MeshRobustRepair.NotCleanReason(allowed.Result));
                else
                    Assert.Equal(0, allowed.Result.TriangleCount);
                Assert.Equal(new[] { sheetFirst ? 0 : 1 }, allowed.OpenInputsWithoutEffect);
                // reuse: a second Compute() on the instance gives the list again, not appended to
                Assert.True(allowed.Compute(), allowed.Error);
                Assert.Equal(expected, Volume(allowed.Result), 12);
                Assert.Equal(new[] { sheetFirst ? 0 : 1 }, allowed.OpenInputsWithoutEffect);
            }
            // the static helpers have no configure: null (the constructor is the way to state AllowOpenMeshes)
            if (op == Ops.Union)
                Assert.Null(ExactMeshBoolean.Union(new[] { cube, sheet }));
            if (op == Ops.Intersection)
                Assert.Null(ExactMeshBoolean.Intersection(new[] { cube, sheet }));
            // a sheet with its role is not an open input: accepted with the default
            if (op == Ops.Difference) {
                var role = new ExactMeshBoolean(new[] { cube, sheet }, op) { Roles = new List<ExactMeshBoolean.InputRole> { ExactMeshBoolean.InputRole.Solid, ExactMeshBoolean.InputRole.Sheet } };
                Assert.True(role.Compute(), role.Error);
                Assert.Equal(0.5, Volume(role.Result), 12);
                Assert.Empty(role.OpenInputsWithoutEffect);
            }
            // closed inputs are not affected
            var closed = new ExactMeshBoolean(cube, Box(0.5, 0.5, 0.5, 2, 2, 2), op);
            Assert.True(closed.Compute(), closed.Error);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(closed.Result));
        }

        [Fact]
        public void Resolve_StillTakesAnOpenMesh()
        {
            // a repair of one mesh: Resolve states AllowOpenMeshes itself, so the changed default does not refuse an open input
            DMesh3 open = Box(0, 0, 0, 2, 2, 2);
            foreach (int tid in open.TriangleIndices().Where(t => open.GetTriCentroid(t).z == 2).ToArray())
                open.RemoveTriangle(tid, true, false);
            DMesh3 r = ExactMeshBoolean.Resolve(open);
            Assert.NotNull(r);
            Assert.Equal(open.TriangleCount, r.TriangleCount);
            Assert.True(r.Vertices().All(v => v.IsFinite));
            Assert.False(ExactMeshBoolean.IsWindingClosed(r));       // (still the open box: nothing is closed for it)
            Assert.Equal(open.GetBounds().Max, r.GetBounds().Max);
            Assert.Equal(open.GetBounds().Min, r.GetBounds().Min);
        }
    }
}
