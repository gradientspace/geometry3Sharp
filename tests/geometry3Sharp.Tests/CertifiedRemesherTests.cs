using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using R = geometry3Sharp.Tests.RestrictedDelaunayRefinementTests;

namespace geometry3Sharp.Tests
{
    /// <summary> the public wrapper of the restricted Delaunay refinement (CertifiedRemesher) </summary>
    public class CertifiedRemesherTests
    {
        static CertifiedRemesher Run(DMesh3 input, double rmaxOverDiag)
        {
            var r = new CertifiedRemesher { MaxBallRadius = rmaxOverDiag * input.CachedBounds.Diagonal.Length };
            r.Compute(input);
            return r;
        }

        static void SameBits(DMesh3 a, DMesh3 b)
        {
            var (av, at) = R.Bits(a);
            var (bv, bt) = R.Bits(b);
            Assert.Equal(av, bv);
            Assert.Equal(at, bt);
        }

        static void AssertCertified(DMesh3 input, CertifiedRemesher r)
        {
            Assert.Equal(CertifiedRemesher.ResultStatus.Certified, r.Status);
            Assert.Equal(0, r.Violations.Total);
            DMesh3 D = r.Result;
            Assert.NotNull(D);
            Assert.True(D.TriangleCount > 0);
            Assert.True(D.IsClosed());
            Assert.True(D.CheckValidity(false, FailMode.ReturnOnly));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(D));
            Assert.True(D.VertexIndices().All(v => D.GetVertex(v).IsFinite));
            Assert.Equal(R.Genus(input), R.Genus(D));
            var hd = new MeshHausdorffDistance(input, D) { Tolerance = 0.01 * r.MaxBallRadius };
            hd.Compute();
            Assert.True(hd.UpperBound <= r.MaxBallRadius, $"Hausdorff {hd.UpperBound} > {r.MaxBallRadius}");
            Assert.True(R.MinAngleDeg(D) >= 30 - 1e-9, $"min angle {R.MinAngleDeg(D)}");
        }

        // Guide claim: remeshing-and-deformation#certified
        [Theory]
        [InlineData("sphere")]
        [InlineData("torus")]
        [InlineData("lens90")]
        public void Compute_CertifiesAndTheResultChecksHold(string name)
        {
            DMesh3 input = R.Make(name);
            var copy = new DMesh3(input);
            var r = Run(input, name == "lens90" ? 1.0 / 12 : 1.0 / 20);
            AssertCertified(input, r);
            // the input is not modified
            SameBits(copy, input);
        }

        [Fact]
        public void TheSettings_ReachTheDriver_AndTheCountsMatchIt()
        {
            // the wrapper gives the same bits and counts as the internal driver with the same settings
            DMesh3 input = R.Make("lens15");
            double rmax = input.CachedBounds.Diagonal.Length / 12;
            var r = new CertifiedRemesher { MaxBallRadius = rmax, RadiusEdgeBound = 1.2, MinSeparation = rmax / 10, MaxSamples = 5000 };
            r.Compute(input);
            var d = new RestrictedDelaunayRefinement { RMax = rmax, Rho = 1.2, HMin = rmax / 10, MaxSamples = 5000 };
            d.Compute(input);
            Assert.Equal(CertifiedRemesher.ResultStatus.Uncertified, r.Status);
            SameBits(d.Output, r.Result);
            var v = r.Violations;
            Assert.Equal((d.BadEdges, d.BadArcs, d.BadCells, d.CornerCells, d.FarBalls + d.FarCells), (v.EdgeClause, v.ArcClause, v.CellClause, v.CornerClause, v.FarClause));
            Assert.True(v.EdgeClause > 0 && v.ArcClause > 0 && v.CellClause > 0);
            Assert.Equal(v.EdgeClause + v.ArcClause + v.CellClause + v.CornerClause + v.FarClause, v.Total);
            // FarClause sums the far balls and the far cells: MinSeparation above MaxBallRadius leaves both
            DMesh3 big = R.Make("sphere");
            double rf = big.CachedBounds.Diagonal.Length / 20;
            var f = new CertifiedRemesher { MaxBallRadius = rf, MinSeparation = 3 * rf };
            f.Compute(big);
            var fd = new RestrictedDelaunayRefinement { RMax = rf, HMin = 3 * rf };
            fd.Compute(big);
            Assert.True(fd.FarBalls > 0 && fd.FarCells > 0);
            Assert.Equal(fd.FarBalls + fd.FarCells, f.Violations.FarClause);
            // MinSeparation 0 is MaxBallRadius / 16 (on the cheaper sphere)
            DMesh3 sphere = R.Rotated(R.Sphere(6, p => p));
            var a = new CertifiedRemesher { MaxBallRadius = 0.15 };
            a.Compute(sphere);
            var b = new CertifiedRemesher { MaxBallRadius = 0.15, MinSeparation = 0.15 / 16 };
            b.Compute(sphere);
            Assert.Equal(CertifiedRemesher.ResultStatus.Certified, a.Status);
            SameBits(a.Result, b.Result);
        }

        [Fact]
        public void EveryStatus_IsReachable()
        {
            var r = new CertifiedRemesher { MaxBallRadius = 0.2 };
            Assert.Equal(CertifiedRemesher.ResultStatus.NotComputed, r.Status);
            Assert.Null(r.Result);
            // InvalidInput: an unclean input (one flipped triangle), and settings out of range
            DMesh3 flipped = R.Rotated(R.Sphere(6, p => p));
            int t = flipped.TriangleIndices().First();
            Index3i tv = flipped.GetTriangle(t);
            flipped.SetTriangle(t, new Index3i(tv.a, tv.c, tv.b));
            r.Compute(flipped);
            Assert.Equal(CertifiedRemesher.ResultStatus.InvalidInput, r.Status);
            Assert.Null(r.Result);
            DMesh3 good = R.Rotated(R.Sphere(6, p => p));
            foreach (var bad in new[] {
                new CertifiedRemesher(),
                new CertifiedRemesher { MaxBallRadius = -1 },
                new CertifiedRemesher { MaxBallRadius = 0.2, RadiusEdgeBound = 0 },
                new CertifiedRemesher { MaxBallRadius = 0.2, MinSeparation = -0.01 },
                new CertifiedRemesher { MaxBallRadius = 0.2, MaxSamples = 8 } }) {
                bad.Compute(good);
                Assert.Equal(CertifiedRemesher.ResultStatus.InvalidInput, bad.Status);
            }

            // LimitReached
            DMesh3 sphere = R.Make("sphere");
            var lim = new CertifiedRemesher { MaxBallRadius = sphere.CachedBounds.Diagonal.Length / 20, MaxSamples = 40 };
            lim.Compute(sphere);
            Assert.Equal(CertifiedRemesher.ResultStatus.LimitReached, lim.Status);
            Assert.NotNull(lim.Result);
            // Uncertified: a sharp crease
            Assert.Equal(CertifiedRemesher.ResultStatus.Uncertified, Run(R.Make("lens15"), 1.0 / 12).Status);
            // Certified, and a later InvalidInput clears the result
            r.Compute(good);
            Assert.Equal(CertifiedRemesher.ResultStatus.Certified, r.Status);
            r.Compute(flipped);
            Assert.Equal(CertifiedRemesher.ResultStatus.InvalidInput, r.Status);
            Assert.Null(r.Result);
            Assert.Equal(0, r.Violations.Total);
            // the state is reset before anything can throw: an exception leaves NotComputed, not the last result
            var u = Run(R.Make("lens15"), 1.0 / 12);
            Assert.True(u.Violations.Total > 0);
            Assert.Throws<ArgumentNullException>(() => u.Compute(null));
            Assert.Equal(CertifiedRemesher.ResultStatus.NotComputed, u.Status);
            Assert.Null(u.Result);
            Assert.Equal(0, u.Violations.Total);
        }

        [Fact]
        public void Reuse_ComputeTwice_SameBits()
        {
            DMesh3 a = R.Make("torus"), b = R.Make("sphere");
            var r = new CertifiedRemesher { MaxBallRadius = a.CachedBounds.Diagonal.Length / 10 };
            r.Compute(a);
            var first = R.Bits(r.Result);
            r.Compute(b);
            Assert.Equal(CertifiedRemesher.ResultStatus.Certified, r.Status);
            r.Compute(a);
            Assert.Equal(CertifiedRemesher.ResultStatus.Certified, r.Status);
            Assert.Equal(first.v, R.Bits(r.Result).v);
            Assert.Equal(first.t, R.Bits(r.Result).t);
        }

        public static IEnumerable<object[]> SimilarityNames() => Similarity.Names();

        // Guide claim: remeshing-and-deformation#certified
        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Invariance_OverSimilarities(string name)
        {
            Similarity sim = Similarity.ByName(name);
            DMesh3 input = R.Make("torus");
            var baseRun = Run(input, 1.0 / 10);
            DMesh3 moved = new DMesh3(input);
            foreach (int v in moved.VertexIndices()) moved.SetVertex(v, sim.Apply(moved.GetVertex(v)));
            var r = new CertifiedRemesher { MaxBallRadius = sim.ApplyLength(baseRun.MaxBallRadius) };
            r.Compute(moved);
            Assert.Equal(baseRun.Status, r.Status);
            AssertCertified(moved, r);
            if (sim.IsExact) {
                var (bv, bt) = R.Bits(baseRun.Result);
                var (mv, mt) = R.Bits(r.Result);
                Assert.Equal(bt, mt);
                Assert.Equal(bv.Select(sim.Apply).ToArray(), mv);
            } else {
                Assert.InRange(r.Result.VertexCount, 0.8 * baseRun.Result.VertexCount, 1.25 * baseRun.Result.VertexCount);
            }
        }

        [Fact]
        public void GarbageInputs_NeverThrow_AndNeverCertifyAnUncleanMesh()
        {
            // random triangle soups and random edits of a clean mesh (NaN and huge coordinates, duplicate and flipped
            // triangles, removed triangles): Compute returns a status; a Certified result is clean
            var rnd = new Random(20261129);
            double[] specials = { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e300, -1e300, 1e-300, 0, double.Epsilon };
            int certified = 0, invalid = 0;
            for (int trial = 0; trial < 60; ++trial) {
                DMesh3 m;
                if (trial % 2 == 0) {
                    m = new DMesh3();
                    int nv = 3 + rnd.Next(10), nt = 1 + rnd.Next(12);
                    for (int i = 0; i < nv; ++i) m.AppendVertex(new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble()));
                    for (int i = 0; i < nt; ++i) m.AppendTriangle(rnd.Next(nv), rnd.Next(nv), rnd.Next(nv));
                } else {
                    m = R.Rotated(R.Sphere(4, p => p));
                    int edits = 1 + rnd.Next(3);
                    for (int k = 0; k < edits; ++k) {
                        int[] tris = m.TriangleIndices().ToArray(), verts = m.VertexIndices().ToArray();
                        switch (rnd.Next(5)) {
                            case 0: m.SetVertex(verts[rnd.Next(verts.Length)], new Vector3d(specials[rnd.Next(specials.Length)], 0.5, 0.5)); break;
                            case 1: m.RemoveTriangle(tris[rnd.Next(tris.Length)], false, false); break;
                            case 2: { Index3i tv = m.GetTriangle(tris[rnd.Next(tris.Length)]); m.SetTriangle(tris[rnd.Next(tris.Length)], new Index3i(tv.a, tv.c, tv.b)); break; }
                            case 3: m.AppendVertex(new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble())); break;
                            default: { Vector3d p = m.GetVertex(verts[0]); m.SetVertex(verts[rnd.Next(verts.Length)], p); break; }
                        }
                    }
                }
                var r = new CertifiedRemesher { MaxBallRadius = 0.3, MaxSamples = 2000 };
                r.Compute(m);
                if (r.Status == CertifiedRemesher.ResultStatus.InvalidInput) { invalid++; Assert.Null(r.Result); continue; }
                Assert.Equal("", MeshRobustRepair.NotCleanReason(m));
                if (r.Status == CertifiedRemesher.ResultStatus.Certified) {
                    certified++;
                    Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Result));
                }
            }
            Assert.True(invalid > 40, $"invalid {invalid}");
            Assert.True(certified > 0, "no harmless edit was certified");
            // random settings on a clean sphere, also at extreme power-of-two scales: a status, never an exception
            double[] values = { double.NaN, double.PositiveInfinity, -1, 0, 1e-320, 1e-200, 1e-30, 1e-3, 0.15, 1, 1e30, 1e200, 1e308 };
            int[] scales = { -1060, -1020, -600, 0, 600, 1019, 1021 };
            for (int trial = 0; trial < 40; ++trial) {
                double sc = Math.Pow(2, scales[rnd.Next(scales.Length)]);
                DMesh3 m = R.Rotated(R.Sphere(4, p => p * sc));
                var r = new CertifiedRemesher {
                    MaxBallRadius = rnd.Next(3) == 0 ? values[rnd.Next(values.Length)] : 0.3 * sc,
                    RadiusEdgeBound = rnd.Next(3) == 0 ? values[rnd.Next(values.Length)] : 1,
                    MinSeparation = rnd.Next(3) == 0 ? values[rnd.Next(values.Length)] : 0,
                    MaxSamples = rnd.Next(4) == 0 ? rnd.Next(-5, 40) : 2000
                };
                r.Compute(m);
                Assert.NotEqual(CertifiedRemesher.ResultStatus.NotComputed, r.Status);
                if (r.Status == CertifiedRemesher.ResultStatus.Certified) {
                    Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Result));
                    Assert.True(r.Result.VertexIndices().All(v => r.Result.GetVertex(v).IsFinite));
                }
            }
        }
    }
}
