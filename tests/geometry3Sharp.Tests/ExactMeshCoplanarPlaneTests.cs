using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Unit, invariance, determinism, and review-counterexample tests for Stage 5 (4B-1) Commit 1:
    /// Theorem E1 planar-embedding certificate (ExactMeshCoplanarPlane.CertifyEmbedding),
    /// O(log deg(v)) vertex angular-fan search, and deterministic CoplanarTrapMap with symbolic shear
    /// and depth-guard rebuilds (docs/design/COPLANAR_REGION_CLIPPING.md section 10).
    /// </summary>
    public class ExactMeshCoplanarPlaneTests
    {
        // ---- helpers ----

        static ExactMeshArrangement BuildArrangement(params DMesh3[] meshes)
        {
            var list = new List<DMesh3>(meshes);
            var arr = new ExactMeshArrangement(list);
            arr.SelfIntersections = false;
            arr.Compute();
            return arr;
        }

        static List<int> AllTrianglesOfMesh(ExactMeshArrangement arr, int meshIdx)
        {
            return new List<int>(arr.MeshTriangles[meshIdx]);
        }

        static List<int> CoplanarTriangles(ExactMeshArrangement arr, int meshIdx, CoplanarPlaneRef planeRef)
        {
            var result = new List<int>();
            foreach (int ti in arr.MeshTriangles[meshIdx]) {
                if (planeRef.IsCoplanarTriangle(arr, ti))
                    result.Add(ti);
            }
            return result;
        }

        static DMesh3 MakePlanarMesh(Vector2d[] pts, int[,] tris, double z = 0.0, bool flipNormal = false)
        {
            var m = new DMesh3();
            for (int i = 0; i < pts.Length; ++i)
                m.AppendVertex(new Vector3d(pts[i].x, pts[i].y, z));
            for (int t = 0; t < tris.GetLength(0); ++t) {
                int a = tris[t, 0], b = tris[t, 1], c = tris[t, 2];
                if (flipNormal) m.AppendTriangle(a, c, b);
                else m.AppendTriangle(a, b, c);
            }
            return m;
        }

        static DMesh3 MakeFan(int wedges, double radius = 2.0, double z = 0.0, bool flipNormal = false)
        {
            var m = new DMesh3();
            int center = m.AppendVertex(new Vector3d(0, 0, z));
            var ring = new int[wedges];
            for (int k = 0; k < wedges; ++k) {
                double ang = 2.0 * Math.PI * k / wedges;
                ring[k] = m.AppendVertex(new Vector3d(radius * Math.Cos(ang), radius * Math.Sin(ang), z));
            }
            for (int k = 0; k < wedges; ++k) {
                int next = (k + 1) % wedges;
                if (flipNormal) m.AppendTriangle(center, ring[next], ring[k]);
                else m.AppendTriangle(center, ring[k], ring[next]);
            }
            return m;
        }

        static DMesh3 MakeGrid(int nx, int ny, double x0 = 0.0, double y0 = 0.0, double dx = 1.0, double dy = 1.0, double z = 0.0, bool flipNormal = false)
        {
            var m = new DMesh3();
            var vid = new int[nx + 1, ny + 1];
            for (int j = 0; j <= ny; ++j)
                for (int i = 0; i <= nx; ++i)
                    vid[i, j] = m.AppendVertex(new Vector3d(x0 + i * dx, y0 + j * dy, z));
            for (int j = 0; j < ny; ++j) {
                for (int i = 0; i < nx; ++i) {
                    int v00 = vid[i, j], v10 = vid[i + 1, j], v11 = vid[i + 1, j + 1], v01 = vid[i, j + 1];
                    if (flipNormal) {
                        m.AppendTriangle(v00, v11, v10);
                        m.AppendTriangle(v00, v01, v11);
                    } else {
                        m.AppendTriangle(v00, v10, v11);
                        m.AppendTriangle(v00, v11, v01);
                    }
                }
            }
            return m;
        }

        // Square ring [0, 4]^2 minus hole [1, 3]^2, optionally with an island [1.5, 2.5]^2 inside the hole.
        static DMesh3 MakeSquareWithHole(bool withIsland, bool overlappingSecondIsland = false, double z = 0.0)
        {
            var m = new DMesh3();
            int AddV(double x, double y) => m.AppendVertex(new Vector3d(x, y, z));
            void Quad(int a, int b, int c, int d) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }

            int o0 = AddV(0, 0), o1 = AddV(4, 0), o2 = AddV(4, 4), o3 = AddV(0, 4);
            int h0 = AddV(1, 1), h1 = AddV(3, 1), h2 = AddV(3, 3), h3 = AddV(1, 3);
            Quad(o0, o1, h1, h0);
            Quad(o1, o2, h2, h1);
            Quad(o2, o3, h3, h2);
            Quad(o3, o0, h0, h3);

            if (withIsland) {
                int i0 = AddV(1.5, 1.5), i1 = AddV(2.5, 1.5), i2 = AddV(2.5, 2.5), i3 = AddV(1.5, 2.5);
                Quad(i0, i1, i2, i3);
            }
            if (overlappingSecondIsland) {
                int j0 = AddV(1.75, 1.75), j1 = AddV(2.25, 1.75), j2 = AddV(2.25, 2.25), j3 = AddV(1.75, 2.25);
                Quad(j0, j1, j2, j3);
            }
            return m;
        }

        // 450-degree self-overlapping bar from ExactMeshBooleanRegionClippingTests.Spiral().
        static DMesh3 MakeSpiral()
        {
            var m = new DMesh3();
            double[] cx = { 1, 0, -1, 0, 1, 0 }, cy = { 0, 1, 0, -1, 0, 1 };
            int[] pb = new int[6], pt = new int[6], qb = new int[6], qt = new int[6];
            for (int j = 0; j < 6; ++j) {
                pb[j] = m.AppendVertex(new Vector3d(cx[j], cy[j], 0));
                pt[j] = m.AppendVertex(new Vector3d(cx[j], cy[j], 1));
                qb[j] = m.AppendVertex(new Vector3d(2 * cx[j], 2 * cy[j], 0));
                qt[j] = m.AppendVertex(new Vector3d(2 * cx[j], 2 * cy[j], 1));
            }
            void Quad(int a, int b, int c, int d) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }
            for (int j = 0; j < 5; ++j) {
                Quad(pt[j], qt[j], qt[j + 1], pt[j + 1]);
                Quad(pb[j], pb[j + 1], qb[j + 1], qb[j]);
                Quad(qb[j], qb[j + 1], qt[j + 1], qt[j]);
                Quad(pb[j], pt[j], pt[j + 1], pb[j + 1]);
            }
            Quad(pb[0], qb[0], qt[0], pt[0]);
            Quad(pb[5], pt[5], qt[5], qb[5]);
            return m;
        }

        static ExactPoint3 ExactMidpoint(ExactMeshArrangement arr, int p, int q)
        {
            ExactPoint3 ep = arr.Exact(p);
            ExactPoint3 eq = arr.Exact(q);
            return ExactPoint3.Create(
                ep.X * eq.W + eq.X * ep.W,
                ep.Y * eq.W + eq.Y * ep.W,
                ep.Z * eq.W + eq.Z * ep.W,
                BigInteger.Multiply(ep.W, eq.W) * 2);
        }

        static ExactPoint3 ExactCentroid(ExactMeshArrangement arr, int a, int b, int c)
        {
            ExactPoint3 ea = arr.Exact(a);
            ExactPoint3 eb = arr.Exact(b);
            ExactPoint3 ec = arr.Exact(c);
            // Input points have W == 1.
            return ExactPoint3.Create(ea.X + eb.X + ec.X, ea.Y + eb.Y + ec.Y, ea.Z + eb.Z + ec.Z, 3);
        }

        // Brute-force exact point-location oracle over triangles for differential testing of CoplanarTrapMap.
        static void AssertLocateMatchesOracle(
            ExactMeshArrangement arr,
            CoplanarPlaneRef planeRef,
            CoplanarTrapMap map,
            IReadOnlyList<int> triangles,
            int pointId)
        {
            TrapLocation loc = map.Locate(arr, pointId);

            // Check vertex match.
            int hitVertex = -1;
            var incidentOnEdge = new List<int>();
            int hitInterior = -1;

            foreach (int ti in triangles) {
                Index3i c = arr.Triangles[ti].Corners;
                int o = planeRef.CanonicalOrient(arr, c.a, c.b, c.c);
                int p0 = c.a, p1 = o > 0 ? c.b : c.c, p2 = o > 0 ? c.c : c.b;
                if (planeRef.LexCompare(arr, pointId, p0) == 0) { hitVertex = p0; break; }
                if (planeRef.LexCompare(arr, pointId, p1) == 0) { hitVertex = p1; break; }
                if (planeRef.LexCompare(arr, pointId, p2) == 0) { hitVertex = p2; break; }

                int s0 = planeRef.CanonicalOrient(arr, p0, p1, pointId);
                int s1 = planeRef.CanonicalOrient(arr, p1, p2, pointId);
                int s2 = planeRef.CanonicalOrient(arr, p2, p0, pointId);
                if (s0 > 0 && s1 > 0 && s2 > 0) {
                    Assert.Equal(-1, hitInterior);
                    hitInterior = ti;
                } else if (s0 >= 0 && s1 >= 0 && s2 >= 0 && (s0 == 0 || s1 == 0 || s2 == 0)) {
                    incidentOnEdge.Add(ti);
                }
            }

            if (hitVertex >= 0) {
                Assert.Equal(TrapLocationKind.Vertex, loc.Kind);
                Assert.Equal(0, planeRef.LexCompare(arr, loc.VertexId, hitVertex));
            } else if (incidentOnEdge.Count > 0) {
                Assert.Equal(TrapLocationKind.Edge, loc.Kind);
                var reported = new HashSet<int>();
                if (loc.TriA >= 0) reported.Add(loc.TriA);
                if (loc.TriB >= 0) reported.Add(loc.TriB);
                Assert.Equal(new HashSet<int>(incidentOnEdge), reported);
            } else if (hitInterior >= 0) {
                Assert.Equal(TrapLocationKind.Interior, loc.Kind);
                Assert.Equal(hitInterior, loc.Triangle);
            } else {
                Assert.Equal(TrapLocationKind.Outside, loc.Kind);
            }
        }

        // ---- Theorem E1: valid embedded topologies ----

        [Fact]
        public void CertifyEmbedding_EmptyTriangleList_IsEmbeddedAndTrapMapAlwaysOutside()
        {
            DMesh3 m = MakeGrid(1, 1);
            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, new int[0]);
            Assert.True(emb.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.None, emb.Failure);
            Assert.Empty(emb.Edges);
            Assert.Equal(0, emb.BoundaryLoopCount);

            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            Assert.True(map.BuildSucceeded);
            Assert.True(map.VerifyIntegrity(arr, out string err), err);
            Assert.Equal(TrapLocationKind.Outside, map.Locate(arr, arr.Triangles[0].Corners.a).Kind);
        }

        [Theory]
        [InlineData(16)]
        [InlineData(64)]
        [InlineData(240)]
        public void CertifyEmbedding_Fans_EmbeddedWithExactTrapMapAndLogDegreeVertexSearch(int wedges)
        {
            DMesh3 m = MakeFan(wedges);
            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.True(emb.IsEmbedded, "Fan failed E1: " + emb.Failure);
            Assert.Equal(1, emb.BoundaryLoopCount);
            Assert.Equal(wedges, emb.BoundaryEdgeIndices.Count);
            Assert.Equal(2 * wedges, emb.Edges.Count);

            // Center vertex has degree = wedges; verify O(log deg) ray location on every spoke and interior.
            int centerPid = arr.VertexPoints[0][0];
            Assert.Equal(wedges, emb.VertexFan(centerPid).Count);
            for (int k = 0; k < wedges; ++k) {
                int spokePid = arr.VertexPoints[0][k + 1];
                VertexRayHit spokeHit = emb.LocateRayAtVertex(arr, centerPid, spokePid);
                Assert.Equal(RayHitKind.Edge, spokeHit.Kind);
                Assert.Equal(spokePid, spokeHit.EdgeEndpoint);
                Assert.True(spokeHit.TriA >= 0 && spokeHit.TriB >= 0 && spokeHit.TriA != spokeHit.TriB);

                int nextPid = arr.VertexPoints[0][((k + 1) % wedges) + 1];
                int midPid = arr.AddPoint(ExactMidpoint(arr, spokePid, nextPid));
                VertexRayHit interiorHit = emb.LocateRayAtVertex(arr, centerPid, midPid);
                Assert.Equal(RayHitKind.Interior, interiorHit.Kind);
                Assert.Equal(k, interiorHit.TriA);
            }

            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            Assert.True(map.BuildSucceeded);
            Assert.True(map.MaxDepth <= CoplanarTrapMap.DefaultDepthCap(emb.Edges.Count));
            Assert.True(map.VerifyIntegrity(arr, out string err), err);

            // Spot-check vertices, spoke midpoints, centroids, and exterior points against brute-force oracle.
            int step = Math.Max(1, wedges / 16);
            for (int ti = 0; ti < tris.Count; ti += step) {
                Index3i c = arr.Triangles[ti].Corners;
                AssertLocateMatchesOracle(arr, planeRef, map, tris, c.a);
                AssertLocateMatchesOracle(arr, planeRef, map, tris, c.b);
                int cent = arr.AddPoint(ExactCentroid(arr, c.a, c.b, c.c));
                AssertLocateMatchesOracle(arr, planeRef, map, tris, cent);
                int mid = arr.AddPoint(ExactMidpoint(arr, c.a, c.b));
                AssertLocateMatchesOracle(arr, planeRef, map, tris, mid);
            }
            // Exterior point strictly outside the radius-2 fan along +X (2 * spoke0 - center = (4, 0, 0)).
            ExactPoint3 ec = arr.Exact(centerPid);
            ExactPoint3 e0 = arr.Exact(arr.VertexPoints[0][1]);
            int outsidePid = arr.AddPoint(ExactPoint3.Create(
                2 * e0.X - ec.X, 2 * e0.Y - ec.Y, 2 * e0.Z - ec.Z, BigInteger.One));
            Assert.Equal(TrapLocationKind.Outside, map.Locate(arr, outsidePid).Kind);
        }

        [Fact]
        public void CertifyEmbedding_PolygonWithHoleAndNestedIsland_AcceptsAndLocatesAccurately()
        {
            // Polygon with hole (2 boundary loops).
            DMesh3 holeMesh = MakeSquareWithHole(withIsland: false);
            ExactMeshArrangement arrHole = BuildArrangement(holeMesh);
            CoplanarPlaneRef refHole = CoplanarPlaneRef.FromTriangle(arrHole, 0);
            List<int> holeTris = AllTrianglesOfMesh(arrHole, 0);
            CoplanarEmbeddingResult embHole = ExactMeshCoplanarPlane.CertifyEmbedding(arrHole, refHole, holeTris);
            Assert.True(embHole.IsEmbedded, "Hole mesh failed: " + embHole.Failure);
            Assert.Equal(2, embHole.BoundaryLoopCount);

            CoplanarTrapMap mapHole = CoplanarTrapMap.Build(arrHole, embHole);
            Assert.True(mapHole.BuildSucceeded);
            Assert.True(mapHole.VerifyIntegrity(arrHole, out string err1), err1);

            // Exact midpoint of opposite hole corners h0=(1,1) and h2=(3,3) is (2, 2, 0) inside the empty hole -> Outside.
            int centerHolePid = arrHole.AddPoint(ExactMidpoint(arrHole, arrHole.VertexPoints[0][4], arrHole.VertexPoints[0][6]));
            AssertLocateMatchesOracle(arrHole, refHole, mapHole, holeTris, centerHolePid);
            Assert.Equal(TrapLocationKind.Outside, mapHole.Locate(arrHole, centerHolePid).Kind);

            // Polygon with hole AND nested non-overlapping island (3 boundary loops).
            DMesh3 islandMesh = MakeSquareWithHole(withIsland: true);
            ExactMeshArrangement arrIsl = BuildArrangement(islandMesh);
            CoplanarPlaneRef refIsl = CoplanarPlaneRef.FromTriangle(arrIsl, 0);
            List<int> islTris = AllTrianglesOfMesh(arrIsl, 0);
            CoplanarEmbeddingResult embIsl = ExactMeshCoplanarPlane.CertifyEmbedding(arrIsl, refIsl, islTris);
            Assert.True(embIsl.IsEmbedded, "Island mesh failed: " + embIsl.Failure);
            Assert.Equal(3, embIsl.BoundaryLoopCount);

            CoplanarTrapMap mapIsl = CoplanarTrapMap.Build(arrIsl, embIsl);
            Assert.True(mapIsl.BuildSucceeded);
            Assert.True(mapIsl.VerifyIntegrity(arrIsl, out string err2), err2);
            foreach (int ti in islTris) {
                Index3i c = arrIsl.Triangles[ti].Corners;
                int cent = arrIsl.AddPoint(ExactCentroid(arrIsl, c.a, c.b, c.c));
                AssertLocateMatchesOracle(arrIsl, refIsl, mapIsl, islTris, cent);
            }
            // Moat point (1.25, 2.0) -> Outside.
            int moatPid = arrIsl.AddPoint(ExactMidpoint(arrIsl, arrIsl.VertexPoints[0][4], arrIsl.VertexPoints[0][8]));
            AssertLocateMatchesOracle(arrIsl, refIsl, mapIsl, islTris, moatPid);
            Assert.Equal(TrapLocationKind.Outside, mapIsl.Locate(arrIsl, moatPid).Kind);
        }

        [Fact]
        public void CertifyEmbedding_PinchVertexBowtieAndCShapeWithTouchingTips_AcceptsAndLocates()
        {
            // Valid non-overlapping bowtie meeting at (0, 0).
            var pts = new[] {
                new Vector2d(0, 0),
                new Vector2d(2, -1), new Vector2d(2, 1),
                new Vector2d(-2, 1), new Vector2d(-2, -1)
            };
            var trisIdx = new[,] { { 0, 1, 2 }, { 0, 3, 4 } };
            DMesh3 bowtie = MakePlanarMesh(pts, trisIdx);
            ExactMeshArrangement arr = BuildArrangement(bowtie);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.True(emb.IsEmbedded, "Bowtie failed: " + emb.Failure);
            Assert.Equal(1, emb.BoundaryLoopCount);

            // Ray from pinch vertex into exterior gap (0, 1) -> Outside.
            int pinchPid = arr.VertexPoints[0][0];
            int gapPid = arr.AddPoint(ExactMidpoint(arr, arr.VertexPoints[0][2], arr.VertexPoints[0][3]));
            Assert.Equal(RayHitKind.Outside, emb.LocateRayAtVertex(arr, pinchPid, gapPid).Kind);

            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            Assert.True(map.BuildSucceeded);
            Assert.True(map.VerifyIntegrity(arr, out string err), err);
            AssertLocateMatchesOracle(arr, planeRef, map, tris, pinchPid);
            AssertLocateMatchesOracle(arr, planeRef, map, tris, gapPid);

            // C-shape whose two tips touch at a single pinch vertex (2, 1) enclosing a triangular hole -> 2 right-face loops!
            var cPts = new[] {
                new Vector2d(0, 0), new Vector2d(4, 0), new Vector2d(4, 3), new Vector2d(0, 3),
                new Vector2d(1, 1), new Vector2d(2, 1), new Vector2d(2, 2)
            };
            var cTris = new[,] {
                { 0, 1, 5 }, { 0, 5, 4 },
                { 1, 2, 5 }, { 2, 6, 5 },
                { 2, 3, 6 }, { 3, 4, 6 }, { 3, 0, 4 }
            };
            // Wait: triangles around hole (4, 5, 6): outer boundary is (0,1,2,3), hole is (4, 6, 5) — wait:
            // (0,5,4) uses 5-4, (2,6,5) uses 6-5, (3,4,6) uses 4-6: hole is completely enclosed (no pinch).
            // Make a genuine pinch where outer vertex 2 connects directly to hole corner 5 via tips touching at 5:
            var pPts = new[] {
                new Vector2d(0, 0), new Vector2d(4, 0), new Vector2d(4, 4), new Vector2d(0, 4),
                new Vector2d(2, 0), // pinch vertex on outer bottom edge!
                new Vector2d(1, 2), new Vector2d(3, 2)
            };
            var pTris = new[,] {
                { 0, 4, 5 }, { 0, 5, 3 }, { 3, 5, 6 }, { 3, 6, 2 }, { 2, 6, 1 }, { 1, 6, 4 }
            };
            DMesh3 pinchHole = MakePlanarMesh(pPts, pTris);
            ExactMeshArrangement arrP = BuildArrangement(pinchHole);
            CoplanarPlaneRef refP = CoplanarPlaneRef.FromTriangle(arrP, 0);
            List<int> pTriList = AllTrianglesOfMesh(arrP, 0);
            CoplanarEmbeddingResult embP = ExactMeshCoplanarPlane.CertifyEmbedding(arrP, refP, pTriList);
            Assert.True(embP.IsEmbedded, "Pinch-hole mesh failed: " + embP.Failure);
            Assert.Equal(2, embP.BoundaryLoopCount);

            CoplanarTrapMap mapP = CoplanarTrapMap.Build(arrP, embP);
            Assert.True(mapP.BuildSucceeded);
            Assert.True(mapP.VerifyIntegrity(arrP, out string errP), errP);
            // Hole centroid (average of vertices 4, 5, 6) -> Outside.
            int holeCent = arrP.AddPoint(ExactCentroid(arrP, arrP.VertexPoints[0][4], arrP.VertexPoints[0][5], arrP.VertexPoints[0][6]));
            AssertLocateMatchesOracle(arrP, refP, mapP, pTriList, holeCent);
            Assert.Equal(TrapLocationKind.Outside, mapP.Locate(arrP, holeCent).Kind);
        }

        [Fact]
        public void CertifyEmbedding_OppositeNormalDisjointComponents_OneCanonicalPlaneRefHandlesBoth()
        {
            // Component A (+Z normal) on [0, 2]^2, Component B (-Z normal) on [4, 6]^2, same exact plane z = 0.
            DMesh3 m = MakeGrid(2, 2, x0: 0, y0: 0, flipNormal: false);
            DMesh3 b = MakeGrid(2, 2, x0: 4, y0: 0, flipNormal: true);
            new MeshEditor(m).AppendMesh(b);

            ExactMeshArrangement arr = BuildArrangement(m);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            // Test with BOTH a +Z reference triangle (index 0) and a -Z reference triangle (last triangle)!
            foreach (int refIdx in new[] { tris[0], tris[tris.Count - 1] }) {
                CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, refIdx);
                CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
                Assert.True(emb.IsEmbedded, "Disjoint opposite-normal components failed for refIdx " + refIdx + ": " + emb.Failure);
                Assert.Equal(2, emb.BoundaryLoopCount);

                CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
                Assert.True(map.BuildSucceeded);
                Assert.True(map.VerifyIntegrity(arr, out string err), err);
                foreach (int ti in tris) {
                    Index3i c = arr.Triangles[ti].Corners;
                    int cent = arr.AddPoint(ExactCentroid(arr, c.a, c.b, c.c));
                    AssertLocateMatchesOracle(arr, planeRef, map, tris, cent);
                }
            }
        }

        [Fact]
        public void CertifyEmbedding_PreserveTriangleGroups_MarksGroupSeamNonFlatWhileStayingEmbedded()
        {
            DMesh3 m = MakeGrid(2, 1);
            m.EnableTriangleGroups();
            m.SetTriangleGroup(0, 1);
            m.SetTriangleGroup(1, 1);
            m.SetTriangleGroup(2, 2);
            m.SetTriangleGroup(3, 2);

            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult embNoGroups = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris, preserveTriangleGroups: false);
            CoplanarEmbeddingResult embGroups = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris, preserveTriangleGroups: true);
            Assert.True(embNoGroups.IsEmbedded);
            Assert.True(embGroups.IsEmbedded);

            int flatNoGroups = embNoGroups.Edges.Count(e => e.IsFlat);
            int flatGroups = embGroups.Edges.Count(e => e.IsFlat);
            Assert.Equal(3, flatNoGroups);
            Assert.Equal(2, flatGroups); // vertical seam between group 1 and group 2 is non-flat
        }

        // ---- Theorem E1: review counterexamples & negative cases ----

        [Fact]
        public void CertifyEmbedding_WeldedMultiTriangleEdgeKey_FailsCondition0()
        {
            // Three triangles in one mesh sharing the same welded edge (0,0,0)-(2,0,0) (via duplicated vertex coords
            // welded by ExactMeshArrangement, since DMesh3 itself caps edge valence at 2).
            DMesh3 m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0));
            int b = m.AppendVertex(new Vector3d(2, 0, 0));
            int c1 = m.AppendVertex(new Vector3d(1, 1, 0));
            int c2 = m.AppendVertex(new Vector3d(1, -1, 0));
            m.AppendTriangle(a, b, c1);
            m.AppendTriangle(b, a, c2);

            // Third triangle with separate DMesh3 vertices at the exact same coordinates (welded by arrangement).
            int a2 = m.AppendVertex(new Vector3d(0, 0, 0));
            int b2 = m.AppendVertex(new Vector3d(2, 0, 0));
            int c3 = m.AppendVertex(new Vector3d(1, 2, 0));
            m.AppendTriangle(a2, b2, c3);

            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.False(emb.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.NonManifoldEdge, emb.Failure);
        }

        [Fact]
        public void CertifyEmbedding_TJunctionBetweenTwoRegions_FailsCondition3()
        {
            // Review S6 counterexample: two interior-disjoint regions meeting at a T-junction (vertex (1, 0)
            // of the bottom square lies in the open interior of bottom edge (0, 0)-(2, 0) of the top square).
            DMesh3 m = new DMesh3();
            int t0 = m.AppendVertex(new Vector3d(0, 0, 0));
            int t1 = m.AppendVertex(new Vector3d(2, 0, 0));
            int t2 = m.AppendVertex(new Vector3d(2, 2, 0));
            int t3 = m.AppendVertex(new Vector3d(0, 2, 0));
            m.AppendTriangle(t0, t1, t2);
            m.AppendTriangle(t0, t2, t3);

            // Bottom split into two squares touching (0,0)-(2,0) at (1,0) — a T-junction!
            int b0 = m.AppendVertex(new Vector3d(0, -1, 0));
            int b1 = m.AppendVertex(new Vector3d(1, -1, 0));
            int b2 = m.AppendVertex(new Vector3d(1, 0, 0));
            int b3 = m.AppendVertex(new Vector3d(0, 0, 0)); // welded with t0
            m.AppendTriangle(b0, b1, b2);
            m.AppendTriangle(b0, b2, b3);

            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.False(emb.IsEmbedded);
            Assert.True(
                emb.Failure == CoplanarEmbeddingFailure.BoundaryEdgeIntersection
                || emb.Failure == CoplanarEmbeddingFailure.CollinearOverlapAtVertex,
                "Unexpected failure: " + emb.Failure);

            // Pure non-shared-vertex T-junction: tip (1, 0) touches open interior of (0, 0)-(2, 0) with 0 shared vertices.
            DMesh3 pureT = new DMesh3();
            int p0 = pureT.AppendVertex(new Vector3d(0, 0, 0));
            int p1 = pureT.AppendVertex(new Vector3d(2, 0, 0));
            int p2 = pureT.AppendVertex(new Vector3d(1, 2, 0));
            pureT.AppendTriangle(p0, p1, p2);
            int q0 = pureT.AppendVertex(new Vector3d(1, 0, 0));
            int q1 = pureT.AppendVertex(new Vector3d(0.5, -1, 0));
            int q2 = pureT.AppendVertex(new Vector3d(1.5, -1, 0));
            pureT.AppendTriangle(q0, q1, q2);

            ExactMeshArrangement arrT = BuildArrangement(pureT);
            CoplanarPlaneRef refT = CoplanarPlaneRef.FromTriangle(arrT, 0);
            CoplanarEmbeddingResult embT = ExactMeshCoplanarPlane.CertifyEmbedding(arrT, refT, AllTrianglesOfMesh(arrT, 0));
            Assert.False(embT.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.BoundaryEdgeIntersection, embT.Failure);
        }

        [Fact]
        public void CertifyEmbedding_OppositeNormalOverlappingSheets_FailsCondition4()
        {
            // Outer sheet [0, 4]^2 (+Z normal), inner sheet [1, 3]^2 (-Z normal): no crossing edges,
            // no shared vertices, opposite 3D normals -> E1 condition (4) must NOT cancel them!
            DMesh3 m = MakeGrid(1, 1, x0: 0, y0: 0, dx: 4, dy: 4, flipNormal: false);
            DMesh3 inner = MakeGrid(1, 1, x0: 1, y0: 1, dx: 2, dy: 2, flipNormal: true);
            new MeshEditor(m).AppendMesh(inner);

            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.False(emb.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, emb.Failure);
        }

        [Fact]
        public void CertifyEmbedding_HorizontalWitnessCoveringDegree_RejectsNestedAndAcceptsDisjoint()
        {
            // Single horizontal-bottom triangle [0, 4] x [0, 2] containing nested inner triangle [1, 3] x [0.25, 1]:
            // exercises the horizontal-edge vertical +v ray branch of Condition (4) (smallest vertical span = 0).
            var pts = new[] {
                new Vector2d(0, 0), new Vector2d(4, 0), new Vector2d(2, 3),
                new Vector2d(1, 0.5), new Vector2d(3, 0.5), new Vector2d(2, 1.5)
            };
            DMesh3 nested = MakePlanarMesh(pts, new[,] { { 0, 1, 2 }, { 3, 4, 5 } });
            ExactMeshArrangement arrN = BuildArrangement(nested);
            CoplanarPlaneRef refN = CoplanarPlaneRef.FromTriangle(arrN, 0);
            CoplanarEmbeddingResult embN = ExactMeshCoplanarPlane.CertifyEmbedding(arrN, refN, AllTrianglesOfMesh(arrN, 0));
            Assert.False(embN.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, embN.Failure);

            // Same two triangles shifted apart (horizontal witness edges on both) -> accepted.
            var ptsOk = new[] {
                new Vector2d(0, 0), new Vector2d(4, 0), new Vector2d(2, 3),
                new Vector2d(0, -3), new Vector2d(4, -3), new Vector2d(2, -1)
            };
            DMesh3 ok = MakePlanarMesh(ptsOk, new[,] { { 0, 1, 2 }, { 3, 4, 5 } });
            ExactMeshArrangement arrOk = BuildArrangement(ok);
            CoplanarPlaneRef refOk = CoplanarPlaneRef.FromTriangle(arrOk, 0);
            CoplanarEmbeddingResult embOk = ExactMeshCoplanarPlane.CertifyEmbedding(arrOk, refOk, AllTrianglesOfMesh(arrOk, 0));
            Assert.True(embOk.IsEmbedded, "Disjoint horizontal-witness triangles failed: " + embOk.Failure);
            Assert.Equal(2, embOk.BoundaryLoopCount);
        }

        [Fact]
        public void CertifyEmbedding_Spiral450SelfOverlap_Rejected()
        {
            DMesh3 spiral = MakeSpiral();
            ExactMeshArrangement arr = BuildArrangement(spiral);

            // Collect top-face triangles (z == 1).
            int topRef = -1;
            foreach (int ti in arr.MeshTriangles[0]) {
                ExactMeshArrangement.InputTriangle t = arr.Triangles[ti];
                if (t.V0.z == 1.0 && t.V1.z == 1.0 && t.V2.z == 1.0) {
                    topRef = ti;
                    break;
                }
            }
            Assert.True(topRef >= 0);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, topRef);
            List<int> topTris = CoplanarTriangles(arr, 0, planeRef);
            Assert.Equal(10, topTris.Count); // 5 quads * 2 tris, with step 4 overlapping step 0

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, topTris);
            Assert.False(emb.IsEmbedded);
        }

        [Fact]
        public void CertifyEmbedding_BranchPointDoubleWrap4Pi_Rejected()
        {
            // 6 triangles wrapping 720 degrees (two full turns) around interior origin (0, 0, 0).
            var m = new DMesh3();
            int center = m.AppendVertex(new Vector3d(0, 0, 0));
            var ring = new int[6];
            for (int k = 0; k < 6; ++k) {
                double ang = 4.0 * Math.PI * k / 6.0;
                // Slightly perturb second turn radii so boundary edges do not share welded vertices.
                double r = k < 3 ? 2.0 : 3.0;
                ring[k] = m.AppendVertex(new Vector3d(r * Math.Cos(ang), r * Math.Sin(ang), 0));
            }
            for (int k = 0; k < 6; ++k)
                m.AppendTriangle(center, ring[k], ring[(k + 1) % 6]);

            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, AllTrianglesOfMesh(arr, 0));
            Assert.False(emb.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.OverlappingWedges, emb.Failure);
        }

        [Fact]
        public void CertifyEmbedding_FoldedEdgeDuplicateTrianglesAndNestedOverlap_Rejected()
        {
            // Folded edge: two triangles sharing (0,0)-(2,0) on the SAME (+Y) side.
            DMesh3 folded = new DMesh3();
            int a = folded.AppendVertex(new Vector3d(0, 0, 0));
            int b = folded.AppendVertex(new Vector3d(2, 0, 0));
            int c1 = folded.AppendVertex(new Vector3d(1, 1, 0));
            int c2 = folded.AppendVertex(new Vector3d(1, 2, 0));
            folded.AppendTriangle(a, b, c1);
            folded.AppendTriangle(b, a, c2);
            ExactMeshArrangement arrF = BuildArrangement(folded);
            CoplanarEmbeddingResult embF = ExactMeshCoplanarPlane.CertifyEmbedding(arrF, CoplanarPlaneRef.FromTriangle(arrF, 0), AllTrianglesOfMesh(arrF, 0));
            Assert.False(embF.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.FoldedOrDuplicateEdge, embF.Failure);

            // Identical-corner duplicate triangles (2 welded copies of one triangle -> FoldedOrDuplicateEdge).
            DMesh3 dup = MakePlanarMesh(
                new[] { new Vector2d(0, 0), new Vector2d(2, 0), new Vector2d(1, 2) },
                new[,] { { 0, 1, 2 } });
            new MeshEditor(dup).AppendMesh(MakePlanarMesh(
                new[] { new Vector2d(0, 0), new Vector2d(2, 0), new Vector2d(1, 2) },
                new[,] { { 0, 1, 2 } }));
            ExactMeshArrangement arrD = BuildArrangement(dup);
            CoplanarEmbeddingResult embD = ExactMeshCoplanarPlane.CertifyEmbedding(arrD, CoplanarPlaneRef.FromTriangle(arrD, 0), AllTrianglesOfMesh(arrD, 0));
            Assert.False(embD.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.FoldedOrDuplicateEdge, embD.Failure);

            // Nested overlapping island inside a hole.
            DMesh3 nestedOverlap = MakeSquareWithHole(withIsland: true, overlappingSecondIsland: true);
            ExactMeshArrangement arrNO = BuildArrangement(nestedOverlap);
            CoplanarEmbeddingResult embNO = ExactMeshCoplanarPlane.CertifyEmbedding(arrNO, CoplanarPlaneRef.FromTriangle(arrNO, 0), AllTrianglesOfMesh(arrNO, 0));
            Assert.False(embNO.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, embNO.Failure);

            // Overlapping bowtie wedges at shared vertex.
            DMesh3 overlapPinch = MakePlanarMesh(
                new[] { new Vector2d(0, 0), new Vector2d(2, 0), new Vector2d(1, 2), new Vector2d(2, 1), new Vector2d(-1, 2) },
                new[,] { { 0, 1, 2 }, { 0, 3, 4 } });
            ExactMeshArrangement arrOP = BuildArrangement(overlapPinch);
            CoplanarEmbeddingResult embOP = ExactMeshCoplanarPlane.CertifyEmbedding(arrOP, CoplanarPlaneRef.FromTriangle(arrOP, 0), AllTrianglesOfMesh(arrOP, 0));
            Assert.False(embOP.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.OverlappingWedges, embOP.Failure);

            // Off-plane triangle rejected as NotCoplanar.
            DMesh3 offPlane = new DMesh3();
            int v0 = offPlane.AppendVertex(new Vector3d(0, 0, 0));
            int v1 = offPlane.AppendVertex(new Vector3d(2, 0, 0));
            int v2 = offPlane.AppendVertex(new Vector3d(0, 2, 0));
            int v3 = offPlane.AppendVertex(new Vector3d(0, 0, 1));
            offPlane.AppendTriangle(v0, v1, v2);
            offPlane.AppendTriangle(v0, v1, v3);
            ExactMeshArrangement arrOff = BuildArrangement(offPlane);
            CoplanarEmbeddingResult embOff = ExactMeshCoplanarPlane.CertifyEmbedding(arrOff, CoplanarPlaneRef.FromTriangle(arrOff, 0), AllTrianglesOfMesh(arrOff, 0));
            Assert.False(embOff.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.NotCoplanar, embOff.Failure);
        }

        // ---- CoplanarTrapMap: S2 degeneracies (vertical edges, equal x, walls, exact points, depth guard) ----

        [Fact]
        public void TrapMap_VerticalEdgesEqualXAndWallQueries_ExactMatchAgainstOracle()
        {
            // 4x4 grid has many vertical edges and collinear equal-x vertices.
            DMesh3 grid = MakeGrid(4, 4);
            ExactMeshArrangement arr = BuildArrangement(grid);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.True(emb.IsEmbedded);

            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            Assert.True(map.BuildSucceeded);
            Assert.True(map.VerifyIntegrity(arr, out string err), err);

            // 1. Every input vertex (including duplicate-coord unmerged ExactPoint3 at same position!).
            for (int v = 0; v < grid.VertexCount; ++v) {
                int pid = arr.VertexPoints[0][v];
                AssertLocateMatchesOracle(arr, planeRef, map, tris, pid);
            }
            ExactPoint3 dupVertex = arr.Exact(arr.VertexPoints[0][7]);
            int dupPid = arr.AddPoint(ExactPoint3.Create(dupVertex.X, dupVertex.Y, dupVertex.Z, dupVertex.W));
            AssertLocateMatchesOracle(arr, planeRef, map, tris, dupPid);

            // 2. Midpoint of every edge (vertical, horizontal, diagonal; both flat interior and boundary).
            for (int e = 0; e < emb.Edges.Count; ++e) {
                CoplanarEdge ce = emb.Edges[e];
                int midPid = arr.AddPoint(ExactMidpoint(arr, ce.P, ce.Q));
                AssertLocateMatchesOracle(arr, planeRef, map, tris, midPid);
                TrapLocation loc = map.Locate(arr, midPid);
                Assert.Equal(TrapLocationKind.Edge, loc.Kind);
                if (ce.IsBoundary)
                    Assert.True((loc.TriA >= 0) ^ (loc.TriB >= 0));
                else
                    Assert.True(loc.TriA >= 0 && loc.TriB >= 0 && loc.TriA != loc.TriB);
            }

            // 3. Centroid of every triangle.
            foreach (int ti in tris) {
                Index3i c = arr.Triangles[ti].Corners;
                int centPid = arr.AddPoint(ExactCentroid(arr, c.a, c.b, c.c));
                AssertLocateMatchesOracle(arr, planeRef, map, tris, centPid);
            }

            // 4. Points strictly on vertical walls x == 1, 2, 3 (above, below, and inside mesh; both interior and on-edge).
            // Use exact midpoints of vertices at the same x-coordinate (and shifted outside top/bottom).
            for (int col = 0; col <= 4; ++col) {
                // Exterior points directly above and below column vertices (same x, y = -1 and y = 5).
                ExactPoint3 vBot = arr.Exact(arr.VertexPoints[0][col]);
                ExactPoint3 vTop = arr.Exact(arr.VertexPoints[0][4 * 5 + col]);
                ExactPoint3 dy = arr.Exact(arr.VertexPoints[0][5]);
                BigInteger stepY = dy.Y - vBot.Y;
                int belowPid = arr.AddPoint(ExactPoint3.Create(vBot.X, vBot.Y - stepY, vBot.Z, vBot.W));
                int abovePid = arr.AddPoint(ExactPoint3.Create(vTop.X, vTop.Y + stepY, vTop.Z, vTop.W));
                AssertLocateMatchesOracle(arr, planeRef, map, tris, belowPid);
                AssertLocateMatchesOracle(arr, planeRef, map, tris, abovePid);
                Assert.Equal(TrapLocationKind.Outside, map.Locate(arr, belowPid).Kind);
                Assert.Equal(TrapLocationKind.Outside, map.Locate(arr, abovePid).Kind);
            }

            // 5. Slanted triangle with vertical wall passing through interior (query directly above/below apex).
            DMesh3 diamond = MakePlanarMesh(
                new[] { new Vector2d(0, 1), new Vector2d(2, 0), new Vector2d(4, 1), new Vector2d(2, 3), new Vector2d(2, 1.25) },
                new[,] { { 0, 1, 4 }, { 1, 2, 4 }, { 2, 3, 4 }, { 3, 0, 4 } });
            ExactMeshArrangement arrD = BuildArrangement(diamond);
            CoplanarPlaneRef refD = CoplanarPlaneRef.FromTriangle(arrD, 0);
            List<int> dTris = AllTrianglesOfMesh(arrD, 0);
            CoplanarEmbeddingResult embD = ExactMeshCoplanarPlane.CertifyEmbedding(arrD, refD, dTris);
            Assert.True(embD.IsEmbedded);
            CoplanarTrapMap mapD = CoplanarTrapMap.Build(arrD, embD);
            Assert.True(mapD.BuildSucceeded);
            Assert.True(mapD.VerifyIntegrity(arrD, out string errD), errD);
            // Vertical spokes (1-4) and (4-3) share x == 2; test points along x == 2!
            int v1 = arrD.VertexPoints[0][1], v3 = arrD.VertexPoints[0][3], v4 = arrD.VertexPoints[0][4];
            AssertLocateMatchesOracle(arrD, refD, mapD, dTris, arrD.AddPoint(ExactMidpoint(arrD, v1, v4)));
            AssertLocateMatchesOracle(arrD, refD, mapD, dTris, arrD.AddPoint(ExactMidpoint(arrD, v4, v3)));
        }

        [Fact]
        public void TrapMap_DepthGuardRebuildAndFallback_Deterministic()
        {
            DMesh3 grid = MakeGrid(6, 6);
            ExactMeshArrangement arr = BuildArrangement(grid);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);
            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.True(emb.IsEmbedded);

            // Normal build succeeds within default cap.
            CoplanarTrapMap normal = CoplanarTrapMap.Build(arr, emb);
            Assert.True(normal.BuildSucceeded);
            Assert.Equal(0, normal.SeedUsed);
            Assert.Equal(1, normal.Attempts);
            Assert.True(normal.MaxDepth <= CoplanarTrapMap.DefaultDepthCap(emb.Edges.Count));
            Assert.True(normal.VerifyIntegrity(arr, out string err), err);

            // Impossible depth cap forces deterministic retries across all 4 seeds and returns BuildSucceeded == false.
            CoplanarTrapMap fallback = CoplanarTrapMap.Build(arr, emb, depthCap: 2, maxAttempts: 4);
            Assert.False(fallback.BuildSucceeded);
            Assert.Equal(-1, fallback.SeedUsed);
            Assert.Equal(4, fallback.Attempts);
            Assert.Throws<InvalidOperationException>(() => fallback.Locate(arr, arr.Triangles[0].Corners.a));

            // Tight cap just below seed 0's depth: if any seed in 1..15 achieves a lower depth, verify rebuild picks it!
            int seed0Depth = normal.MaxDepth;
            CoplanarTrapMap tighter = CoplanarTrapMap.Build(arr, emb, depthCap: seed0Depth - 1, maxAttempts: 16);
            if (tighter.BuildSucceeded) {
                Assert.True(tighter.SeedUsed >= 1);
                Assert.Equal(tighter.SeedUsed + 1, tighter.Attempts);
                Assert.True(tighter.MaxDepth <= seed0Depth - 1);
                Assert.True(tighter.VerifyIntegrity(arr, out string errT), errT);
            } else {
                Assert.Equal(16, tighter.Attempts);
            }
        }

        [Fact]
        public void TrapMapAndEmbedding_InputOrderIndependentAndReusable()
        {
            DMesh3 g1 = MakeGrid(4, 4);
            // Reverse triangle order in a second mesh.
            DMesh3 g2 = new DMesh3();
            for (int v = 0; v < g1.VertexCount; ++v)
                g2.AppendVertex(g1.GetVertex(v));
            for (int t = g1.TriangleCount - 1; t >= 0; --t) {
                Index3i tri = g1.GetTriangle(t);
                g2.AppendTriangle(tri.a, tri.b, tri.c);
            }

            ExactMeshArrangement arr1 = BuildArrangement(g1);
            ExactMeshArrangement arr2 = BuildArrangement(g2);
            CoplanarPlaneRef ref1 = CoplanarPlaneRef.FromTriangle(arr1, 0);
            CoplanarPlaneRef ref2 = CoplanarPlaneRef.FromTriangle(arr2, 0);

            CoplanarEmbeddingResult emb1a = ExactMeshCoplanarPlane.CertifyEmbedding(arr1, ref1, AllTrianglesOfMesh(arr1, 0));
            CoplanarEmbeddingResult emb1b = ExactMeshCoplanarPlane.CertifyEmbedding(arr1, ref1, AllTrianglesOfMesh(arr1, 0));
            CoplanarEmbeddingResult emb2 = ExactMeshCoplanarPlane.CertifyEmbedding(arr2, ref2, AllTrianglesOfMesh(arr2, 0));
            Assert.True(emb1a.IsEmbedded && emb1b.IsEmbedded && emb2.IsEmbedded);

            CoplanarTrapMap map1a = CoplanarTrapMap.Build(arr1, emb1a);
            CoplanarTrapMap map1b = CoplanarTrapMap.Build(arr1, emb1b);
            CoplanarTrapMap map2 = CoplanarTrapMap.Build(arr2, emb2);

            Assert.Equal(map1a.MaxDepth, map1b.MaxDepth);
            Assert.Equal(map1a.NodeCount, map1b.NodeCount);
            Assert.Equal(map1a.TrapezoidCount, map1b.TrapezoidCount);
            Assert.Equal(map1a.SeedUsed, map1b.SeedUsed);

            // Reversed triangle order produces identical canonical DAG structure!
            Assert.Equal(map1a.MaxDepth, map2.MaxDepth);
            Assert.Equal(map1a.NodeCount, map2.NodeCount);
            Assert.Equal(map1a.TrapezoidCount, map2.TrapezoidCount);
            Assert.Equal(map1a.SeedUsed, map2.SeedUsed);
        }

        // ---- Invariance over Similarity.All() ----

        // Build an exact coplanar 3D frame matching Similarity s: for axis-aligned/exact similarities,
        // uses s.Apply directly; for 3D-tilted rotations, quantizes the basis to 24-bit dyadic multiples
        // so linear combinations o + x*u + y*v suffer zero IEEE-754 rounding and stay 100% coplanar in 3D.
        static Vector3d MapCoplanarPoint(Similarity s, double x, double y)
        {
            if (s.Rotation.EpsilonEqual(Matrix3d.Identity, 0))
                return s.Apply(new Vector3d(x, y, 0));

            // Quantize to a power-of-two grid relative to s.Scale (12 mantissa bits below s.Scale):
            // even under RotatedUtmMillimetre (Translation ~5.7e6, Scale 1e-3, span ~32 bits),
            // o + x*u + y*v fits inside 45 <= 53 mantissa bits with zero rounding error (exact 3D coplanarity).
            int expScale = (int)Math.Floor(Math.Log(Math.Max(s.Scale, 1e-30), 2.0));
            double step = Math.Pow(2.0, expScale - 12);
            Vector3d Q(Vector3d p) => new Vector3d(
                Math.Round(p.x / step) * step,
                Math.Round(p.y / step) * step,
                Math.Round(p.z / step) * step);
            Vector3d o = Q(s.Translation);
            Vector3d u = Q(s.ApplyDirection(Vector3d.AxisX) * s.Scale);
            Vector3d v = Q(s.ApplyDirection(Vector3d.AxisY) * s.Scale);
            return o + x * u + y * v;
        }

        static DMesh3 TransformCoplanarMesh(DMesh3 src, Similarity s)
        {
            var dst = new DMesh3();
            for (int v = 0; v < src.VertexCount; ++v) {
                Vector3d p = src.GetVertex(v);
                dst.AppendVertex(MapCoplanarPoint(s, p.x, p.y));
            }
            for (int t = 0; t < src.TriangleCount; ++t) {
                Index3i tri = src.GetTriangle(t);
                dst.AppendTriangle(tri.a, tri.b, tri.c);
            }
            return dst;
        }

        [Fact]
        public void EmbeddingAndTrapMap_InvariantOverSimilarityAll()
        {
            DMesh3 baseHole = MakeSquareWithHole(withIsland: true);
            DMesh3 baseNonManifold = new DMesh3();
            {
                int a = baseNonManifold.AppendVertex(new Vector3d(0, 0, 0));
                int b = baseNonManifold.AppendVertex(new Vector3d(2, 0, 0));
                int c1 = baseNonManifold.AppendVertex(new Vector3d(1, 1, 0));
                int c2 = baseNonManifold.AppendVertex(new Vector3d(1, -1, 0));
                baseNonManifold.AppendTriangle(a, b, c1);
                baseNonManifold.AppendTriangle(b, a, c2);
                int a2 = baseNonManifold.AppendVertex(new Vector3d(0, 0, 0));
                int b2 = baseNonManifold.AppendVertex(new Vector3d(2, 0, 0));
                int c3 = baseNonManifold.AppendVertex(new Vector3d(1, 2, 0));
                baseNonManifold.AppendTriangle(a2, b2, c3);
            }
            DMesh3 baseOppOverlap = MakeGrid(1, 1, 0, 0, 4, 4, flipNormal: false);
            new MeshEditor(baseOppOverlap).AppendMesh(MakeGrid(1, 1, 1, 1, 2, 2, flipNormal: true));

            CoplanarTrapMap baselineMap = null;
            string[] baselineEdges = null;
            string[] baselineLocates = null;
            int exactCount = 0;

            foreach (Similarity s in Similarity.All()) {
                // 1. Valid hole+island mesh stays embedded with verified TrapMap in every frame.
                DMesh3 mh = TransformCoplanarMesh(baseHole, s);
                ExactMeshArrangement arr = BuildArrangement(mh);
                CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
                List<int> tris = AllTrianglesOfMesh(arr, 0);

                CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
                Assert.True(emb.IsEmbedded, $"Frame '{s.Name}' failed E1: {emb.Failure}");
                Assert.Equal(3, emb.BoundaryLoopCount);

                CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
                Assert.True(map.BuildSucceeded, $"Frame '{s.Name}' TrapMap exceeded depth cap");
                Assert.True(map.VerifyIntegrity(arr, out string err), $"Frame '{s.Name}': {err}");

                // Map arrangement point IDs back to baseHole vertex IDs for frame-invariant comparison.
                var ptToOrigV = new Dictionary<int, int>(mh.VertexCount);
                for (int vid = 0; vid < mh.VertexCount; ++vid)
                    ptToOrigV[arr.VertexPoints[0][vid]] = vid;

                var edgeSigs = new string[emb.Edges.Count];
                for (int i = 0; i < emb.Edges.Count; ++i) {
                    CoplanarEdge e = emb.Edges[i];
                    int va = ptToOrigV[e.P], vb = ptToOrigV[e.Q];
                    int loV = va < vb ? va : vb, hiV = va < vb ? vb : va;
                    int tA = e.AboveTri, tB = e.BelowTri;
                    int loT = tA < tB ? tA : tB, hiT = tA < tB ? tB : tA;
                    edgeSigs[i] = $"{loV}-{hiV}:{e.IsFlat}:{loT},{hiT}";
                }
                Array.Sort(edgeSigs, StringComparer.Ordinal);

                var locateSigs = new List<string>(tris.Count * 3);
                foreach (int ti in tris) {
                    Index3i c = arr.Triangles[ti].Corners;
                    AssertLocateMatchesOracle(arr, planeRef, map, tris, c.a);
                    TrapLocation locV = map.Locate(arr, c.a);
                    locateSigs.Add($"V{ti}:{locV.Kind}:{ptToOrigV[locV.VertexId]}");

                    int cent = arr.AddPoint(ExactCentroid(arr, c.a, c.b, c.c));
                    AssertLocateMatchesOracle(arr, planeRef, map, tris, cent);
                    TrapLocation locC = map.Locate(arr, cent);
                    locateSigs.Add($"C{ti}:{locC.Kind}:{locC.Triangle}");

                    int mid = arr.AddPoint(ExactMidpoint(arr, c.a, c.b));
                    AssertLocateMatchesOracle(arr, planeRef, map, tris, mid);
                    TrapLocation locM = map.Locate(arr, mid);
                    int mLo = locM.TriA < locM.TriB ? locM.TriA : locM.TriB;
                    int mHi = locM.TriA < locM.TriB ? locM.TriB : locM.TriA;
                    locateSigs.Add($"M{ti}:{locM.Kind}:{mLo},{mHi}");
                }

                if (s == Similarity.Identity) {
                    baselineMap = map;
                    baselineEdges = edgeSigs;
                    baselineLocates = locateSigs.ToArray();
                } else {
                    Assert.Equal(baselineEdges, edgeSigs);
                    Assert.Equal(baselineLocates, locateSigs.ToArray());
                }
                if (s.IsExact) {
                    exactCount++;
                    Assert.Equal(baselineMap.MaxDepth, map.MaxDepth);
                    Assert.Equal(baselineMap.NodeCount, map.NodeCount);
                    Assert.Equal(baselineMap.TrapezoidCount, map.TrapezoidCount);
                    Assert.Equal(baselineMap.SeedUsed, map.SeedUsed);
                }

                // 2. Non-manifold 3-triangle welded edge stays rejected in every frame.
                DMesh3 mnm = TransformCoplanarMesh(baseNonManifold, s);
                ExactMeshArrangement arrNM = BuildArrangement(mnm);
                CoplanarEmbeddingResult embNM = ExactMeshCoplanarPlane.CertifyEmbedding(
                    arrNM, CoplanarPlaneRef.FromTriangle(arrNM, 0), AllTrianglesOfMesh(arrNM, 0));
                Assert.False(embNM.IsEmbedded, $"Frame '{s.Name}' accepted non-manifold edge");
                Assert.Equal(CoplanarEmbeddingFailure.NonManifoldEdge, embNM.Failure);

                // 3. Opposite-normal nested overlapping sheets stay rejected in every frame.
                DMesh3 moo = TransformCoplanarMesh(baseOppOverlap, s);
                ExactMeshArrangement arrOO = BuildArrangement(moo);
                CoplanarEmbeddingResult embOO = ExactMeshCoplanarPlane.CertifyEmbedding(
                    arrOO, CoplanarPlaneRef.FromTriangle(arrOO, 0), AllTrianglesOfMesh(arrOO, 0));
                Assert.False(embOO.IsEmbedded, $"Frame '{s.Name}' accepted opposite-normal overlap");
                Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, embOO.Failure);
            }

            Assert.True(exactCount >= 3);
        }

        [Fact]
        public void EmbeddingAndTrapMap_AllThreeCoordinatePlanes_Axis0Axis1Axis2()
        {
            // Verify projection onto YZ (Axis=0), XZ (Axis=1), and XY (Axis=2) planes.
            DMesh3 xy = MakeSquareWithHole(withIsland: true);
            foreach (int axis in new[] { 0, 1, 2 }) {
                var m = new DMesh3();
                for (int v = 0; v < xy.VertexCount; ++v) {
                    Vector3d p = xy.GetVertex(v);
                    if (axis == 0) m.AppendVertex(new Vector3d(3.0, p.x, p.y));
                    else if (axis == 1) m.AppendVertex(new Vector3d(p.y, -2.0, p.x));
                    else m.AppendVertex(new Vector3d(p.x, p.y, 5.0));
                }
                for (int t = 0; t < xy.TriangleCount; ++t) {
                    Index3i tri = xy.GetTriangle(t);
                    m.AppendTriangle(tri.a, tri.b, tri.c);
                }

                ExactMeshArrangement arr = BuildArrangement(m);
                CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
                Assert.Equal(axis, planeRef.Axis);
                List<int> tris = AllTrianglesOfMesh(arr, 0);
                CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
                Assert.True(emb.IsEmbedded, $"Axis {axis} failed E1: {emb.Failure}");
                Assert.Equal(3, emb.BoundaryLoopCount);

                CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
                Assert.True(map.BuildSucceeded);
                Assert.True(map.VerifyIntegrity(arr, out string err), err);
                foreach (int ti in tris) {
                    Index3i c = arr.Triangles[ti].Corners;
                    int cent = arr.AddPoint(ExactCentroid(arr, c.a, c.b, c.c));
                    AssertLocateMatchesOracle(arr, planeRef, map, tris, cent);
                }
            }
        }

        [Fact]
        public void EmbeddingAndTrapMap_MixedExponentsAndExtremeScales_Exact()
        {
            // Mixed exponents (> 60 bits apart: 1e-10 tiny triangle inside 1e+10 huge outer triangle, where
            // grid-shifted arr.Approx loses precision on the tiny triangle while exact input coords stay exact).
            var mixedNested = MakePlanarMesh(
                new[] {
                    new Vector2d(-1e10, -1e10), new Vector2d(1e10, -1e10), new Vector2d(0, 1e10),
                    new Vector2d(0, 0), new Vector2d(1e-10, 0), new Vector2d(0, 1e-10)
                },
                new[,] { { 0, 1, 2 }, { 3, 4, 5 } });
            ExactMeshArrangement arrM = BuildArrangement(mixedNested);
            CoplanarEmbeddingResult embM = ExactMeshCoplanarPlane.CertifyEmbedding(
                arrM, CoplanarPlaneRef.FromTriangle(arrM, 0), AllTrianglesOfMesh(arrM, 0));
            Assert.False(embM.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, embM.Failure);

            // Disjoint tiny triangle at 1e-10 beside huge triangle at 1e+10 -> accepted and TrapMap locates both.
            var mixedDisjoint = MakePlanarMesh(
                new[] {
                    new Vector2d(1e10, 0), new Vector2d(2e10, 0), new Vector2d(1.5e10, 1e10),
                    new Vector2d(0, 0), new Vector2d(1e-10, 0), new Vector2d(0, 1e-10)
                },
                new[,] { { 0, 1, 2 }, { 3, 4, 5 } });
            ExactMeshArrangement arrMD = BuildArrangement(mixedDisjoint);
            CoplanarPlaneRef refMD = CoplanarPlaneRef.FromTriangle(arrMD, 0);
            List<int> trisMD = AllTrianglesOfMesh(arrMD, 0);
            CoplanarEmbeddingResult embMD = ExactMeshCoplanarPlane.CertifyEmbedding(arrMD, refMD, trisMD);
            Assert.True(embMD.IsEmbedded, "Mixed disjoint failed: " + embMD.Failure);
            Assert.Equal(2, embMD.BoundaryLoopCount);
            CoplanarTrapMap mapMD = CoplanarTrapMap.Build(arrMD, embMD);
            Assert.True(mapMD.BuildSucceeded);
            Assert.True(mapMD.VerifyIntegrity(arrMD, out string errMD), errMD);
            foreach (int ti in trisMD) {
                Index3i c = arrMD.Triangles[ti].Corners;
                int cent = arrMD.AddPoint(ExactCentroid(arrMD, c.a, c.b, c.c));
                AssertLocateMatchesOracle(arrMD, refMD, mapMD, trisMD, cent);
            }

            // Extreme power-of-two scales 2^-100 and 2^+100.
            foreach (double scale in new[] { Math.Pow(2.0, -100), Math.Pow(2.0, 100) }) {
                DMesh3 g = MakeSquareWithHole(withIsland: true);
                var scaled = new DMesh3();
                for (int v = 0; v < g.VertexCount; ++v)
                    scaled.AppendVertex(g.GetVertex(v) * scale);
                for (int t = 0; t < g.TriangleCount; ++t) {
                    Index3i tri = g.GetTriangle(t);
                    scaled.AppendTriangle(tri.a, tri.b, tri.c);
                }
                ExactMeshArrangement arrS = BuildArrangement(scaled);
                CoplanarPlaneRef refS = CoplanarPlaneRef.FromTriangle(arrS, 0);
                List<int> trisS = AllTrianglesOfMesh(arrS, 0);
                CoplanarEmbeddingResult embS = ExactMeshCoplanarPlane.CertifyEmbedding(arrS, refS, trisS);
                Assert.True(embS.IsEmbedded, $"Scale {scale} failed E1: {embS.Failure}");
                CoplanarTrapMap mapS = CoplanarTrapMap.Build(arrS, embS);
                Assert.True(mapS.BuildSucceeded);
                Assert.True(mapS.VerifyIntegrity(arrS, out string errS), errS);
                foreach (int ti in trisS) {
                    Index3i c = arrS.Triangles[ti].Corners;
                    AssertLocateMatchesOracle(arrS, refS, mapS, trisS, arrS.AddPoint(ExactCentroid(arrS, c.a, c.b, c.c)));
                }
            }
        }

        [Fact]
        public void CertifyEmbedding_HighDegreePinchVertex_AcceptsAndLocates()
        {
            // 32 disconnected narrow triangles all meeting at one pinch vertex (0, 0) with gaps between them
            // (exercises O(log deg(v)) next_right_face_vertex binary search in Condition 4).
            int petals = 32;
            var m = new DMesh3();
            int apex = m.AppendVertex(new Vector3d(0, 0, 0));
            for (int k = 0; k < petals; ++k) {
                double a0 = 2.0 * Math.PI * (2 * k) / (2 * petals);
                double a1 = 2.0 * Math.PI * (2 * k + 1) / (2 * petals);
                int v0 = m.AppendVertex(new Vector3d(2.0 * Math.Cos(a0), 2.0 * Math.Sin(a0), 0));
                int v1 = m.AppendVertex(new Vector3d(2.0 * Math.Cos(a1), 2.0 * Math.Sin(a1), 0));
                m.AppendTriangle(apex, v0, v1);
            }
            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.True(emb.IsEmbedded, "High-degree pinch failed: " + emb.Failure);
            Assert.Equal(1, emb.BoundaryLoopCount);

            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            Assert.True(map.BuildSucceeded);
            Assert.True(map.VerifyIntegrity(arr, out string err), err);
            Assert.Equal(petals, emb.VertexDegree(arr.VertexPoints[0][0]));
            Assert.Equal(0, emb.VertexDegree(-1));
            for (int ti = 0; ti < tris.Count; ti += 4) {
                Index3i c = arr.Triangles[ti].Corners;
                AssertLocateMatchesOracle(arr, planeRef, map, tris, arr.AddPoint(ExactCentroid(arr, c.a, c.b, c.c)));
            }
        }

        [Fact]
        public void CertifyEmbedding_ManyDisconnectedTiles_ExpectedNLogNCondition4()
        {
            // N-S4: 20x20 = 400 disconnected small square tiles (800 triangles, 1600 boundary edges, 400 loops)
            // on one plane (PCB-like top face). Under O(loops * edges) this would be O(n^2); under the
            // trapezoidal dual-graph BFS it runs in expected O(b log b).
            int grid = 20;
            DMesh3 m = new DMesh3();
            for (int gy = 0; gy < grid; ++gy) {
                for (int gx = 0; gx < grid; ++gx) {
                    double x0 = gx * 2.0, y0 = gy * 2.0;
                    int v0 = m.AppendVertex(new Vector3d(x0, y0, 0));
                    int v1 = m.AppendVertex(new Vector3d(x0 + 1.0, y0, 0));
                    int v2 = m.AppendVertex(new Vector3d(x0 + 1.0, y0 + 1.0, 0));
                    int v3 = m.AppendVertex(new Vector3d(x0, y0 + 1.0, 0));
                    m.AppendTriangle(v0, v1, v2);
                    m.AppendTriangle(v0, v2, v3);
                }
            }
            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            Assert.True(emb.IsEmbedded, "400 disconnected tiles failed E1: " + emb.Failure);
            Assert.Equal(grid * grid, emb.BoundaryLoopCount);

            // Adding one small nested opposite-normal tile strictly inside tile (10, 10) must be caught!
            int n0 = m.AppendVertex(new Vector3d(20.25, 20.25, 0));
            int n1 = m.AppendVertex(new Vector3d(20.75, 20.25, 0));
            int n2 = m.AppendVertex(new Vector3d(20.75, 20.75, 0));
            int n3 = m.AppendVertex(new Vector3d(20.25, 20.75, 0));
            m.AppendTriangle(n0, n2, n1); // opposite normal (-Z)
            m.AppendTriangle(n0, n3, n2);
            ExactMeshArrangement arrOverlap = BuildArrangement(m);
            CoplanarPlaneRef refOverlap = CoplanarPlaneRef.FromTriangle(arrOverlap, 0);
            CoplanarEmbeddingResult embOverlap = ExactMeshCoplanarPlane.CertifyEmbedding(
                arrOverlap, refOverlap, AllTrianglesOfMesh(arrOverlap, 0));
            Assert.False(embOverlap.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, embOverlap.Failure);
        }

        [Fact]
        public void VerifyBoundaryCoveringDegree_DepthCapExceeded_FailsClosedAndPreservesInput()
        {
            DMesh3 fan = MakeFan(16);
            ExactMeshArrangement arr = BuildArrangement(fan);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, AllTrianglesOfMesh(arr, 0));
            Assert.True(emb.IsEmbedded);

            // Build boundary edges in reverse order so sorting would visibly mutate the caller's array if done in place.
            int b = emb.BoundaryEdgeIndices.Count;
            var bdEdges = new CoplanarEdge[b];
            for (int i = 0; i < b; ++i) {
                CoplanarEdge e = emb.Edges[emb.BoundaryEdgeIndices[b - 1 - i]];
                int dirAbove = e.AboveTri >= 0 ? 1 : 0;
                bdEdges[i] = new CoplanarEdge(e.P, e.Q, dirAbove, 1 - dirAbove, false);
            }
            var snapshot = (CoplanarEdge[])bdEdges.Clone();

            // Depth cap 2 is impossible for 16 boundary edges: must fail closed with DepthCapExceeded.
            bool ok = CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, bdEdges, out CoplanarEmbeddingFailure failure, depthCap: 2);
            Assert.False(ok);
            Assert.Equal(CoplanarEmbeddingFailure.DepthCapExceeded, failure);

            // Verify caller's array was not mutated in place.
            for (int i = 0; i < b; ++i) {
                Assert.Equal(snapshot[i].P, bdEdges[i].P);
                Assert.Equal(snapshot[i].Q, bdEdges[i].Q);
            }

            // A single open non-cycle boundary edge violates covering-degree consistency (exercises deg[nb] != expected).
            var openEdge = new[] { bdEdges[0] };
            bool openOk = CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, openEdge, out CoplanarEmbeddingFailure openFail);
            Assert.False(openOk);
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, openFail);
        }

        [Fact]
        public void PlaneRef_OppositeNormalSign_ProducesIdenticalCanonicalOrientAndEdges()
        {
            // Two disjoint squares on z=0 with opposite 3D normals (+Z and -Z): reference triangles have Sign == +1 vs -1.
            DMesh3 m = MakeGrid(1, 1, 0, 0, 2, 2, flipNormal: false);
            new MeshEditor(m).AppendMesh(MakeGrid(1, 1, 4, 0, 2, 2, flipNormal: true));
            ExactMeshArrangement arr = BuildArrangement(m);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            CoplanarPlaneRef refPos = CoplanarPlaneRef.FromTriangle(arr, 0);
            CoplanarPlaneRef refNeg = CoplanarPlaneRef.FromTriangle(arr, 2);
            Assert.Equal(refPos.Axis, refNeg.Axis);
            Assert.Equal(-refPos.Sign, refNeg.Sign);

            // CanonicalOrient must agree bit-for-bit on all triangle corner triples regardless of RefTri's 3D normal sign.
            foreach (int ti in tris) {
                Index3i c = arr.Triangles[ti].Corners;
                Assert.Equal(refPos.CanonicalOrient(arr, c.a, c.b, c.c), refNeg.CanonicalOrient(arr, c.a, c.b, c.c));
                Assert.Equal(refPos.CanonicalOrient(arr, c.a, c.c, c.b), refNeg.CanonicalOrient(arr, c.a, c.c, c.b));
            }

            CoplanarEmbeddingResult embPos = ExactMeshCoplanarPlane.CertifyEmbedding(arr, refPos, tris);
            CoplanarEmbeddingResult embNeg = ExactMeshCoplanarPlane.CertifyEmbedding(arr, refNeg, tris);
            Assert.True(embPos.IsEmbedded);
            Assert.True(embNeg.IsEmbedded);
            Assert.Equal(embPos.Edges.Count, embNeg.Edges.Count);
            for (int i = 0; i < embPos.Edges.Count; ++i) {
                CoplanarEdge ep = embPos.Edges[i];
                CoplanarEdge en = embNeg.Edges[i];
                Assert.Equal(ep.P, en.P);
                Assert.Equal(ep.Q, en.Q);
                Assert.Equal(ep.AboveTri, en.AboveTri);
                Assert.Equal(ep.BelowTri, en.BelowTri);
                Assert.Equal(ep.IsFlat, en.IsFlat);
            }

            // Also verify Condition (4) overlap rejection using the Sign == -1 reference triangle.
            DMesh3 overlap = MakeGrid(1, 1, 0, 0, 4, 4, flipNormal: true);
            new MeshEditor(overlap).AppendMesh(MakeGrid(1, 1, 1, 1, 2, 2, flipNormal: false));
            ExactMeshArrangement arrOv = BuildArrangement(overlap);
            CoplanarPlaneRef refOvNeg = CoplanarPlaneRef.FromTriangle(arrOv, 0);
            Assert.Equal(-1, refOvNeg.Sign);
            CoplanarEmbeddingResult embOv = ExactMeshCoplanarPlane.CertifyEmbedding(arrOv, refOvNeg, AllTrianglesOfMesh(arrOv, 0));
            Assert.False(embOv.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, embOv.Failure);
        }

        [Fact]
        public void IsCoplanarTriangle_RejectsEachOffPlaneCornerIndividually()
        {
            // Reference triangle lies on z=0; test three triangles with ONLY V0, ONLY V1, or ONLY V2 at z=1.
            var m = new DMesh3();
            int r0 = m.AppendVertex(new Vector3d(0, 0, 0));
            int r1 = m.AppendVertex(new Vector3d(2, 0, 0));
            int r2 = m.AppendVertex(new Vector3d(0, 2, 0));
            m.AppendTriangle(r0, r1, r2);

            // Off-plane V0 only:
            int a0 = m.AppendVertex(new Vector3d(4, 0, 1));
            int a1 = m.AppendVertex(new Vector3d(6, 0, 0));
            int a2 = m.AppendVertex(new Vector3d(4, 2, 0));
            m.AppendTriangle(a0, a1, a2);

            // Off-plane V1 only:
            int b0 = m.AppendVertex(new Vector3d(8, 0, 0));
            int b1 = m.AppendVertex(new Vector3d(10, 0, 1));
            int b2 = m.AppendVertex(new Vector3d(8, 2, 0));
            m.AppendTriangle(b0, b1, b2);

            // Off-plane V2 only:
            int c0 = m.AppendVertex(new Vector3d(12, 0, 0));
            int c1 = m.AppendVertex(new Vector3d(14, 0, 0));
            int c2 = m.AppendVertex(new Vector3d(12, 2, 1));
            m.AppendTriangle(c0, c1, c2);

            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            Assert.True(planeRef.IsCoplanarTriangle(arr, 0));

            for (int offTri = 1; offTri <= 3; ++offTri) {
                Assert.False(planeRef.IsCoplanarTriangle(arr, offTri));
                CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, new[] { 0, offTri });
                Assert.False(emb.IsEmbedded);
                Assert.Equal(CoplanarEmbeddingFailure.NotCoplanar, emb.Failure);
            }
        }

        [Fact]
        public void CertifyEmbedding_DegenerateTriangle_ReturnsDegenerateFailure()
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(0, 0, 0));
            int v1 = m.AppendVertex(new Vector3d(2, 0, 0));
            int v2 = m.AppendVertex(new Vector3d(0, 2, 0));
            m.AppendTriangle(v0, v1, v2);
            // Collinear triangle on z=0:
            int d0 = m.AppendVertex(new Vector3d(4, 0, 0));
            int d1 = m.AppendVertex(new Vector3d(5, 0, 0));
            int d2 = m.AppendVertex(new Vector3d(6, 0, 0));
            m.AppendTriangle(d0, d1, d2);

            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            Assert.False(planeRef.IsCoplanarTriangle(arr, 1));
            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, new[] { 0, 1 });
            Assert.False(emb.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.DegenerateTriangle, emb.Failure);
        }

        [Fact]
        public void LocateRayAtVertex_BoundaryEndRay_HitsCmpEndBranch()
        {
            // Single CCW triangle (0,0)-(2,0)-(1,2): at boundary vertex (0,0), StartVertex=(2,0), EndVertex=(1,2).
            // Querying along the CCW-most boundary ray (0,0)->(1,2) exercises cmpEnd == 0 in LocateRayAtVertex.
            DMesh3 m = MakePlanarMesh(
                new[] { new Vector2d(0, 0), new Vector2d(2, 0), new Vector2d(1, 2) },
                new[,] { { 0, 1, 2 } });
            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, AllTrianglesOfMesh(arr, 0));
            Assert.True(emb.IsEmbedded);

            int v0 = arr.VertexPoints[0][0];
            int vStart = arr.VertexPoints[0][1];
            int vEnd = arr.VertexPoints[0][2];

            VertexRayHit hitStart = emb.LocateRayAtVertex(arr, v0, vStart);
            Assert.Equal(RayHitKind.Edge, hitStart.Kind);
            Assert.Equal(0, hitStart.TriA);
            Assert.Equal(-1, hitStart.TriB);
            Assert.Equal(vStart, hitStart.EdgeEndpoint);

            VertexRayHit hitEnd = emb.LocateRayAtVertex(arr, v0, vEnd);
            Assert.Equal(RayHitKind.Edge, hitEnd.Kind);
            Assert.Equal(-1, hitEnd.TriA);
            Assert.Equal(0, hitEnd.TriB);
            Assert.Equal(vEnd, hitEnd.EdgeEndpoint);
        }

        [Fact]
        public void DefaultDepthCap_ExactValuesAndLargeInputNoOverflow()
        {
            Assert.Equal(24, CoplanarTrapMap.DefaultDepthCap(0));
            Assert.Equal(24, CoplanarTrapMap.DefaultDepthCap(6));
            Assert.Equal(32, CoplanarTrapMap.DefaultDepthCap(7));
            Assert.Equal(32, CoplanarTrapMap.DefaultDepthCap(14));
            Assert.Equal(40, CoplanarTrapMap.DefaultDepthCap(15));
            Assert.Equal(248, CoplanarTrapMap.DefaultDepthCap(int.MaxValue - 2));
        }

        // Brute-force reference: two closed segments conflict unless they meet in exactly one shared endpoint id
        // (and are not collinear-overlapping there).
        static bool PairConflict(ExactMeshArrangement arr, in CoplanarPlaneRef planeRef, CoplanarEdge s, CoplanarEdge t)
        {
            int a = s.P, b = s.Q, c = t.P, d = t.Q;
            bool aEqC = a == c, aEqD = a == d, bEqC = b == c, bEqD = b == d;
            int shared = (aEqC || aEqD ? 1 : 0) + (bEqC || bEqD ? 1 : 0);
            if (shared >= 2) return true;
            if (shared == 1) {
                int v = (aEqC || aEqD) ? a : b;
                int u1 = (v == a) ? b : a;
                int u2 = (v == c) ? d : c;
                return planeRef.CanonicalOrient(arr, v, u1, u2) == 0
                    && (planeRef.LexCompare(arr, v, u1) < 0) == (planeRef.LexCompare(arr, v, u2) < 0);
            }
            int o1 = planeRef.CanonicalOrient(arr, a, b, c);
            int o2 = planeRef.CanonicalOrient(arr, a, b, d);
            int o3 = planeRef.CanonicalOrient(arr, c, d, a);
            int o4 = planeRef.CanonicalOrient(arr, c, d, b);
            if (((o1 > 0 && o2 < 0) || (o1 < 0 && o2 > 0)) && ((o3 > 0 && o4 < 0) || (o3 < 0 && o4 > 0)))
                return true;
            if (o1 == 0 && planeRef.LexCompare(arr, a, c) <= 0 && planeRef.LexCompare(arr, c, b) <= 0) return true;
            if (o2 == 0 && planeRef.LexCompare(arr, a, d) <= 0 && planeRef.LexCompare(arr, d, b) <= 0) return true;
            if (o3 == 0 && planeRef.LexCompare(arr, c, a) <= 0 && planeRef.LexCompare(arr, a, d) <= 0) return true;
            if (o4 == 0 && planeRef.LexCompare(arr, c, b) <= 0 && planeRef.LexCompare(arr, b, d) <= 0) return true;
            return false;
        }

        // Lattice (grid x grid) on one of five planes: 0 z=0, 1 z=0 flipped (Sign=-1), 2 x=3, 3 skew z=x+2y, 4 skew flipped.
        static ExactMeshArrangement BuildLatticeArrangement(int plane, int grid, out CoplanarPlaneRef planeRef, out int[] pts)
        {
            var m = new DMesh3();
            var vid = new int[grid, grid];
            for (int y = 0; y < grid; ++y)
                for (int x = 0; x < grid; ++x) {
                    Vector3d p;
                    switch (plane) {
                        case 2: p = new Vector3d(3, x, y); break;
                        case 3:
                        case 4: p = new Vector3d(x, y, x + 2 * y); break;
                        default: p = new Vector3d(x, y, 0); break;
                    }
                    vid[x, y] = m.AppendVertex(p);
                }
            if (plane == 1 || plane == 4)
                m.AppendTriangle(vid[0, 0], vid[0, 1], vid[1, 0]);
            else
                m.AppendTriangle(vid[0, 0], vid[1, 0], vid[0, 1]);
            ExactMeshArrangement arr = BuildArrangement(m);
            planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            pts = new int[grid * grid];
            for (int i = 0; i < pts.Length; ++i)
                pts[i] = arr.VertexPoints[0][i];
            return arr;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void BoundaryCrossingSweep_MatchesBruteForceOracle_AllGeneratorsAndPlanes(int plane)
        {
            const int grid = 7;
            ExactMeshArrangement arr = BuildLatticeArrangement(plane, grid, out CoplanarPlaneRef planeRef, out int[] pts);

            ulong state = 0x123456789ABCDEF0UL + (ulong)plane;
            int NextInt(int bound)
            {
                state += 0x9E3779B97F4A7C15UL;
                ulong z = state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return (int)((z ^ (z >> 31)) % (ulong)bound);
            }
            CoplanarEdge MakeSeg(int p, int q)
            {
                if (planeRef.LexCompare(arr, p, q) > 0) { int tmp = p; p = q; q = tmp; }
                return new CoplanarEdge(p, q, -1, -1, false);
            }
            int RandomOther(int p)
            {
                int q = pts[NextInt(pts.Length)];
                while (q == p) q = pts[NextInt(pts.Length)];
                return q;
            }
            bool Brute(List<CoplanarEdge> segs)
            {
                for (int i = 0; i < segs.Count; ++i)
                    for (int j = i + 1; j < segs.Count; ++j)
                        if (PairConflict(arr, in planeRef, segs[i], segs[j])) return true;
                return false;
            }

            int conflicts = 0, disjoint = 0;
            void Check(List<CoplanarEdge> segs)
            {
                bool expected = Brute(segs);
                // Event order must not matter: also feed the segments reversed.
                var arrSegs = segs.ToArray();
                bool actual = ExactMeshCoplanarPlane.HasSegmentConflict(arr, in planeRef, arrSegs);
                Array.Reverse(arrSegs);
                bool actualRev = ExactMeshCoplanarPlane.HasSegmentConflict(arr, in planeRef, arrSegs);
                Assert.Equal(expected, actual);
                Assert.Equal(expected, actualRev);
                if (expected) conflicts++; else disjoint++;
            }

            for (int trial = 0; trial < 400; ++trial) {
                int kind = trial & 3;
                var segs = new List<CoplanarEdge>();
                if (kind == 0) {
                    // uniformly random segments
                    int count = 2 + NextInt(14);
                    for (int i = 0; i < count; ++i) { int p = pts[NextInt(pts.Length)]; segs.Add(MakeSeg(p, RandomOther(p))); }
                } else if (kind == 1) {
                    // greedy conflict-free set (so most conflicts are sparse), plus one injected random segment
                    for (int attempt = 0; attempt < 60; ++attempt) {
                        int p = pts[NextInt(pts.Length)];
                        CoplanarEdge cand = MakeSeg(p, RandomOther(p));
                        bool ok = true;
                        foreach (CoplanarEdge e in segs)
                            if (PairConflict(arr, in planeRef, e, cand)) { ok = false; break; }
                        if (ok) segs.Add(cand);
                    }
                    if (trial % 8 != 1) {
                        int p = pts[NextInt(pts.Length)];
                        segs.Insert(NextInt(segs.Count + 1), MakeSeg(p, RandomOther(p)));
                    }
                } else if (kind == 2) {
                    // stars: many segments through/ending at one centre, plus a few random ones
                    int c = pts[NextInt(pts.Length)];
                    int rays = 2 + NextInt(8);
                    for (int i = 0; i < rays; ++i) segs.Add(MakeSeg(c, RandomOther(c)));
                    int extra = NextInt(3);
                    for (int i = 0; i < extra; ++i) { int p = pts[NextInt(pts.Length)]; segs.Add(MakeSeg(p, RandomOther(p))); }
                } else {
                    // axis-aligned segments on a few lines: collinear overlaps, touches and T-junctions
                    int count = 2 + NextInt(8);
                    for (int i = 0; i < count; ++i) {
                        int line = NextInt(3), a = NextInt(grid), b = NextInt(grid);
                        while (b == a) b = NextInt(grid);
                        bool horizontal = NextInt(2) == 0;
                        int p = horizontal ? pts[line * grid + a] : pts[a * grid + line];
                        int q = horizontal ? pts[line * grid + b] : pts[b * grid + line];
                        segs.Add(MakeSeg(p, q));
                    }
                }
                // identical-id duplicates are legal inputs (shared >= 2 conflict); keep them
                if (segs.Count >= 2) Check(segs);
            }
            Assert.True(conflicts > 60 && disjoint > 60, $"plane {plane}: conflicts={conflicts} disjoint={disjoint}");
        }

        [Fact]
        public void BoundaryCrossingSweep_StatusTreeStaysBalanced_ForSortedInsertions()
        {
            // n parallel horizontal segments (0,i)-(1,i): starts arrive in sorted status order, which degenerates an
            // unbalanced BST to height n. A working AVL stays within 1.4405*log2(n+2).
            const int n = 512;
            var m = new DMesh3();
            var left = new int[n];
            var right = new int[n];
            for (int i = 0; i < n; ++i) { left[i] = m.AppendVertex(new Vector3d(0, i, 0)); right[i] = m.AppendVertex(new Vector3d(1, i, 0)); }
            m.AppendTriangle(left[0], right[0], left[1]);
            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            var segs = new CoplanarEdge[n];
            for (int i = 0; i < n; ++i)
                segs[i] = new CoplanarEdge(arr.VertexPoints[0][2 * i], arr.VertexPoints[0][2 * i + 1], -1, -1, false);
            bool conflict = ExactMeshCoplanarPlane.HasSegmentConflict(arr, in planeRef, segs, out int maxHeight);
            Assert.False(conflict);
            Assert.InRange(maxHeight, 10, 12); // ceil(log2(513)) = 10 .. floor(AVL bound 1.4405*log2(514)) = 12
        }

        [Fact]
        public void EdgeKeyComparer_SpreadsConsecutiveEdgeKeysOverBuckets()
        {
            // Guards the comparer used by CertifyEmbedding: default long.GetHashCode() is a ^ b, which maps the keys of an
            // ordinary mesh (consecutive vertex ids) onto a handful of values. 30,000 such keys must occupy at least
            // 20,000 of 65,536 buckets (random hashing expects about 24,000; the default hash gives under 10).
            var seen = new HashSet<int>();
            int count = 0;
            for (int a = 0; a < 10000; ++a)
                for (int d = 1; d <= 3; ++d) {
                    long key = ((long)a << 32) | (uint)(a + d);
                    seen.Add(EdgeKeyComparer.Instance.GetHashCode(key) & 0xFFFF);
                    ++count;
                }
            Assert.Equal(30000, count);
            Assert.True(seen.Count >= 20000, $"only {seen.Count} distinct buckets for {count} consecutive edge keys");
        }

        [Fact]
        public void CertifyEmbedding_ConsecutiveVertexIdRow_FastWithMixingComparer()
        {
            // Blocking #1 regression: row of 12,000 consecutive-ID triangles where default long.GetHashCode()
            // collapses edge keys (a ^ b) into tiny buckets (12,000 triangles: ~4 s with the default comparer, ~0.5 s with
            // EdgeKeyComparer; the limit is >= 4x the normal time to survive slow parallel CI runs).
            int n = 12000;
            var m = new DMesh3();
            for (int i = 0; i < n; ++i) {
                double x = i * 2.0;
                int v0 = m.AppendVertex(new Vector3d(x, 0, 0));
                int v1 = m.AppendVertex(new Vector3d(x + 1.0, 0, 0));
                int v2 = m.AppendVertex(new Vector3d(x + 0.5, 1.0, 0));
                m.AppendTriangle(v0, v1, v2);
            }
            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            List<int> tris = AllTrianglesOfMesh(arr, 0);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, tris);
            sw.Stop();

            Assert.True(emb.IsEmbedded, "Consecutive row failed: " + emb.Failure);
            Assert.Equal(n, emb.BoundaryLoopCount);
            Assert.True(sw.Elapsed.TotalSeconds < 2.0, $"Row of {n} triangles took {sw.Elapsed.TotalSeconds:F2} s");
        }

        [Fact]
        public void CertifyEmbedding_SlantedParallelSliversAndLongNeedles_FastSweepCondition3()
        {
            // Blocking #2 regression: 2,000 thin slanted parallel slivers whose 2D bounding boxes ALL
            // pairwise overlap (quadratic under BoxTree2; O(b log b) under Shamos-Hoey sweep).
            int nSlivers = 2000;
            var mSlivers = new DMesh3();
            for (int i = 0; i < nSlivers; ++i) {
                double yOff = i * 2.0;
                int v0 = mSlivers.AppendVertex(new Vector3d(0, yOff, 0));
                int v1 = mSlivers.AppendVertex(new Vector3d(100000.0, yOff + 100000.0, 0));
                int v2 = mSlivers.AppendVertex(new Vector3d(100000.0, yOff + 100000.5, 0));
                mSlivers.AppendTriangle(v0, v1, v2);
            }
            ExactMeshArrangement arrS = BuildArrangement(mSlivers);
            CoplanarPlaneRef refS = CoplanarPlaneRef.FromTriangle(arrS, 0);

            var swS = System.Diagnostics.Stopwatch.StartNew();
            CoplanarEmbeddingResult embS = ExactMeshCoplanarPlane.CertifyEmbedding(arrS, refS, AllTrianglesOfMesh(arrS, 0));
            swS.Stop();

            Assert.True(embS.IsEmbedded, "Slanted slivers failed: " + embS.Failure);
            Assert.Equal(nSlivers, embS.BoundaryLoopCount);
            Assert.True(swS.Elapsed.TotalSeconds < 3.0, $"{nSlivers} slanted slivers took {swS.Elapsed.TotalSeconds:F2} s");

            // Adding one diagonal triangle crossing the middle slivers must be rejected by Condition 3.
            int c0 = mSlivers.AppendVertex(new Vector3d(50000.0, 50000.0, 0));
            int c1 = mSlivers.AppendVertex(new Vector3d(51000.0, 50000.0, 0));
            int c2 = mSlivers.AppendVertex(new Vector3d(50000.0, 52000.0, 0));
            mSlivers.AppendTriangle(c0, c1, c2);
            ExactMeshArrangement arrCross = BuildArrangement(mSlivers);
            CoplanarEmbeddingResult embCross = ExactMeshCoplanarPlane.CertifyEmbedding(
                arrCross, CoplanarPlaneRef.FromTriangle(arrCross, 0), AllTrianglesOfMesh(arrCross, 0));
            Assert.False(embCross.IsEmbedded);
            Assert.Equal(CoplanarEmbeddingFailure.BoundaryEdgeIntersection, embCross.Failure);

            // Also 2,000 long needles meeting in a single fan (all boxes overlap near the apex).
            int nNeedles = 2000;
            var mNeedles = new DMesh3();
            int apex = mNeedles.AppendVertex(new Vector3d(0, 0, 0));
            for (int i = 0; i < nNeedles; ++i) {
                int v1 = mNeedles.AppendVertex(new Vector3d(100000.0, 2 * i, 0));
                int v2 = mNeedles.AppendVertex(new Vector3d(100000.0, 2 * i + 1, 0));
                mNeedles.AppendTriangle(apex, v1, v2);
            }
            ExactMeshArrangement arrN = BuildArrangement(mNeedles);
            CoplanarPlaneRef refN = CoplanarPlaneRef.FromTriangle(arrN, 0);

            var swN = System.Diagnostics.Stopwatch.StartNew();
            CoplanarEmbeddingResult embN = ExactMeshCoplanarPlane.CertifyEmbedding(arrN, refN, AllTrianglesOfMesh(arrN, 0));
            swN.Stop();

            Assert.True(embN.IsEmbedded, "Long needles failed: " + embN.Failure);
            Assert.Equal(1, embN.BoundaryLoopCount);
            Assert.Equal(nNeedles, embN.VertexDegree(arrN.VertexPoints[0][0]));
            Assert.True(swN.Elapsed.TotalSeconds < 3.0, $"{nNeedles} long needles took {swN.Elapsed.TotalSeconds:F2} s");
        }
    }
}
