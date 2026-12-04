using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    // ExactMeshBoolean.SimplifyFlatRegions: new vertices inside flat regions and on straight edges are removed
    public class ExactPlanarSimplifyTests
    {
        static DMesh3 Box(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            var m = new DMesh3();
            for (int i = 0; i < 8; ++i)
                m.AppendVertex(new Vector3d((i & 1) == 0 ? x0 : x1, (i & 2) == 0 ? y0 : y1, (i & 4) == 0 ? z0 : z1));
            int[][] quads = { new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 } };
            foreach (int[] q in quads) {
                m.AppendTriangle(q[0], q[1], q[2]);
                m.AppendTriangle(q[0], q[2], q[3]);
            }
            return m;
        }

        static double Volume(DMesh3 mesh)
        {
            return MeshMeasurements.VolumeArea(mesh, mesh.TriangleIndices(), mesh.GetVertex).x;
        }

        static DMesh3 Run(DMesh3 a, DMesh3 b, Ops op, bool simplify = true)
        {
            var boolean = new ExactMeshBoolean(a, b, op) { SimplifyFlatRegions = simplify };
            Assert.True(boolean.Compute(), boolean.Error);
            DMesh3 r = boolean.Result;
            Assert.True(r.CheckValidity(true, FailMode.ReturnOnly), "invalid mesh");
            if (r.TriangleCount > 0)
                Assert.True(r.IsClosed(), $"{op}: {MeshIterators.BoundaryEdges(r).Count()} boundary edges");
            Assert.Equal(0, boolean.NonManifoldTriangles);
            return r;
        }

        // every vertex coordinate is one of the input coordinates (no rounded intersection points)
        static void AssertInputCoordinates(DMesh3 m, IEnumerable<double> values)
        {
            var set = new HashSet<double>(values);
            foreach (Vector3d v in m.Vertices())
                for (int k = 0; k < 3; ++k)
                    Assert.True(set.Contains(v[k]), $"vertex {v.x:R} {v.y:R} {v.z:R} is not an input coordinate");
        }

        [Fact]
        public void CubeColumn_CoplanarOverlap_OnlyInputCoordinates()
        {
            // the side faces overlap in the same planes: their diagonals cross at points that are not needed
            DMesh3 cur = Box(0, 0, 0, 1, 1, 1);
            foreach (double z in new[] { 0.9, 1.8 })
                cur = Run(cur, Box(0, 0, z, 1, 1, z + 1), Ops.Union);
            AssertInputCoordinates(cur, new[] { 0, 1, 0.9, 1.9, 1.8, 2.8 });
            Assert.Equal(2.8, Volume(cur), 12);
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(cur));
            // the box with the input corners on its vertical edges: 4 x 6 vertices on the side edges
            Assert.True(cur.VertexCount <= 24, $"{cur.VertexCount} vertices");
        }

        [Fact]
        public void CubeGrid_IteratedUnions_DoNotGrow()
        {
            // 3 x 3 x 3 overlapping cubes united one after the other: without the simplification the rounded
            // crossing points are split again by every following union and the triangle count explodes
            int n = 3;
            var coords = new List<double>();
            for (int i = 0; i < n; ++i) {
                coords.Add(0.9 * i);
                coords.Add(0.9 * i + 1);
            }
            DMesh3 cur = null;
            var counts = new List<int>();
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j)
                    for (int k = 0; k < n; ++k) {
                        DMesh3 c = Box(0.9 * i, 0.9 * j, 0.9 * k, 0.9 * i + 1, 0.9 * j + 1, 0.9 * k + 1);
                        cur = (cur == null) ? c : Run(cur, c, Ops.Union);
                        counts.Add(cur.TriangleCount);
                    }
            AssertInputCoordinates(cur, coords);
            double side = 0.9 * (n - 1) + 1;
            Assert.Equal(side * side * side, Volume(cur), 9);
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(cur));
            // at most the input corners on the faces of the box (2n - 1 values per coordinate)
            int perSide = 2 * n;
            Assert.True(cur.VertexCount <= 6 * perSide * perSide, $"{cur.VertexCount} vertices");
            Assert.True(cur.TriangleCount <= 2 * cur.VertexCount, $"{cur.TriangleCount} triangles");
        }

        [Fact]
        public void StraightEdge_CrossingPointRemoved()
        {
            // the boxes' front faces (y = 0) overlap, the diagonal of one crosses the bottom edge region of the
            // other: crossing points on the straight edges of the union are removed, the input corners stay
            DMesh3 a = Box(0, 0, 0, 2, 1, 1), b = Box(1, 0, 0.5, 3, 1, 1.5);
            DMesh3 off = Run(a, b, Ops.Union, simplify: false), on = Run(a, b, Ops.Union);
            Assert.Equal(Volume(off), Volume(on), 12);
            AssertInputCoordinates(on, new[] { 0, 1, 2, 3, 0.5, 1.5 });
            Assert.True(on.TriangleCount < off.TriangleCount);
            Assert.Equal(0, MeshRepairMetrics.SelfIntersections(on));
            Assert.Equal(1 * 2 * 1 + 2 * 1 * 1 - 1 * 1 * 0.5, Volume(on), 12);
        }

        [Fact]
        public void AllOperations_SameVolumeAsWithoutSimplification()
        {
            var rand = new Random(5);
            for (int iter = 0; iter < 20; ++iter) {
                // boxes on a coarse grid: many coplanar faces and collinear edges, some touching
                Func<double> r = () => rand.Next(0, 5) * 0.3;
                DMesh3 a = Box(r(), r(), r(), 1.5 + r(), 1.5 + r(), 1.5 + r());
                DMesh3 b = Box(r(), r(), r(), 1.5 + r(), 1.5 + r(), 1.5 + r());
                foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                    var boolean = new ExactMeshBoolean(a, b, op);
                    Assert.True(boolean.Compute());
                    var plain = new ExactMeshBoolean(a, b, op) { SimplifyFlatRegions = false };
                    Assert.True(plain.Compute());
                    Assert.Equal(Volume(plain.Result), Volume(boolean.Result), 9);
                    Assert.True(boolean.Result.TriangleCount <= plain.Result.TriangleCount);
                    if (boolean.Result.TriangleCount > 0)
                        Assert.Equal(plain.Result.IsClosed(), boolean.Result.IsClosed());
                    Assert.Equal(0, MeshRepairMetrics.SelfIntersections(boolean.Result));
                }
            }
        }

        [Fact]
        public void CurvedMeshes_InputVerticesKept()
        {
            // no flat regions with new points: the input vertices that are on the result are all kept
            DMesh3 a = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 10 }.Generate().MakeDMesh();
            DMesh3 b = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 10 }.Generate().MakeDMesh();
            MeshTransforms.Translate(b, new Vector3d(0.7, 0.2, 0.1));
            DMesh3 off = Run(a, b, Ops.Union, simplify: false), on = Run(a, b, Ops.Union);
            Assert.Equal(Volume(off), Volume(on), 12);
            var verts = new HashSet<Vector3d>(on.Vertices());
            foreach (DMesh3 m in new[] { a, b })
                foreach (Vector3d v in m.Vertices())
                    if (off.Vertices().Contains(v))
                        Assert.Contains(v, verts);
        }

        // A box standing on the top face of a larger one, turned by 45 degrees so that its bottom edges cross the top
        // edges of the larger box: the difference is the larger box, and all the crossing points (on the top face
        // and on its edges between the top and the sides) are removed again. The top face gets triangles from both
        // inputs, whose planes have opposite normals (the bottom of the small box, flipped): one region.
        [Fact]
        public void Difference_BoxStandingOnTheTop_IsTheBox()
        {
            DMesh3 a = Box(0, 0, 0, 2, 2, 1);
            DMesh3 b = Box(-1.2, -1.2, 1, 1.2, 1.2, 2);
            MeshTransforms.Rotate(b, Vector3d.Zero, new Quaterniond(Vector3d.AxisZ, 45));
            MeshTransforms.Translate(b, new Vector3d(1, 1, 0));
            // (the corners of b are outside the top face, its edges cross the face's edges)
            Assert.True(b.Vertices().All(v => v.x < 0 || v.x > 2 || v.y < 0 || v.y > 2));
            var boolean = new ExactMeshBoolean(a, b, Ops.Difference);
            Assert.True(boolean.Compute(), boolean.Error);
            DMesh3 r = boolean.Result;
            var plain = new ExactMeshBoolean(a, b, Ops.Difference) { SimplifyFlatRegions = false };
            Assert.True(plain.Compute());
            Assert.True(plain.Result.VertexCount > 8, "the case has no points to remove");
            Assert.Equal(plain.Result.VertexCount - 8, boolean.RemovedVertices);
            Assert.Equal(8, r.VertexCount);
            Assert.Equal(12, r.TriangleCount);
            Assert.True(r.IsClosed());
            Assert.Equal(4.0, Volume(r), 12);
            AssertInputCoordinates(r, new[] { 0.0, 1, 2 });
        }

        // the triangles of each flat region of the simplified result are (nearly) Delaunay: the point opposite an edge
        // inside a region is not inside the circumcircle of the triangle on the other side (relative margin 1e-9,
        // below which the simplification leaves nearly cocircular cases as they are). Only for results where every
        // region was retriangulated: the flips start at the new triangles, and triangles of the arrangement that no
        // removal touches stay as they are (on random boxes, eg, some are not Delaunay).
        static void AssertFlatRegionsDelaunay(DMesh3 m)
        {
            int checkedEdges = 0;
            foreach (int e in m.EdgeIndices()) {
                Index2i et = m.GetEdgeT(e);
                if (et.b == DMesh3.InvalidID || m.GetTriNormal(et.a).Distance(m.GetTriNormal(et.b)) > 1e-9)
                    continue;
                Index2i ev = m.GetEdgeV(e);
                Index2i ov = m.GetEdgeOpposingV(e);
                Vector3d a = m.GetVertex(ev.a), b = m.GetVertex(ev.b), p = m.GetVertex(ov.a), q = m.GetVertex(ov.b);
                // circumcentre of a, b, p in their plane
                Vector3d ab = b - a, ap = p - a, n = ab.Cross(ap);
                Vector3d ctr = a + (ap.LengthSquared * n.Cross(ab) + ab.LengthSquared * ap.Cross(n)) / (2 * n.LengthSquared);
                double rad = ctr.Distance(a);
                Assert.True(ctr.Distance(q) >= rad * (1 - 1e-9), $"edge {a}-{b} (p {p}, q {q}): opposite point {(rad - ctr.Distance(q)) / rad:E2} inside the circumcircle");
                checkedEdges++;
            }
            Assert.True(checkedEdges > 0);
        }

        [Fact]
        public void Simplified_FlatRegionsAreDelaunay()
        {
            DMesh3 cur = Box(0, 0, 0, 1, 1, 1);
            foreach (double z in new[] { 0.9, 1.8 })
                cur = Run(cur, Box(0, 0, z, 1, 1, z + 1), Ops.Union);
            AssertFlatRegionsDelaunay(cur);
            AssertFlatRegionsDelaunay(Run(Box(0, 0, 0, 2, 1, 1), Box(1, 0, 0.5, 3, 1, 1.5), Ops.Union));
        }

        // Build an ExactMeshArrangement from one mesh and create an ExactPlanarSimplify input from its triangles.
        static void BuildSimplifyInput(DMesh3 mesh, Func<Vector3d, bool> keepVertex, out ExactMeshArrangement arr,
            out List<Index3i> tris, out List<int> source, out List<bool> flipped, out bool[] keep)
        {
            arr = new ExactMeshArrangement(new List<DMesh3> { mesh });
            arr.Compute();
            tris = new List<Index3i>(mesh.TriangleCount);
            source = new List<int>(mesh.TriangleCount);
            flipped = new List<bool>(mesh.TriangleCount);
            keep = new bool[arr.PointCount];
            foreach (int vid in mesh.VertexIndices())
                keep[arr.Canonical(arr.VertexPoints[0][vid])] = keepVertex(mesh.GetVertex(vid));
            for (int t = 0; t < mesh.TriangleCount; ++t) {
                Index3i f = mesh.GetTriangle(t);
                tris.Add(new Index3i(
                    arr.Canonical(arr.VertexPoints[0][f.a]),
                    arr.Canonical(arr.VertexPoints[0][f.b]),
                    arr.Canonical(arr.VertexPoints[0][f.c])));
                source.Add(arr.MeshTriangles[0][t]);
                flipped.Add(false);
            }
        }

        // Build a closed box subdivided on all 6 faces with nx x ny grids so every face has many interior removable
        // points AND straight crease points along its 12 edges (with optional crease points kept or removable).
        static DMesh3 SubdividedBox(double x0, double y0, double z0, double x1, double y1, double z1, int div)
        {
            var m = new DMesh3();
            var map = new Dictionary<(int, int, int), int>();
            Func<int, int, int, int> vert = (ix, iy, iz) => {
                var key = (ix, iy, iz);
                if (map.TryGetValue(key, out int id))
                    return id;
                double x = x0 + (x1 - x0) * ix / div;
                double y = y0 + (y1 - y0) * iy / div;
                double z = z0 + (z1 - z0) * iz / div;
                id = m.AppendVertex(new Vector3d(x, y, z));
                map[key] = id;
                return id;
            };
            Action<int, int, int, int> quad = (a, b, c, d) => {
                m.AppendTriangle(a, b, c);
                m.AppendTriangle(a, c, d);
            };
            for (int u = 0; u < div; ++u)
                for (int v = 0; v < div; ++v) {
                    // z = 0 (-z normal)
                    quad(vert(u, v, 0), vert(u, v + 1, 0), vert(u + 1, v + 1, 0), vert(u + 1, v, 0));
                    // z = div (+z normal)
                    quad(vert(u, v, div), vert(u + 1, v, div), vert(u + 1, v + 1, div), vert(u, v + 1, div));
                    // y = 0 (-y normal)
                    quad(vert(u, 0, v), vert(u + 1, 0, v), vert(u + 1, 0, v + 1), vert(u, 0, v + 1));
                    // y = div (+y normal)
                    quad(vert(u, div, v), vert(u, div, v + 1), vert(u + 1, div, v + 1), vert(u + 1, div, v));
                    // x = 0 (-x normal)
                    quad(vert(0, u, v), vert(0, u, v + 1), vert(0, u + 1, v + 1), vert(0, u + 1, v));
                    // x = div (+x normal)
                    quad(vert(div, u, v), vert(div, u + 1, v), vert(div, u + 1, v + 1), vert(div, u, v + 1));
                }
            return m;
        }

        // Assert two ExactPlanarSimplify runs produced bit-identical results and diagnostics.
        static void AssertBitIdentical(ExactPlanarSimplify serial, ExactPlanarSimplify parallel,
            List<Index3i> sRes, List<Index3i> pRes)
        {
            Assert.Equal(serial.Removed, parallel.Removed);
            Assert.Equal(serial.Flips, parallel.Flips);
            Assert.Equal(serial.EarTests, parallel.EarTests);
            Assert.Equal(serial.EarExactOrients, parallel.EarExactOrients);
            Assert.Equal(serial.Tris.Count, parallel.Tris.Count);
            for (int i = 0; i < serial.Tris.Count; ++i)
                Assert.Equal(serial.Tris[i], parallel.Tris[i]);
            Assert.Equal(sRes.Count, pRes.Count);
            for (int i = 0; i < sRes.Count; ++i)
                Assert.Equal(sRes[i], pRes[i]);
        }

        [Fact]
        public void ParallelEqualsSerial_MultiPlaneAndCrease_BitIdentical()
        {
            // Case 1: Subdivided box with 6 independent purely-interior planar faces (edge vertices kept -> 6 components).
            // All 6 faces are cocircular squares, so any change in removal or flip order would change diagonals or Tris order.
            DMesh3 box = SubdividedBox(0, 0, 0, 2, 2, 2, 4);
            Func<Vector3d, bool> keepEdges = (p) => {
                int onFace = (p.x == 0 || p.x == 2 ? 1 : 0) + (p.y == 0 || p.y == 2 ? 1 : 0) + (p.z == 0 || p.z == 2 ? 1 : 0);
                return onFace >= 2;
            };
            BuildSimplifyInput(box, keepEdges, out var arr1, out var tris1, out var src1, out var flp1, out var keep1);

            var ser1 = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { Parallel = false };
            ser1.Run(keep1);
            List<Index3i> ser1Res = ser1.Result();
            Assert.Equal(6 * 9, ser1.Removed);

            var par1 = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { ParallelFrom = 2, ParallelPlanesFrom = 1 };
            par1.Run(keep1);
            List<Index3i> par1Res = par1.Result();
            Assert.Equal(6, par1.ParallelComponents);
            Assert.False(par1.ParallelConflictFallback);
            AssertBitIdentical(ser1, par1, ser1Res, par1Res);

            // Order adversary on Case 1: reverse and random loop orders must match serial bit for bit.
            foreach (int seed in new[] { 0, -1, 1, 7 }) {
                gParallel.SerialOnThisThread = true;
                gParallel.SerialOrderOnThisThread = seed;
                try {
                    var adv = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { ParallelFrom = 2, ParallelPlanesFrom = 1 };
                    adv.Run(keep1);
                    Assert.Equal(6, adv.ParallelComponents);
                    AssertBitIdentical(ser1, adv, ser1Res, adv.Result());
                } finally {
                    gParallel.SerialOrderOnThisThread = 0;
                    gParallel.SerialOnThisThread = false;
                }
            }

            // Case 2: Two disjoint subdivided boxes where BOTH interior AND crease points are removable (only the 16
            // corners kept) -> 2 independent multi-plane crease-coupled components (each couples all 6 faces of its box!).
            // Tests mixed interior + crease ordering bit-identity (including cocircular faces where interior-first != serial).
            DMesh3 twoBoxes = SubdividedBox(0, 0, 0, 2, 2, 2, 3);
            MeshEditor.Append(twoBoxes, SubdividedBox(5, 0, 0, 7, 2, 2, 3));
            Func<Vector3d, bool> keepCorners = (p) => {
                bool bx = (p.x == 0 || p.x == 2 || p.x == 5 || p.x == 7);
                bool by = (p.y == 0 || p.y == 2);
                bool bz = (p.z == 0 || p.z == 2);
                return bx && by && bz;
            };
            BuildSimplifyInput(twoBoxes, keepCorners, out var arr2, out var tris2, out var src2, out var flp2, out var keep2);

            var ser2 = new ExactPlanarSimplify(arr2, tris2, src2, flp2) { Parallel = false };
            ser2.Run(keep2);
            List<Index3i> ser2Res = ser2.Result();
            Assert.True(ser2.Removed > 30);

            for (int run = 0; run < 5; ++run) {
                var par2 = new ExactPlanarSimplify(arr2, tris2, src2, flp2) { ParallelFrom = 2, ParallelPlanesFrom = 1 };
                par2.Run(keep2);
                Assert.Equal(2, par2.ParallelComponents);
                Assert.False(par2.ParallelConflictFallback);
                AssertBitIdentical(ser2, par2, ser2Res, par2.Result());
            }

            // Case 3: Mixed pure-interior faces AND crease-coupled pairs on one box (keep edges except x-axis edges on z=0/y=0
            // and z=2/y=2) + high-valence vertex (n = 20 > 16) in one flat face + SetGroupKeys & EnablePreserveSources modes.
            var highVal = new DMesh3();
            int hub = highVal.AppendVertex(new Vector3d(1, 1, 0));
            int ringN = 20;
            var ringIds = new int[ringN];
            for (int i = 0; i < ringN; ++i) {
                double ang = 2.0 * Math.PI * i / ringN;
                ringIds[i] = highVal.AppendVertex(new Vector3d(1 + Math.Cos(ang), 1 + Math.Sin(ang), 0));
            }
            for (int i = 0; i < ringN; ++i)
                highVal.AppendTriangle(hub, ringIds[i], ringIds[(i + 1) % ringN]);
            // second disjoint planar patch at z = 3 with another high-valence removable hub
            int hub2 = highVal.AppendVertex(new Vector3d(1, 1, 3));
            var ringIds2 = new int[ringN];
            for (int i = 0; i < ringN; ++i) {
                double ang = 2.0 * Math.PI * i / ringN;
                ringIds2[i] = highVal.AppendVertex(new Vector3d(1 + Math.Cos(ang), 1 + Math.Sin(ang), 3));
            }
            for (int i = 0; i < ringN; ++i)
                highVal.AppendTriangle(hub2, ringIds2[i], ringIds2[(i + 1) % ringN]);

            BuildSimplifyInput(highVal, (p) => !(p.x == 1 && p.y == 1 && (p.z == 0 || p.z == 3)),
                out var arr3, out var tris3, out var src3, out var flp3, out var keep3);
            var ser3 = new ExactPlanarSimplify(arr3, tris3, src3, flp3) { Parallel = false };
            ser3.Run(keep3);
            var par3 = new ExactPlanarSimplify(arr3, tris3, src3, flp3) { ParallelFrom = 2, ParallelPlanesFrom = 1 };
            par3.Run(keep3);
            Assert.Equal(2, par3.ParallelComponents);
            Assert.Equal(2, par3.Removed);
            AssertBitIdentical(ser3, par3, ser3.Result(), par3.Result());

            // Case 4: SetGroupKeys and EnablePreserveSources modes match serial bit for bit (including output keys/sources).
            var keys1 = new int[arr1.Triangles.Count];
            for (int ti = 0; ti < keys1.Length; ++ti)
                keys1[ti] = ti % 2;
            var serG = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { Parallel = false };
            serG.SetGroupKeys(keys1);
            serG.Run(keep1);
            List<Index3i> serGRes = serG.Result(out List<int> serGOut);
            var parG = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { ParallelFrom = 2, ParallelPlanesFrom = 1 };
            parG.SetGroupKeys(keys1);
            parG.Run(keep1);
            List<Index3i> parGRes = parG.Result(out List<int> parGOut);
            AssertBitIdentical(serG, parG, serGRes, parGRes);
            Assert.Equal(serGOut, parGOut);

            var serP = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { Parallel = false };
            serP.EnablePreserveSources();
            serP.Run(keep1);
            List<Index3i> serPRes = serP.Result(out List<int> serPSrc, out List<bool> serPFlp);
            var parP = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { ParallelFrom = 2, ParallelPlanesFrom = 1 };
            parP.EnablePreserveSources();
            parP.Run(keep1);
            List<Index3i> parPRes = parP.Result(out List<int> parPSrc, out List<bool> parPFlp);
            AssertBitIdentical(serP, parP, serPRes, parPRes);
            Assert.Equal(serPSrc, parPSrc);
            Assert.Equal(serPFlp, parPFlp);
        }

        [Fact]
        public void Parallel_CrossComponentBorderEdgeConflict_FallsBackBitIdentically()
        {
            // Two opposite-orientation coplanar faces on z = 0 sharing the 4 corner vertices (0,0), (2,0), (2,2), (0,2),
            // each with its own interior removable vertex: (1, 1, 0) on the +z face and (0.9, 1.1, 0) on the -z face.
            // Because their oriented planes differ, they decompose into 2 separate components; both components try to
            // create a diagonal between shared corners, triggering the cross-component border-edge conflict check and
            // falling back to serial with bit-identical output.
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0));
            int b = m.AppendVertex(new Vector3d(2, 0, 0));
            int c = m.AppendVertex(new Vector3d(2, 2, 0));
            int d = m.AppendVertex(new Vector3d(0, 2, 0));
            int v1 = m.AppendVertex(new Vector3d(1.0, 1.0, 0));
            int v2 = m.AppendVertex(new Vector3d(0.9, 1.1, 0));
            // +z face around v1
            m.AppendTriangle(v1, a, b);
            m.AppendTriangle(v1, b, c);
            m.AppendTriangle(v1, c, d);
            m.AppendTriangle(v1, d, a);
            // -z face around v2 (opposite winding on the same plane)
            m.AppendTriangle(v2, b, a);
            m.AppendTriangle(v2, c, b);
            m.AppendTriangle(v2, d, c);
            m.AppendTriangle(v2, a, d);

            BuildSimplifyInput(m, (p) => (p.x == 0 || p.x == 2) && (p.y == 0 || p.y == 2),
                out var arr, out var tris, out var src, out var flp, out var keep);

            var ser = new ExactPlanarSimplify(arr, tris, src, flp) { Parallel = false };
            ser.Run(keep);
            List<Index3i> serRes = ser.Result();

            var par = new ExactPlanarSimplify(arr, tris, src, flp) { ParallelFrom = 2 };
            par.Run(keep);
            List<Index3i> parRes = par.Result();

            Assert.Equal(0, par.ParallelComponents);
            Assert.True(par.ParallelConflictFallback, "expected cross-component border-edge conflict fallback");
            AssertBitIdentical(ser, par, serRes, parRes);

            // Re-running on a keep-all mask resets stale diagnostics from the previous run.
            var keepAll = Enumerable.Repeat(true, keep.Length).ToArray();
            par.Run(keepAll);
            Assert.Equal(0, par.ParallelComponents);
            Assert.False(par.ParallelConflictFallback);
        }

        [Theory]
        [InlineData(true)]  // Mesh 1 holds the vertical fin (x, y, (1,0,1))
        [InlineData(false)] // Mesh 1 holds the back triangle (x, p, y)
        public void Parallel_ExternalEdgeInOtherComponent_SkipsFlipMatchesSerial(bool useFin)
        {
            // Two copies of a flat region at z = 0 (at x offsets 0 and 10), each with a removable interior vertex v
            // whose removal exposes an edge (x, y) / (x, p) that local_delaunay would flip unless it detects the edge
            // already exists outside the component (in Mesh 1).
            var m0 = new DMesh3();
            var m1 = new DMesh3();
            for (int copy = 0; copy < 2; ++copy) {
                double dx = copy * 10.0;
                int x = m0.AppendVertex(new Vector3d(dx + 0, 0, 0));
                int y = m0.AppendVertex(new Vector3d(dx + 2, 0, 0));
                int p = m0.AppendVertex(new Vector3d(dx + 1, 2, 0));
                int q = m0.AppendVertex(new Vector3d(dx + 1, -0.25, 0));
                int v = m0.AppendVertex(new Vector3d(dx + 1, 0.5, 0));
                m0.AppendTriangle(v, x, y);
                m0.AppendTriangle(v, y, p);
                m0.AppendTriangle(v, p, x);
                m0.AppendTriangle(y, x, q);

                if (copy == 0) {
                    if (useFin) {
                        int fx = m1.AppendVertex(new Vector3d(dx + 0, 0, 0));
                        int fy = m1.AppendVertex(new Vector3d(dx + 2, 0, 0));
                        int fz = m1.AppendVertex(new Vector3d(dx + 1, 0, 1));
                        m1.AppendTriangle(fx, fy, fz);
                    } else {
                        int bx = m1.AppendVertex(new Vector3d(dx + 0, 0, 0));
                        int bp = m1.AppendVertex(new Vector3d(dx + 1, 2, 0));
                        int by = m1.AppendVertex(new Vector3d(dx + 2, 0, 0));
                        m1.AppendTriangle(bx, bp, by);
                    }
                }
            }

            var arr = new ExactMeshArrangement(new List<DMesh3> { m0, m1 });
            arr.Compute();
            var tris = new List<Index3i>();
            var src = new List<int>();
            var flp = new List<bool>();
            for (int ti = 0; ti < arr.Triangles.Count; ++ti) {
                var it = arr.Triangles[ti];
                tris.Add(it.Corners);
                src.Add(ti);
                flp.Add(false);
            }
            var keep = new bool[arr.PointCount];
            for (int pid = 0; pid < arr.PointCount; ++pid) {
                Vector3d pt = arr.PointToVector(pid);
                bool isV = Math.Abs(pt.y - 0.5) < 1e-9 && Math.Abs(pt.z) < 1e-9
                    && (Math.Abs(pt.x - 1.0) < 1e-9 || Math.Abs(pt.x - 11.0) < 1e-9);
                keep[pid] = !isV;
            }

            var ser = new ExactPlanarSimplify(arr, tris, src, flp) { Parallel = false };
            ser.Run(keep);
            var par = new ExactPlanarSimplify(arr, tris, src, flp) { ParallelFrom = 2, ParallelPlanesFrom = 1 };
            par.Run(keep);

            Assert.Equal(2, par.ParallelComponents);
            Assert.False(par.ParallelConflictFallback);
            Assert.Equal(2, ser.Removed);
            Assert.Equal(1, ser.Flips);
            AssertBitIdentical(ser, par, ser.Result(), par.Result());
        }

        [Fact]
        public void Parallel_DegenerateAndTinyMeshes_MatchSerial()
        {
            // 1. All vertices kept (quick exit)
            DMesh3 tiny = Box(0, 0, 0, 1, 1, 1);
            BuildSimplifyInput(tiny, (_) => true, out var arr, out var tris, out var src, out var flp, out var keepAll);
            var s0 = new ExactPlanarSimplify(arr, tris, src, flp) { ParallelFrom = 1 };
            s0.Run(keepAll);
            Assert.Equal(0, s0.Removed);
            Assert.Equal(0, s0.ParallelComponents);
            Assert.Equal(tris, s0.Result());

            // 2. Single triangle / open boundary (non-input vertex with valence < 3 and open fan)
            var open = new DMesh3();
            int v0 = open.AppendVertex(new Vector3d(0, 0, 0));
            int v1 = open.AppendVertex(new Vector3d(1, 0, 0));
            int v2 = open.AppendVertex(new Vector3d(1, 1, 0));
            int v3 = open.AppendVertex(new Vector3d(0, 1, 0));
            int v4 = open.AppendVertex(new Vector3d(0.5, 0.5, 0));
            open.AppendTriangle(v4, v0, v1);
            open.AppendTriangle(v4, v1, v2);
            open.AppendTriangle(v4, v2, v3); // open fan (missing v4, v3, v0)
            BuildSimplifyInput(open, (p) => !(p.x == 0.5 && p.y == 0.5),
                out var arrO, out var trisO, out var srcO, out var flpO, out var keepO);
            var sOpen = new ExactPlanarSimplify(arrO, trisO, srcO, flpO) { ParallelFrom = 1 };
            sOpen.Run(keepO);
            Assert.Equal(0, sOpen.Removed);
            Assert.Equal(trisO, sOpen.Result());

            // 3. Single planar patch with >= 2 candidates (only 1 component -> stays serial, matches Parallel = false)
            DMesh3 box = SubdividedBox(0, 0, 0, 2, 2, 2, 3);
            Func<Vector3d, bool> onlyTopInterior = (p) => !(p.z == 2 && p.x > 0 && p.x < 2 && p.y > 0 && p.y < 2);
            BuildSimplifyInput(box, onlyTopInterior, out var arr1, out var tris1, out var src1, out var flp1, out var keep1);
            var ser1 = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { Parallel = false };
            ser1.Run(keep1);
            var par1 = new ExactPlanarSimplify(arr1, tris1, src1, flp1) { ParallelFrom = 2 };
            par1.Run(keep1);
            Assert.Equal(0, par1.ParallelComponents);
            Assert.Equal(4, par1.Removed);
            AssertBitIdentical(ser1, par1, ser1.Result(), par1.Result());

            // 4. Below default threshold (candidates < DefaultParallelFrom -> ParallelComponents == 0)
            var below = new ExactPlanarSimplify(arr1, tris1, src1, flp1);
            below.Run(keep1);
            Assert.Equal(0, below.ParallelComponents);
            AssertBitIdentical(ser1, below, ser1.Result(), below.Result());

            // 5. Reuse after a parallel run with a non-parallel run resets ParallelComponents to 0 (kills N1).
            Func<Vector3d, bool> twoFacesInterior = (p) =>
                !((p.z == 2 || p.z == 0) && p.x > 0 && p.x < 2 && p.y > 0 && p.y < 2);
            BuildSimplifyInput(box, twoFacesInterior, out var arr2, out var tris2, out var src2, out var flp2, out var keep2);
            var reuseSimp = new ExactPlanarSimplify(arr2, tris2, src2, flp2) { ParallelFrom = 2 };
            reuseSimp.Run(keep2);
            Assert.True(reuseSimp.ParallelComponents > 1,
                $"expected parallel run before reuse, got {reuseSimp.ParallelComponents}");
            var keepAll2 = new bool[keep2.Length];
            for (int k = 0; k < keepAll2.Length; ++k) keepAll2[k] = true;
            reuseSimp.Run(keepAll2);
            Assert.Equal(0, reuseSimp.ParallelComponents);
        }

        [Fact]
        public void Parallel_SimilarityInvariance_AndReuse()
        {
            // Overlapping subdivided boxes producing > 16 removable candidates across multiple faces (triggers default
            // parallel ExactPlanarSimplify inside ExactMeshBoolean).
            DMesh3 a = SubdividedBox(0, 0, 0, 2, 2, 2, 3);
            DMesh3 b = SubdividedBox(1, 0, 0, 3, 2, 2, 3);

            // Reuse check: compute twice on one ExactMeshBoolean instance -> bit-identical closed manifold results.
            var reuseOp = new ExactMeshBoolean(a, b, Ops.Union);
            Assert.True(reuseOp.Compute(), reuseOp.Error);
            Assert.True(reuseOp.RemovedVertices >= ExactPlanarSimplify.DefaultParallelFrom,
                $"expected >= {ExactPlanarSimplify.DefaultParallelFrom} removed vertices, got {reuseOp.RemovedVertices}");
            Assert.True(reuseOp.SimplifyParallelComponents > 1,
                $"expected parallel ExactPlanarSimplify inside ExactMeshBoolean, got {reuseOp.SimplifyParallelComponents}");
            DMesh3 first = new DMesh3(reuseOp.Result);
            ResultChecks.AssertClosed(first);
            Assert.True(Invariance.AllFinite(first));

            Assert.True(reuseOp.Compute(), reuseOp.Error);
            Assert.True(reuseOp.SimplifyParallelComponents > 1);
            Assert.Equal("", Invariance.Difference(first, reuseOp.Result));

            // Re-computing the same ExactMeshBoolean instance with SimplifyFlatRegions disabled resets
            // SimplifyParallelComponents to 0 (kills N5).
            reuseOp.SimplifyFlatRegions = false;
            Assert.True(reuseOp.Compute(), reuseOp.Error);
            Assert.Equal(0, reuseOp.SimplifyParallelComponents);

            // Serial vs parallel full boolean bit-identity.
            gParallel.SerialOnThisThread = true;
            DMesh3 serialResult;
            try {
                var serOp = new ExactMeshBoolean(a, b, Ops.Union);
                Assert.True(serOp.Compute(), serOp.Error);
                serialResult = serOp.Result;
            } finally {
                gParallel.SerialOnThisThread = false;
            }
            Assert.Equal("", Invariance.Difference(serialResult, first));

            // Similarity.All() invariance + bit-exact 2^k scale invariance.
            double baseVol = Invariance.Volume(first);
            double baseArea = Invariance.Area(first);
            foreach (Similarity sim in Similarity.All()) {
                DMesh3 ta = Invariance.Transformed(a, sim);
                DMesh3 tb = Invariance.Transformed(b, sim);
                var op = new ExactMeshBoolean(ta, tb, Ops.Union);
                Assert.True(op.Compute(), $"{sim.Name}: {op.Error}");
                DMesh3 res = op.Result;
                ResultChecks.AssertClosed(res);
                Assert.True(Invariance.AllFinite(res), $"{sim.Name}: non-finite vertex");
                DMesh3 back = Invariance.MappedBack(res, sim);
                if (sim.IsExact) {
                    Assert.Equal("", Invariance.Difference(first, back));
                } else {
                    double resTol = Math.Max(1e-9, 100 * sim.Resolution(3.0));
                    Assert.True(Math.Abs(baseVol - Invariance.Volume(back)) <= resTol * Math.Max(1.0, baseVol),
                        $"{sim.Name}: volume {Invariance.Volume(back)} vs {baseVol}");
                    Assert.True(Math.Abs(baseArea - Invariance.Area(back)) <= resTol * Math.Max(1.0, baseArea),
                        $"{sim.Name}: area {Invariance.Area(back)} vs {baseArea}");
                }
            }
        }
    }
}
