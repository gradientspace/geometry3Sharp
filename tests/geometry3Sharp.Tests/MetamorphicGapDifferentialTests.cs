using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;
using H = geometry3Sharp.Tests.MetamorphicGapHelpers;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Metamorphic and differential gap suite (Brief A, R4, R7, R8 QualityMesh2) plus mutation self-tests
    /// verifying that every relation checker rejects broken results:
    ///   - R4: WindingNumberOctree vs MeshWindingNumberGrid (FullGrid &amp; NarrowBand) vs exact WindingNumber / IsInside
    ///         on random, near-surface and on-surface points (non-convex, hollow, rotated, far offset 5712043.5, slivers).
    ///   - R7: PolyhedralGeodesicDistance vs MeshGeodesicDistance (heat) &amp; VectorHeatMethod (log-map norm),
    ///         plus exact >= 3D Euclidean chord distance.
    ///   - R8 (QualityMesh2): triangulated area and boundary perimeter match input polygon with holes and UTM offset.
    /// </summary>
    public class MetamorphicGapDifferentialTests
    {
        readonly ITestOutputHelper output;
        public MetamorphicGapDifferentialTests(ITestOutputHelper output) { this.output = output; }

        // ------------------------------------------------------------------ R4: Winding differential

        static DMesh3 WindingShape(string name)
        {
            switch (name) {
                case "L-shape": return H.LShape(1.0, 1.0, 0.6);
                case "hollow-box": return H.HollowBox(1.0, 0.5);
                case "torus": return CurvedSolids.Torus(0.75, 0.25, Vector3d.Zero, 14, 10);
                case "box-cyl": return QuadBooleanScenarioShapes.Shape("box-cyl");
                case "sliver-box": return BooleanOracle.SliverSplit(QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2), 2, 20, 5);
                case "far-hollow": return H.Shifted(H.HollowBox(1.0, 0.5), H.FarOffset);
                case "far-rot-L": return H.Shifted(H.Rotated(H.LShape(1.0, 1.0, 0.6), new Vector3d(1, 2, 3), 23, Vector3d.Zero), H.FarOffset);
                case "thin-plate": return QuadBooleanScenarioShapes.Box(Vector3d.Zero, new Vector3d(1, 1, 0.004), 2);
                default: throw new ArgumentException(name);
            }
        }

        [Theory]
        [InlineData("L-shape")]
        [InlineData("hollow-box")]
        [InlineData("torus")]
        [InlineData("box-cyl")]
        [InlineData("sliver-box")]
        [InlineData("far-hollow")]
        [InlineData("far-rot-L")]
        [InlineData("thin-plate")]
        public void R4_WindingDifferential_OctreeGridAndExact_AgreeOnRandomNearAndOnSurface(string name)
        {
            DMesh3 mesh = WindingShape(name);
            var tree = new DMeshAABBTree3(mesh, true);
            AxisAlignedBox3d bb = H.TriBounds(mesh);
            double diag = bb.DiagonalLength;
            double maxCoord = Math.Max(bb.Min.Abs.MaxAbs, bb.Max.Abs.MaxAbs);
            double cell = diag / 14.0;

            var full = new MeshWindingNumberGrid(mesh, tree, cell) { ComputeMode = MeshWindingNumberGrid.ComputeModes.FullGrid };
            var narrow = new MeshWindingNumberGrid(mesh, tree, cell) { ComputeMode = MeshWindingNumberGrid.ComputeModes.NarrowBand };
            full.Compute();
            narrow.Compute();
            Assert.Equal("", H.CheckWindingGridVsExact(full, narrow, tree, name));

            foreach (bool useExact in new[] { true, false }) {
                var oct = new WindingNumberOctree(mesh, tree) { MaxDepth = 5, UseExactWinding = useExact, PropagateValues = true };
                oct.Build();
                Assert.Equal("", H.CheckWindingOctreeVsExact(oct, tree, diag, useExact, $"{name}/oct(exact={useExact})"));
            }

            // Random interior/exterior + explicit interior probe for thin-plate
            var rng = new Random(name.Length * 911 + 17);
            int checkedRandom = 0;
            for (int i = 0; i < 120; ++i) {
                Vector3d p = new Vector3d(
                    bb.Min.x - 0.15 * bb.Width + rng.NextDouble() * 1.3 * bb.Width,
                    bb.Min.y - 0.15 * bb.Height + rng.NextDouble() * 1.3 * bb.Height,
                    bb.Min.z - 0.15 * bb.Depth + rng.NextDouble() * 1.3 * bb.Depth);
                double we = tree.WindingNumber(p);
                bool ins = tree.IsInside(p);
                if (Math.Abs(we - 0.5) > 0.1) {
                    checkedRandom++;
                    Assert.Equal(we > 0.5, ins);
                }
            }
            Assert.True(checkedRandom >= 60, $"{name}: too few random probes ({checkedRandom})");
            if (name == "thin-plate") {
                Assert.True(tree.WindingNumber(bb.Center) > 0.5, "thin-plate center must have winding > 0.5");
                Assert.True(tree.IsInside(bb.Center), "thin-plate center must be IsInside");
            }

            int[] tris = mesh.TriangleIndices().ToArray();
            int step = Math.Max(1, tris.Length / 25);
            double minClear = 1e-12 * Math.Max(diag, maxCoord);
            int checkedNear = 0;
            foreach (double epsRel in new[] { 1e-3, 1e-6, 1e-10 }) {
                double eps = Math.Max(epsRel * diag, 20.0 * minClear);
                for (int ti = 0; ti < tris.Length; ti += step) {
                    int tid = tris[ti];
                    Vector3d c = mesh.GetTriCentroid(tid);
                    Vector3d nrm = mesh.GetTriNormal(tid);
                    if (nrm.LengthSquared < 0.5) continue;
                    foreach (double sgn in new[] { -1.0, 1.0 }) {
                        Vector3d p = c + sgn * eps * nrm;
                        tree.FindNearestTriangle(p, out double dsq);
                        if (Math.Sqrt(dsq) <= minClear) continue;
                        double we = tree.WindingNumber(p);
                        if (Math.Abs(we - 0.5) > 0.1) {
                            checkedNear++;
                            Assert.Equal(we > 0.5, tree.IsInside(p));
                        }
                    }
                }
            }
            Assert.True(checkedNear >= 20, $"{name}: too few near-surface probes evaluated ({checkedNear})");

            // On-surface points (vertices, edge midpoints, centroids): finite, no exception
            for (int ti = 0; ti < tris.Length; ti += step) {
                Index3i tv = mesh.GetTriangle(tris[ti]);
                Vector3d a = mesh.GetVertex(tv.a), b = mesh.GetVertex(tv.b), c = mesh.GetVertex(tv.c);
                foreach (Vector3d p in new[] { a, 0.5 * (a + b), (a + b + c) / 3.0 }) {
                    Assert.True(H.IsFiniteDouble(tree.WindingNumber(p)));
                    Assert.True(H.IsFiniteDouble(tree.FastWindingNumber(p)));
                    _ = tree.IsInside(p);
                }
            }
        }

        // ------------------------------------------------------------------ R7: Geodesic differential

        static DMesh3 GeodesicShape(string name)
        {
            switch (name) {
                case "sphere": return CurvedSolids.Sphere(1.0, Vector3d.Zero, 8);
                case "torus": return CurvedSolids.Torus(0.9, 0.35, Vector3d.Zero, 20, 12);
                case "cylinder": return QuadBooleanScenarioShapes.Cylinder(Vector3d.Zero, new Vector3d(0, 0, 1.5), 0.5, 20, 5);
                case "box-cyl": return QuadBooleanScenarioShapes.Shape("box-cyl");
                case "profile": return ProfileInput.Build(10, 1);
                case "far-torus": return H.Shifted(CurvedSolids.Torus(0.9, 0.35, Vector3d.Zero, 20, 12), H.FarOffset);
                case "sliver-box": return BooleanOracle.SliverSplit(QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2), 2, 20, 3);
                default: throw new ArgumentException(name);
            }
        }

        [Theory]
        [InlineData("sphere")]
        [InlineData("torus")]
        [InlineData("cylinder")]
        [InlineData("box-cyl")]
        [InlineData("profile")]
        [InlineData("far-torus")]
        [InlineData("sliver-box")]
        public void R7_GeodesicDifferential_PolyhedralVsHeatAndVectorHeat_AndAboveChord(string name)
        {
            DMesh3 mesh = GeodesicShape(name);
            int src = mesh.VertexIndices().First();
            var poly = new PolyhedralGeodesicDistance(mesh);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, poly.Compute(new[] { src }));

            // Exact vs MeshGeodesicDistance (heat with IntrinsicDelaunay & IntrinsicRefine)
            var heat = new MeshGeodesicDistance(mesh) { IntrinsicDelaunay = true, IntrinsicRefine = true };
            Assert.True(heat.Compute(new[] { src }), name + ": heat failed");
            Assert.Equal("", H.CheckGeodesicDifferential(mesh, src, poly.Distance, heat.Distance, 0.10, name + " heat"));

            // Exact vs VectorHeatMethod.ComputeLogMap radial distance
            var vhm = new VectorHeatMethod(mesh) { IntrinsicDelaunay = true, IntrinsicRefine = true };
            Vector2d[] log = vhm.ComputeLogMap(src);
            double[] logLen = new double[mesh.MaxVertexID];
            foreach (int v in mesh.VertexIndices()) logLen[v] = log[v].Length;
            Assert.Equal("", H.CheckGeodesicDifferential(mesh, src, poly.Distance, logLen, 0.10, name + " VHM"));
        }

        // ------------------------------------------------------------------ R8 (part 1): QualityMesh2 area & boundary

        static double RingSignedArea(List<Vector2d> pts)
        {
            double s = 0;
            for (int i = 0; i < pts.Count; ++i) {
                Vector2d a = pts[i], b = pts[(i + 1) % pts.Count];
                s += a.x * b.y - a.y * b.x;
            }
            return 0.5 * s;
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(1, false)]
        [InlineData(2, true)]
        [InlineData(3, true)]
        public void R8_QualityMesh2_AreaAndBoundaryMatchInputPolygon(int seed, bool farOrigin)
        {
            var rng = new Random(8000 + seed);
            int nOuter = 6 + (seed % 5) * 2;
            double rot = rng.NextDouble() * 2 * Math.PI;
            var outer = new List<Vector2d>();
            for (int i = 0; i < nOuter; ++i) {
                double a = rot + 2 * Math.PI * i / nOuter;
                double r = (i % 2 == 0) ? 2.0 : (0.9 + 0.6 * rng.NextDouble());
                outer.Add(new Vector2d(r * PortableMath.Cos(a), r * PortableMath.Sin(a)));
            }
            var hole1 = Enumerable.Range(0, 5).Select(i => {
                double a = -2 * Math.PI * i / 5;
                return new Vector2d(-0.35 + 0.22 * PortableMath.Cos(a), 0.22 * PortableMath.Sin(a));
            }).ToList();
            var hole2 = Enumerable.Range(0, 4).Select(i => {
                double a = -2 * Math.PI * i / 4;
                return new Vector2d(0.35 + 0.2 * PortableMath.Cos(a), 0.2 * PortableMath.Sin(a));
            }).ToList();

            double expectedArea = Math.Abs(RingSignedArea(outer)) - Math.Abs(RingSignedArea(hole1)) - Math.Abs(RingSignedArea(hole2));
            double expectedPerim = 0;
            foreach (var ring in new[] { outer, hole1, hole2 })
                for (int i = 0; i < ring.Count; ++i)
                    expectedPerim += ring[i].Distance(ring[(i + 1) % ring.Count]);

            Vector2d o = farOrigin ? H.FarOffset2d : Vector2d.Zero;
            var input = new ConstrainedMesh2Input();
            int oStart = input.Points.Count;
            input.Points.AddRange(outer.Select(p => p + o));
            input.Rings.Add(new Mesh2Ring(Enumerable.Range(oStart, outer.Count).ToArray(), false));
            int h1Start = input.Points.Count;
            input.Points.AddRange(hole1.Select(p => p + o));
            input.Rings.Add(new Mesh2Ring(Enumerable.Range(h1Start, hole1.Count).ToArray(), true));
            int h2Start = input.Points.Count;
            input.Points.AddRange(hole2.Select(p => p + o));
            input.Rings.Add(new Mesh2Ring(Enumerable.Range(h2Start, hole2.Count).ToArray(), true));

            ConstrainedTriangulation2Result res = new QualityMesh2 { MinAngle = 25, Conforming = (seed % 2 == 0) }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            double oMax = Math.Max(Math.Abs(o.x), Math.Abs(o.y));
            double areaTol = 1e-8 * expectedArea + 64 * Math.Max(1.0, oMax) * MathUtil.Epsilon * expectedPerim;
            double perimTol = 1e-8 * expectedPerim + 64 * Math.Max(1.0, oMax) * MathUtil.Epsilon * (outer.Count + hole1.Count + hole2.Count);
            Assert.Equal("", H.CheckQualityMesh2AreaBoundary(res.Mesh, expectedArea, expectedPerim, areaTol, perimTol, $"seed {seed}", expectedHoles: 2));
        }

        // ------------------------------------------------------------------ Harness mutation self-tests (Brief A §3)

        [Fact]
        public void MutationCheck_BrokenRelations_AreRejectedByEveryChecker()
        {
            DMesh3 box = QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2);

            // 1. CheckSameSolid: shifted (both checkSurface true/false), reversed, empty-vs-nonempty, and NaN posTol must fail
            Assert.Equal("", H.CheckSameSolid(box, new DMesh3(box), 1e-5, 1, "ok"));
            Assert.NotEqual("", H.CheckSameSolid(box, H.Shifted(box, new Vector3d(0.2, 0, 0)), 1e-5, 1, "shifted surf", checkSurface: true));
            Assert.NotEqual("", H.CheckSameSolid(box, H.Shifted(box, new Vector3d(0.2, 0, 0)), 1e-5, 1, "shifted winding", checkSurface: false));
            DMesh3 rev = new DMesh3(box); rev.ReverseOrientation();
            Assert.NotEqual("", H.CheckSameSolid(box, rev, 1e-5, 1, "reversed"));
            Assert.NotEqual("", H.CheckSameSolid(box, new DMesh3(), 10.0, 1, "empty vs box"));
            Assert.NotEqual("", H.CheckSameSolid(box, new DMesh3(box), double.NaN, 1, "NaN tol"));

            // 2. CheckSolidMesh: open mesh, NaN vertex, and self-intersecting boxes must fail
            DMesh3 open = new DMesh3(box); open.RemoveTriangle(open.TriangleIndices().First(), true, false);
            Assert.NotEqual("", H.CheckSolidMesh(open));
            DMesh3 nanMesh = new DMesh3(box); nanMesh.SetVertex(nanMesh.VertexIndices().First(), new Vector3d(double.NaN, 0, 0));
            Assert.NotEqual("", H.CheckSolidMesh(nanMesh));
            DMesh3 xing = H.Combined(box, H.Shifted(box, new Vector3d(0.5, 0.5, 0.5)));
            Assert.NotEqual("", H.CheckSolidMesh(xing, allowEmpty: false, allowContacts: false));
            Assert.NotEqual("", H.CheckSolidMesh(xing, allowEmpty: false, allowContacts: true));

            // 3. CheckContained: inner vertex poked outside outer and NaN slack must fail
            DMesh3 big = QuadBooleanScenarioShapes.Box(new Vector3d(-0.2, -0.2, -0.2), new Vector3d(1.2, 1.2, 1.2), 2);
            Assert.Equal("", H.CheckContained(box, big, 1e-4, "ok"));
            DMesh3 poked = new DMesh3(box); poked.SetVertex(poked.VertexIndices().First(), new Vector3d(1.5, 0.5, 0.5));
            Assert.NotEqual("", H.CheckContained(poked, big, 1e-4, "poked"));
            Assert.NotEqual("", H.CheckContained(box, big, double.NaN, "NaN slack"));

            // 4. CheckClosing: every clause (A not in closing, closing not in dilated, closing too far from A, volume drop) must fail
            DMesh3 shrunk = QuadBooleanScenarioShapes.Box(new Vector3d(0.1, 0.1, 0.1), new Vector3d(0.9, 0.9, 0.9), 2);
            Assert.NotEqual("", H.CheckClosing(box, big, shrunk, 0.2, 1e-3, "shrunk closing"));
            DMesh3 tooBig = QuadBooleanScenarioShapes.Box(new Vector3d(-0.5, -0.5, -0.5), new Vector3d(1.5, 1.5, 1.5), 2);
            Assert.NotEqual("", H.CheckClosing(box, big, tooBig, 0.2, 1e-3, "closing outside dilated"));
            DMesh3 huge = QuadBooleanScenarioShapes.Box(new Vector3d(-0.8, -0.8, -0.8), new Vector3d(1.8, 1.8, 1.8), 2);
            Assert.NotEqual("", H.CheckClosing(box, huge, tooBig, 0.2, 1e-3, "closing too far from A"));
            DMesh3 invertedBig = new DMesh3(big); invertedBig.ReverseOrientation();
            Assert.NotEqual("", H.CheckClosing(box, huge, invertedBig, 0.5, 1e-3, "inverted closing"));

            // 5. CheckWindingGridVsExact: flipping a single grid node value must fail
            var tree = new DMeshAABBTree3(box, true);
            var full = new MeshWindingNumberGrid(box, tree, 0.25) { ComputeMode = MeshWindingNumberGrid.ComputeModes.FullGrid };
            var narrow = new MeshWindingNumberGrid(box, tree, 0.25) { ComputeMode = MeshWindingNumberGrid.ComputeModes.NarrowBand };
            full.Compute(); narrow.Compute();
            Assert.Equal("", H.CheckWindingGridVsExact(full, narrow, tree, "ok"));
            narrow.Grid[0, 0, 0] = 1.0f; // outside corner tampered to inside
            Assert.NotEqual("", H.CheckWindingGridVsExact(full, narrow, tree, "tampered node"));

            // 6. CheckWindingOctreeVsExact: wrong reference mesh and empty SurfaceCells must fail
            var oct = new WindingNumberOctree(box, tree) { MaxDepth = 4, UseExactWinding = false, PropagateValues = true };
            oct.Build();
            double boxDiag = H.TriBounds(box).DiagonalLength;
            Assert.Equal("", H.CheckWindingOctreeVsExact(oct, tree, boxDiag, false, "ok octree"));
            var shiftedTree = new DMeshAABBTree3(H.Shifted(box, new Vector3d(0.4, 0, 0)), true);
            Assert.NotEqual("", H.CheckWindingOctreeVsExact(oct, shiftedTree, boxDiag, false, "wrong tree"));
            oct.SurfaceCells.Clear();
            Assert.NotEqual("", H.CheckWindingOctreeVsExact(oct, tree, boxDiag, false, "empty SurfaceCells"));

            // 7. CheckWrapOfWrap: swapped args, over-band wrap2, and unclean wrap1 must fail
            var w1 = new MeshAlphaWrap(new DMesh3(box)) { Alpha = 0.2, Offset = 0.05 };
            Assert.True(w1.Compute());
            var w2 = new MeshAlphaWrap(new DMesh3(w1.Result)) { Alpha = 0.2, Offset = 0.05 };
            Assert.True(w2.Compute());
            Assert.Equal("", H.CheckWrapOfWrap(box, w1.Result, w2.Result, w1.UsedOffset + w1.UsedAlpha, w2.UsedOffset + w2.UsedAlpha, "ok"));
            Assert.NotEqual("", H.CheckWrapOfWrap(box, w2.Result, w1.Result, w1.UsedOffset + w1.UsedAlpha, w2.UsedOffset + w2.UsedAlpha, "swapped"));
            Assert.NotEqual("", H.CheckWrapOfWrap(box, w1.Result, w2.Result, 1e-4, 1e-4, "over band"));
            Assert.NotEqual("", H.CheckWrapOfWrap(box, open, w2.Result, w1.UsedOffset + w1.UsedAlpha, w2.UsedOffset + w2.UsedAlpha, "unclean wrap1"));

            // 8. CheckRemeshBounds: genus mismatch, over-band shift, and self-intersecting mesh must fail
            DMesh3 sphere = CurvedSolids.Sphere(1.0, Vector3d.Zero, 5);
            DMesh3 torus = CurvedSolids.Torus(0.8, 0.3, Vector3d.Zero, 10, 8);
            Assert.NotEqual("", H.CheckRemeshBounds(sphere, torus, 1.0, 1e-6, "wrong genus"));
            Assert.NotEqual("", H.CheckRemeshBounds(box, H.Shifted(box, new Vector3d(0.1, 0, 0)), 0.01, 1e-6, "over band"));
            Assert.NotEqual("", H.CheckRemeshBounds(box, xing, 2.0, 1e-6, "self-intersecting"));

            // 9. CheckGeodesicDifferential: non-zero source, below 3D chord, and huge approx error must fail
            int src = box.VertexIndices().First();
            var poly = new PolyhedralGeodesicDistance(box);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, poly.Compute(new[] { src }));
            double[] badSrc = (double[])poly.Distance.Clone();
            badSrc[src] = 0.1;
            Assert.NotEqual("", H.CheckGeodesicDifferential(box, src, badSrc, null, 0.1, "nonzero source"));
            double[] belowChord = (double[])poly.Distance.Clone();
            int other = box.VertexIndices().First(v => v != src);
            belowChord[other] *= 0.5;
            Assert.NotEqual("", H.CheckGeodesicDifferential(box, src, belowChord, null, 0.1, "below chord"));
            double[] badApprox = poly.Distance.Select(d => d + 10.0).ToArray();
            Assert.NotEqual("", H.CheckGeodesicDifferential(box, src, poly.Distance, badApprox, 0.1, "bad approx"));

            // 10. CheckQualityMesh2AreaBoundary: wrong area/perim, inverted triangle, NaN vertex, and duplicate edge must fail
            var m2In = new ConstrainedMesh2Input();
            m2In.Points.AddRange(new[] { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1) });
            m2In.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false));
            var m2 = new QualityMesh2 { MinAngle = 20 }.Compute(m2In);
            Assert.Equal(Triangulation2Status.Success, m2.Status);
            Assert.Equal("", H.CheckQualityMesh2AreaBoundary(m2.Mesh, 1.0, 4.0, 1e-8, 1e-8, "ok", expectedHoles: 0));
            Assert.NotEqual("", H.CheckQualityMesh2AreaBoundary(m2.Mesh, 1.05, 4.0, 1e-8, 1e-8, "wrong area", expectedHoles: 0));
            Assert.NotEqual("", H.CheckQualityMesh2AreaBoundary(m2.Mesh, 1.0, 4.2, 1e-8, 1e-8, "wrong perim", expectedHoles: 0));
            Assert.NotEqual("", H.CheckQualityMesh2AreaBoundary(m2.Mesh, 1.0, 4.0, 1e-8, 1e-8, "wrong euler", expectedHoles: 1));
            Vector2d[] verts = m2.Mesh.Vertices.ToArray();
            Index3i[] tris = m2.Mesh.Triangles.ToArray();
            Assert.NotEqual("", H.CheckQualityMesh2AreaBoundary(verts, new[] { new Index3i(0, 2, 1) }, 0.5, 3.0, 1.0, 5.0, "inverted tri"));
            Assert.NotEqual("", H.CheckQualityMesh2AreaBoundary(verts, new[] { tris[0], tris[0] }, 1.0, 4.0, 2.0, 5.0, "duplicate edge"));
            var nanVerts = (Vector2d[])verts.Clone();
            nanVerts[0] = new Vector2d(double.NaN, 0);
            Assert.NotEqual("", H.CheckQualityMesh2AreaBoundary(nanVerts, tris, 1.0, 4.0, 2.0, 5.0, "NaN vertex"));
        }

        [Fact]
        public void MetamorphicNightlySeeds_RotatesDailyAndRespectsOverride()
        {
            var d0 = new DateTime(2026, 12, 2, 1, 0, 0, DateTimeKind.Utc);
            var d0Late = new DateTime(2026, 12, 2, 23, 59, 0, DateTimeKind.Utc);
            var d1 = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
            Assert.Equal(H.ResolveNightlyBase(d0), H.ResolveNightlyBase(d0Late));
            Assert.NotEqual(H.ResolveNightlyBase(d0), H.ResolveNightlyBase(d1));
            Assert.Equal(424242, H.ResolveNightlyBase(d0, "424242", "999999"));
            Assert.Equal(999999, H.ResolveNightlyBase(d0, null, "999999"));
            Assert.Throws<FormatException>(() => H.ResolveNightlyBase(d0, "bad"));
            Assert.Throws<ArgumentOutOfRangeException>(() => H.ResolveNightlyBase(d0, "-5"));
        }

        // ------------------------------------------------------------------ Nightly rotating-seed sweep

        /// <summary>
        /// Nightly (Category=Nightly: multi-seed differential sweep of R4 winding classifiers, R7 geodesics, and
        /// R8 QualityMesh2 across random seeded meshes/polygons and UTM offsets; runs up to 2 minutes, exceeding
        /// the 5 s PR-tier limit and well within the 90-minute nightly job budget).
        /// Seeds rotate daily via MetamorphicGapHelpers.ResolveNightlyBase (override with G3_METAMORPHIC_NIGHTLY_BASE).
        /// </summary>
        [Fact, Trait("Category", "Nightly")]
        public void Nightly_R4R7R8_WindingGeodesicMesh2_SeedsOfTheDay()
        {
            int baseSeed = H.ResolveNightlyBase(
                DateTime.UtcNow,
                Environment.GetEnvironmentVariable(H.NightlyOverrideVariable),
                Environment.GetEnvironmentVariable(NightlySeeds.OverrideVariable));
            string header = $"R4/R7/R8 nightly base seed {baseSeed} (repeat with {H.NightlyOverrideVariable}={baseSeed})";
            output.WriteLine(header);

            var failures = new List<string>();
            var wall = Stopwatch.StartNew();
            int ran = 0;

            for (int i = 0; i < 30 && wall.Elapsed.TotalMinutes < 2.0; ++i, ++ran) {
                int seed = baseSeed + 200 + i;
                DMesh3 mesh = H.SeededSolid(seed, allowSlivers: i % 4 == 0);
                if (i % 3 == 2) mesh = H.Shifted(mesh, H.FarOffset);
                double diag = H.TriBounds(mesh).DiagonalLength;

                // R4: Grid Full vs Narrow vs Exact + Octree Exact vs Exact
                var sw = Stopwatch.StartNew();
                var tree = new DMeshAABBTree3(mesh, true);
                var full = new MeshWindingNumberGrid(mesh, tree, diag / 14.0) { ComputeMode = MeshWindingNumberGrid.ComputeModes.FullGrid };
                var narrow = new MeshWindingNumberGrid(mesh, tree, diag / 14.0) { ComputeMode = MeshWindingNumberGrid.ComputeModes.NarrowBand };
                full.Compute(); narrow.Compute();
                if (sw.Elapsed.TotalSeconds > H.SingleOpLimitSeconds) failures.Add($"seed {seed}: Grid took {sw.Elapsed.TotalSeconds:F2}s");
                string gErr = H.CheckWindingGridVsExact(full, narrow, tree, $"seed {seed} grid");
                if (gErr != "") failures.Add(gErr);

                var oct = new WindingNumberOctree(mesh, tree) { MaxDepth = 5, UseExactWinding = true, PropagateValues = true };
                oct.Build();
                string oErr = H.CheckWindingOctreeVsExact(oct, tree, diag, true, $"seed {seed} octree");
                if (oErr != "") failures.Add(oErr);

                // R7: Geodesics (only on single-component manifold solids)
                var comps = new MeshConnectedComponents(mesh);
                comps.FindConnectedT();
                if (comps.Count == 1 && mesh.VertexCount <= 1200) {
                    int src = mesh.VertexIndices().First();
                    sw.Restart();
                    var poly = new PolyhedralGeodesicDistance(mesh);
                    var st = poly.Compute(new[] { src });
                    if (sw.Elapsed.TotalSeconds > H.SingleOpLimitSeconds) failures.Add($"seed {seed}: Polyhedral took {sw.Elapsed.TotalSeconds:F2}s");
                    if (st != PolyhedralGeodesicStatus.Ok) {
                        failures.Add($"seed {seed}: PolyhedralGeodesicDistance failed with {st}");
                    } else {
                        var heat = new MeshGeodesicDistance(mesh) { IntrinsicDelaunay = true, IntrinsicRefine = true };
                        if (!heat.Compute(new[] { src })) {
                            failures.Add($"seed {seed}: MeshGeodesicDistance failed");
                        } else {
                            string ge = H.CheckGeodesicDifferential(mesh, src, poly.Distance, heat.Distance, 0.15, $"seed {seed} heat");
                            if (ge != "") failures.Add(ge);
                        }
                    }
                }

                // R8: QualityMesh2 with rotating star & hole
                var rng = new Random(seed * 1237 + 5);
                int n = 6 + rng.Next(6) * 2;
                double phase = rng.NextDouble() * 2 * Math.PI;
                var outer = Enumerable.Range(0, n).Select(k => {
                    double a = phase + 2 * Math.PI * k / n;
                    double r = (k % 2 == 0) ? 2.0 : (0.9 + 0.5 * rng.NextDouble());
                    return new Vector2d(r * PortableMath.Cos(a), r * PortableMath.Sin(a));
                }).ToList();
                var hole = Enumerable.Range(0, 4).Select(k => {
                    double a = -2 * Math.PI * k / 4;
                    return new Vector2d(0.35 * PortableMath.Cos(a), 0.35 * PortableMath.Sin(a));
                }).ToList();
                Vector2d o2 = (i % 2 == 0) ? Vector2d.Zero : H.FarOffset2d;
                var m2In = new ConstrainedMesh2Input();
                m2In.Points.AddRange(outer.Select(p => p + o2));
                m2In.Rings.Add(new Mesh2Ring(Enumerable.Range(0, outer.Count).ToArray(), false));
                m2In.Points.AddRange(hole.Select(p => p + o2));
                m2In.Rings.Add(new Mesh2Ring(Enumerable.Range(outer.Count, hole.Count).ToArray(), true));
                var m2 = new QualityMesh2 { MinAngle = 22, Conforming = (i % 2 == 0) }.Compute(m2In);
                if (m2.Status != Triangulation2Status.Success) {
                    failures.Add($"seed {seed}: QualityMesh2 status={m2.Status}");
                } else {
                    double expA = Math.Abs(RingSignedArea(outer)) - Math.Abs(RingSignedArea(hole));
                    double expP = Enumerable.Range(0, outer.Count).Sum(k => outer[k].Distance(outer[(k + 1) % outer.Count]))
                                + Enumerable.Range(0, hole.Count).Sum(k => hole[k].Distance(hole[(k + 1) % hole.Count]));
                    double oMax = Math.Max(Math.Abs(o2.x), Math.Abs(o2.y));
                    double aTol = 1e-8 * expA + 64 * Math.Max(1.0, oMax) * MathUtil.Epsilon * expP;
                    double pTol = 1e-8 * expP + 64 * Math.Max(1.0, oMax) * MathUtil.Epsilon * (outer.Count + hole.Count);
                    string qErr = H.CheckQualityMesh2AreaBoundary(m2.Mesh, expA, expP, aTol, pTol, $"seed {seed} qm2", expectedHoles: 1);
                    if (qErr != "") failures.Add(qErr);
                }
            }

            output.WriteLine($"Ran {ran} R4/R7/R8 seeds in {wall.Elapsed}");
            Assert.True(failures.Count == 0, header + ":\n" + string.Join("\n", failures.Take(10)));
            Assert.True(ran >= 10, header + ": too few seeds ran (" + ran + ")");
        }
    }
}
