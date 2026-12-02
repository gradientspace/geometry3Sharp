using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using g3;
using gs;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Shared procedural shape generators, nightly seed rotation (following <see cref="NightlySeeds"/>), and
    /// relation checkers for the metamorphic and differential gap suite (Brief A: R1-R8).
    /// Every checker returns "" when the relation holds and a diagnostic string otherwise so both the tests
    /// and the mutation self-tests exercise the exact same code path.
    /// </summary>
    internal static class MetamorphicGapHelpers
    {
        /// <summary>UTM-like far translation (matches Similarity.Utm).</summary>
        internal static readonly Vector3d FarOffset = new Vector3d(632117.25, 5712043.5, 113.75);
        internal static readonly Vector2d FarOffset2d = new Vector2d(632117.25, 5712043.5);

        internal const string NightlyOverrideVariable = "G3_METAMORPHIC_NIGHTLY_BASE";
        internal const double SingleOpLimitSeconds = 20.0;

        /// <summary>
        /// Resolves the daily rotating base seed for the metamorphic nightly sweeps.
        /// Mirrors <see cref="NightlySeeds.Resolve"/>: override env var wins (own variable first, then
        /// <see cref="NightlySeeds.OverrideVariable"/>), otherwise derives a date-disjoint base from UTC date.
        /// </summary>
        internal static int ResolveNightlyBase(DateTime utcNow, string ownOverride = null, string sharedOverride = null)
        {
            string raw = !string.IsNullOrWhiteSpace(ownOverride) ? ownOverride : sharedOverride;
            if (!string.IsNullOrWhiteSpace(raw)) {
                int b = int.Parse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);
                if (b < 0 || b > int.MaxValue - NightlySeeds.PerDay)
                    throw new ArgumentOutOfRangeException(nameof(ownOverride), "Base seed must be in [0, int.MaxValue - PerDay]");
                return b;
            }
            return NightlySeeds.BaseFor(utcNow);
        }

        // ------------------------------------------------------------------ net48-safe numeric helpers

        internal static bool IsFiniteDouble(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
        internal static bool IsFiniteFloat(float x) => !float.IsNaN(x) && !float.IsInfinity(x);

        internal static bool AllFinite(DMesh3 m)
        {
            if (m == null) return false;
            foreach (int v in m.VertexIndices())
                if (!m.GetVertex(v).IsFinite) return false;
            return true;
        }

        internal static int Euler(DMesh3 m) => m.VertexCount - m.EdgeCount + m.TriangleCount;
        internal static double Volume(DMesh3 m) => (m == null || m.TriangleCount == 0) ? 0.0 : Invariance.Volume(m);
        internal static double Area(DMesh3 m) => (m == null || m.TriangleCount == 0) ? 0.0 : Invariance.Area(m);

        // ------------------------------------------------------------------ procedural mesh builders

        internal static DMesh3 Rotated(DMesh3 m, Vector3d axis, double deg, Vector3d center)
        {
            var c = new DMesh3(m);
            Matrix3d r = Matrix3d.AxisAngleD(axis.Normalized, deg);
            foreach (int v in c.VertexIndices())
                c.SetVertex(v, center + r * (c.GetVertex(v) - center));
            return c;
        }

        internal static DMesh3 Shifted(DMesh3 m, Vector3d delta)
        {
            var c = new DMesh3(m);
            foreach (int v in c.VertexIndices())
                c.SetVertex(v, c.GetVertex(v) + delta);
            return c;
        }

        internal static DMesh3 Combined(params DMesh3[] parts)
        {
            var r = new DMesh3();
            foreach (DMesh3 p in parts) MeshEditor.Append(r, p);
            return r;
        }

        internal static DMesh3 LShape(double sx = 1.0, double sy = 1.0, double sz = 0.6)
        {
            var poly = new[] {
                new Vector2d(0, 0), new Vector2d(sx, 0), new Vector2d(sx, 0.5 * sy),
                new Vector2d(0.5 * sx, 0.5 * sy), new Vector2d(0.5 * sx, sy), new Vector2d(0, sy)
            };
            var m = new DMesh3();
            int n = poly.Length;
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 0));
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, sz));
            int[][] quads = { new[] { 0, 1, 2, 3 }, new[] { 0, 3, 4, 5 } };
            foreach (int[] q in quads) {
                m.AppendTriangle(q[0], q[2], q[1]);
                m.AppendTriangle(q[0], q[3], q[2]);
                m.AppendTriangle(n + q[0], n + q[1], n + q[2]);
                m.AppendTriangle(n + q[0], n + q[2], n + q[3]);
            }
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                m.AppendTriangle(i, j, n + j);
                m.AppendTriangle(i, n + j, n + i);
            }
            return m;
        }

        internal static DMesh3 StarPrism(int points = 5, double outer = 1.0, double inner = 0.45, double h = 0.6)
        {
            var poly = new List<Vector2d>();
            for (int i = 0; i < 2 * points; ++i) {
                double a = Math.PI * i / points;
                double r = (i % 2 == 0) ? outer : inner;
                poly.Add(new Vector2d(r * PortableMath.Cos(a), r * PortableMath.Sin(a)));
            }
            var m = new DMesh3();
            int n = poly.Count;
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 0));
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, h));
            int cb = m.AppendVertex(new Vector3d(0, 0, 0)), ct = m.AppendVertex(new Vector3d(0, 0, h));
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                m.AppendTriangle(cb, j, i);
                m.AppendTriangle(ct, n + i, n + j);
                m.AppendTriangle(i, j, n + j);
                m.AppendTriangle(i, n + j, n + i);
            }
            return m;
        }

        internal static DMesh3 HollowBox(double outer = 1.0, double inner = 0.5)
        {
            DMesh3 a = QuadBooleanScenarioShapes.Box(new Vector3d(-outer, -outer, -outer), new Vector3d(outer, outer, outer), 2);
            DMesh3 b = QuadBooleanScenarioShapes.Box(new Vector3d(-inner, -inner, -inner), new Vector3d(inner, inner, inner), 2);
            b.ReverseOrientation();
            return Combined(a, b);
        }

        internal static DMesh3 TpmsBox(TpmsType type = TpmsType.Gyroid, int divisions = 6)
        {
            var l = new TpmsLattice {
                Type = type,
                Style = TpmsStyle.SkeletalLow,
                CellSize = 1.0,
                Divisions = divisions,
                VolumeFraction = 0.35,
                AllowUnresolved = true,
                Box = new AxisAlignedBox3d(new Vector3d(0, 0, 0), new Vector3d(1.0, 1.0, 1.0))
            };
            l.Compute();
            if (l.Status != TpmsStatus.Ok)
                throw new InvalidOperationException("TpmsLattice failed: " + l.Status + " " + l.Message);
            return new DMesh3(l.Mesh);
        }

        /// <summary>Procedural closed solid drawn from a seed (reuses PipelineFuzzer, QuadBooleanScenarioShapes, CurvedSolids, TPMS).</summary>
        internal static DMesh3 SeededSolid(int seed, bool allowSlivers = true)
        {
            var rng = new Random(seed * 7919 + 31);
            int kind = rng.Next(allowSlivers ? 9 : 8);
            DMesh3 m;
            switch (kind) {
                case 0:
                    m = QuadBooleanScenarioShapes.Box(
                        Vector3d.Zero,
                        new Vector3d(0.8 + 0.5 * rng.NextDouble(), 0.7 + 0.5 * rng.NextDouble(), 0.6 + 0.5 * rng.NextDouble()), 2);
                    break;
                case 1:
                    m = QuadBooleanScenarioShapes.Cylinder(new Vector3d(0, 0, -0.5), new Vector3d(0, 0, 0.5), 0.35 + 0.2 * rng.NextDouble(), 14, 2);
                    break;
                case 2:
                    m = CurvedSolids.Torus(0.7, 0.22 + 0.06 * rng.NextDouble(), Vector3d.Zero, 14, 10);
                    break;
                case 3:
                    m = ProfileInput.Build(8, rng.Next(7));
                    break;
                case 4:
                    m = LShape(0.9 + 0.4 * rng.NextDouble(), 0.9 + 0.4 * rng.NextDouble(), 0.5 + 0.3 * rng.NextDouble());
                    break;
                case 5:
                    m = HollowBox(0.9, 0.45);
                    break;
                case 6:
                    m = StarPrism(5 + rng.Next(3), 0.9, 0.4, 0.6);
                    break;
                case 7:
                    m = QuadBooleanScenarioShapes.Shape(QuadBooleanScenarioShapes.Names[rng.Next(QuadBooleanScenarioShapes.Names.Length)]);
                    break;
                default:
                    m = BooleanOracle.SliverSplit(QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2), 2, 18, seed + 1);
                    break;
            }
            if (rng.Next(3) == 0) {
                Vector3d axis = new Vector3d(rng.NextDouble() + 0.1, rng.NextDouble() + 0.1, rng.NextDouble() + 0.1);
                m = Rotated(m, axis, rng.NextDouble() * 90.0, m.CachedBounds.Center);
            }
            return m;
        }

        // ------------------------------------------------------------------ relation checkers (return "" on pass)

        internal static string CheckSolidMesh(DMesh3 m, bool allowEmpty = true, bool allowDegenerate = false, bool allowContacts = true)
        {
            if (m == null) return "null mesh";
            if (!AllFinite(m)) return "non-finite vertex";
            if (m.TriangleCount == 0) return allowEmpty ? "" : "empty mesh";
            if (!m.IsClosed()) return "not closed";
            if (!m.CheckValidity(true, FailMode.ReturnOnly)) return "CheckValidity failed";
            string clean = allowDegenerate
                ? BooleanOracle.CleanReason(m, allowDegenerate: true)
                : MeshRobustRepair.NotCleanReason(m, checkSelfIntersections: true);
            if (clean == "") return "";
            if (allowContacts && clean == "self-intersections") {
                var crossings = SolidBooleanPipeline.CrossingTrianglesOfAll(m);
                if (crossings.Count == 0) return "";
                return $"self-intersections with {crossings.Count} true crossing triangles";
            }
            return clean;
        }

        internal static double OneSidedMaxDist(DMesh3 from, DMesh3 to, int maxSamples = 400)
        {
            if (from.TriangleCount == 0 && to.TriangleCount == 0) return 0;
            if (from.TriangleCount == 0 || to.TriangleCount == 0) return double.PositiveInfinity;
            var tree = new DMeshAABBTree3(to, true);
            double max = 0;
            int stepV = Math.Max(1, from.VertexCount / maxSamples);
            int idx = 0;
            foreach (int v in from.VertexIndices()) {
                if (idx++ % stepV != 0) continue;
                tree.FindNearestTriangle(from.GetVertex(v), out double dsq);
                if (dsq > max) max = dsq;
            }
            int stepT = Math.Max(1, from.TriangleCount / maxSamples);
            idx = 0;
            foreach (int t in from.TriangleIndices()) {
                if (idx++ % stepT != 0) continue;
                tree.FindNearestTriangle(from.GetTriCentroid(t), out double dsq);
                if (dsq > max) max = dsq;
            }
            return Math.Sqrt(max);
        }

        internal static double RoundingPosTol(DMesh3 a, DMesh3 b, double extraDrift = 0)
        {
            AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
            if (a != null && a.TriangleCount > 0) box.Contain(a.CachedBounds);
            if (b != null && b.TriangleCount > 0) box.Contain(b.CachedBounds);
            bool empty = box.Min.x > box.Max.x;
            double diag = empty ? 1.0 : box.DiagonalLength;
            double maxCoord = empty ? 1.0 : Math.Max(box.Min.Abs.MaxAbs, box.Max.Abs.MaxAbs);
            return Math.Max(2e-5 * diag, 512 * maxCoord * MathUtil.Epsilon) + extraDrift;
        }

        /// <summary>
        /// Checks that two closed solids represent the same point set: volume within rounding bound,
        /// optional symmetric surface distance, and exact winding-number agreement at interior/exterior points.
        /// </summary>
        internal static string CheckSameSolid(DMesh3 a, DMesh3 b, double posTol, int seed, string label, bool checkSurface = true)
        {
            bool emptyA = a == null || a.TriangleCount == 0;
            bool emptyB = b == null || b.TriangleCount == 0;
            if (emptyA && emptyB) return "";
            double va = Volume(a), vb = Volume(b);
            double aa = Area(a), ab = Area(b);
            double volTol = 4.0 * posTol * Math.Max(aa, ab) + 1e-9 * Math.Max(1.0, Math.Max(Math.Abs(va), Math.Abs(vb)));
            if (Math.Abs(va - vb) > volTol)
                return $"{label}: volume mismatch {va:R} vs {vb:R} (diff {Math.Abs(va - vb):G4} > tol {volTol:G4})";
            if (emptyA || emptyB) {
                if (Math.Abs(va - vb) <= volTol) return "";
                return $"{label}: one empty ({a?.TriangleCount ?? 0} vs {b?.TriangleCount ?? 0} tris)";
            }
            if (checkSurface) {
                double dAB = OneSidedMaxDist(a, b);
                double dBA = OneSidedMaxDist(b, a);
                double distTol = Math.Max(4.0 * posTol, 1e-6 * Math.Max(a.CachedBounds.DiagonalLength, b.CachedBounds.DiagonalLength));
                if (dAB > distTol || dBA > distTol)
                    return $"{label}: symmetric distance d(A,B)={dAB:G4}, d(B,A)={dBA:G4} > tol {distTol:G4}";
            }

            AxisAlignedBox3d box = a.CachedBounds;
            box.Contain(b.CachedBounds);
            var treeA = new DMeshAABBTree3(a, true);
            var treeB = new DMeshAABBTree3(b, true);
            var rng = new Random(seed * 997 + 13);
            double margin = Math.Max(4.0 * posTol, 1e-4 * box.DiagonalLength);
            for (int i = 0; i < 64; ++i) {
                Vector3d p = new Vector3d(
                    box.Min.x + rng.NextDouble() * box.Width,
                    box.Min.y + rng.NextDouble() * box.Height,
                    box.Min.z + rng.NextDouble() * box.Depth);
                treeA.FindNearestTriangle(p, out double dsqA);
                treeB.FindNearestTriangle(p, out double dsqB);
                if (Math.Sqrt(dsqA) < margin || Math.Sqrt(dsqB) < margin) continue;
                bool inA = treeA.WindingNumber(p) > 0.5;
                bool inB = treeB.WindingNumber(p) > 0.5;
                if (inA != inB)
                    return $"{label}: winding disagrees at ({p.x:R},{p.y:R},{p.z:R}): A={inA}, B={inB}";
            }
            return "";
        }

        /// <summary>Checks that inner is contained in outer up to surface slack (exact winding + nearest-surface distance).</summary>
        internal static string CheckContained(DMesh3 inner, DMesh3 outer, double slack, string label, int maxSamples = 400)
        {
            if (inner == null || outer == null || inner.TriangleCount == 0 || outer.TriangleCount == 0)
                return $"{label}: null or empty mesh";
            var tree = new DMeshAABBTree3(outer, true);
            int stepV = Math.Max(1, inner.VertexCount / maxSamples);
            int idx = 0;
            foreach (int v in inner.VertexIndices()) {
                if (idx++ % stepV != 0) continue;
                Vector3d p = inner.GetVertex(v);
                if (tree.WindingNumber(p) > 0.5) continue;
                tree.FindNearestTriangle(p, out double dsq);
                double d = Math.Sqrt(dsq);
                if (d > slack)
                    return $"{label}: inner vertex {v} outside outer by {d:G5} (slack {slack:G5})";
            }
            int stepT = Math.Max(1, inner.TriangleCount / maxSamples);
            idx = 0;
            foreach (int t in inner.TriangleIndices()) {
                if (idx++ % stepT != 0) continue;
                Vector3d p = inner.GetTriCentroid(t);
                if (tree.WindingNumber(p) > 0.5) continue;
                tree.FindNearestTriangle(p, out double dsq);
                double d = Math.Sqrt(dsq);
                if (d > slack)
                    return $"{label}: inner tri {t} centroid outside outer by {d:G5} (slack {slack:G5})";
            }
            return "";
        }

        /// <summary>Checks morphological closing C_d(A) = offset(offset(A, +d), -d): contains A, lies in dilated A, within d + slack of A.</summary>
        internal static string CheckClosing(DMesh3 input, DMesh3 dilated, DMesh3 closed, double d, double slack, string label)
        {
            string cA = CheckContained(input, closed, slack, label + " (A in closing)");
            if (cA != "") return cA;
            string cD = CheckContained(closed, dilated, slack, label + " (closing in dilated)");
            if (cD != "") return cD;
            double maxToA = OneSidedMaxDist(closed, input);
            if (maxToA > d + slack)
                return $"{label}: closing vertex at {maxToA:G5} from A > d+slack ({d + slack:G5})";
            double vIn = Volume(input), vCl = Volume(closed);
            if (vCl < vIn - slack * Area(input))
                return $"{label}: V(closing)={vCl:G6} < V(A)={vIn:G6} - slack";
            return "";
        }

        /// <summary>Checks MeshWindingNumberGrid FullGrid vs NarrowBand vs exact WindingNumber(p) at every grid node.</summary>
        internal static string CheckWindingGridVsExact(MeshWindingNumberGrid full, MeshWindingNumberGrid narrow, DMeshAABBTree3 tree, string label)
        {
            if (full.Dimensions != narrow.Dimensions)
                return $"{label}: grid dimensions differ {full.Dimensions} vs {narrow.Dimensions}";
            Vector3i dims = full.Dimensions;
            double dx = (float)full.CellSize;
            for (int k = 0; k < dims.z; ++k)
                for (int j = 0; j < dims.y; ++j)
                    for (int i = 0; i < dims.x; ++i) {
                        float wf = full[i, j, k], wn = narrow[i, j, k];
                        if (!IsFiniteFloat(wf) || !IsFiniteFloat(wn))
                            return $"{label}: non-finite grid value at ({i},{j},{k})";
                        int sf = wf > 0.5f ? 1 : (wf < 0.5f ? -1 : 0);
                        int sn = wn > 0.5f ? 1 : (wn < 0.5f ? -1 : 0);
                        if (sf != sn)
                            return $"{label}: NarrowBand != FullGrid at ({i},{j},{k}): full={wf:R}, narrow={wn:R}";
                        Vector3d p = full.GridOriginD + dx * new Vector3d(i, j, k);
                        double we = tree.WindingNumber(p);
                        int se = we > 0.5 ? 1 : (we < 0.5 ? -1 : 0);
                        if (sf != se)
                            return $"{label}: grid != exact at ({i},{j},{k}): grid={wf:R}, exact={we:R}";
                    }
            return "";
        }

        /// <summary>Checks WindingNumberOctree node values against exact WindingNumber(p).</summary>
        internal static string CheckWindingOctreeVsExact(WindingNumberOctree octree, DMeshAABBTree3 tree, double diag, bool isExactOctree, string label, int stride = 2)
        {
            int n = octree.LeafCount;
            for (int k = 0; k <= n; k += stride)
                for (int j = 0; j <= n; j += stride)
                    for (int i = 0; i <= n; i += stride) {
                        double wo = octree.NodeValue(new Vector3i(i, j, k));
                        if (!IsFiniteDouble(wo))
                            return $"{label}: non-finite octree node ({i},{j},{k})";
                        Vector3d p = octree.Origin + octree.LeafCellSize * new Vector3d(i, j, k);
                        double we = tree.WindingNumber(p);
                        if (Math.Abs(we - 0.5) <= 0.02) continue;
                        if (!isExactOctree) {
                            tree.FindNearestTriangle(p, out double dsq);
                            if (Math.Sqrt(dsq) <= 1e-3 * diag) continue;
                        }
                        if ((wo > 0.5) != (we > 0.5))
                            return $"{label}: octree != exact at ({i},{j},{k}): oct={wo:R}, exact={we:R}";
                    }
            return "";
        }

        /// <summary>Checks PolyhedralGeodesicDistance against 3D Euclidean chord and against approximate heat / VectorHeat distances.</summary>
        internal static string CheckGeodesicDifferential(DMesh3 mesh, int src, double[] exactDist, double[] approxDist, double maxMeanErrFrac, string label)
        {
            double diag = mesh.CachedBounds.DiagonalLength;
            Vector3d pSrc = mesh.GetVertex(src);
            double tolChord = 1e-11 * diag + 64 * Math.Max(diag, pSrc.MaxAbs) * MathUtil.Epsilon;
            double sumErr = 0;
            int count = 0;
            foreach (int v in mesh.VertexIndices()) {
                double de = exactDist[v];
                if (!IsFiniteDouble(de) || de < -1e-12)
                    return $"{label}: exact distance non-finite or negative at vertex {v}: {de:R}";
                double chord = mesh.GetVertex(v).Distance(pSrc);
                if (de < chord - tolChord)
                    return $"{label}: exact distance {de:R} below 3D chord {chord:R} at vertex {v}";
                if (approxDist != null) {
                    double da = approxDist[v];
                    if (!IsFiniteDouble(da) || da < -1e-12)
                        return $"{label}: approx distance non-finite or negative at vertex {v}: {da:R}";
                    sumErr += Math.Abs(da - de);
                    count++;
                }
            }
            if (approxDist != null && count > 0) {
                double meanErr = sumErr / count;
                if (meanErr > maxMeanErrFrac * diag)
                    return $"{label}: mean error {meanErr:G4} ({meanErr / diag:P1} of diag) exceeds {maxMeanErrFrac:P0}";
            }
            return "";
        }

        /// <summary>Checks Remesher / CertifiedRemesher result: closed, valid, finite, Euler characteristic, one-sided deviation, and volume within band.</summary>
        internal static string CheckRemeshBounds(DMesh3 input, DMesh3 result, double maxDev, double resolutionSlack, string label)
        {
            if (result == null || result.TriangleCount == 0) return $"{label}: null or empty result";
            if (!AllFinite(result)) return $"{label}: non-finite vertex";
            if (!result.IsClosed()) return $"{label}: not closed";
            if (!result.CheckValidity(true, FailMode.ReturnOnly)) return $"{label}: CheckValidity failed";
            if (Euler(result) != Euler(input))
                return $"{label}: Euler characteristic changed {Euler(input)} -> {Euler(result)}";
            double worstD = OneSidedMaxDist(result, input, maxSamples: 800);
            double devLimit = maxDev * (1.0 + 1e-4) + resolutionSlack;
            if (worstD > devLimit)
                return $"{label}: max vertex/centroid distance {worstD:G5} > bound {devLimit:G5}";
            double v0 = Volume(input), v1 = Volume(result);
            double volBound = maxDev * Math.Max(Area(input), Area(result)) + 1e-6 * Math.Max(1.0, Math.Abs(v0)) + resolutionSlack * Area(input);
            if (Math.Abs(v1 - v0) > volBound)
                return $"{label}: volume {v1:G6} vs {v0:G6} (diff {Math.Abs(v1 - v0):G4} > bound {volBound:G4})";
            return "";
        }

        /// <summary>Checks wrap-of-wrap result: clean, encloses wrap1, volumes strictly grow, vertices stay within combined offset+alpha band.</summary>
        internal static string CheckWrapOfWrap(DMesh3 input, DMesh3 wrap1, DMesh3 wrap2, double band1, double band2, string label)
        {
            string cl1 = CheckSolidMesh(wrap1, allowEmpty: false, allowContacts: false);
            if (cl1 != "") return $"{label}: wrap1 not clean: {cl1}";
            string cl2 = CheckSolidMesh(wrap2, allowEmpty: false, allowContacts: false);
            if (cl2 != "") return $"{label}: wrap2 not clean: {cl2}";
            string enc = CheckContained(wrap1, wrap2, 0.0, label + " (wrap1 in wrap2)", maxSamples: 250);
            if (enc != "") return enc;
            double maxD = OneSidedMaxDist(wrap2, input, maxSamples: 400);
            double maxBand = 1.1 * (band1 + band2);
            if (maxD > maxBand)
                return $"{label}: wrap2 point at {maxD:G5} from input > band {maxBand:G5}";
            double vIn = Volume(input), v1 = Volume(wrap1), v2 = Volume(wrap2);
            if (!(vIn < v1 && v1 < v2))
                return $"{label}: volumes not strictly increasing ({vIn:G6}, {v1:G6}, {v2:G6})";
            return "";
        }

        /// <summary>Checks QualityMesh2 triangulation area and boundary perimeter against the input polygon rings.</summary>
        internal static string CheckQualityMesh2AreaBoundary(ConstrainedMesh2 mesh, double expectedArea, double expectedPerim, double areaTol, double perimTol, string label)
        {
            if (mesh == null || mesh.Triangles.Count == 0) return $"{label}: empty triangulation";
            double meshArea = 0;
            var dirEdges = new HashSet<(int, int)>();
            for (int t = 0; t < mesh.Triangles.Count; ++t) {
                Index3i tv = mesh.Triangles[t];
                Vector2d a = mesh.Vertices[tv.a], b = mesh.Vertices[tv.b], c = mesh.Vertices[tv.c];
                if (!a.IsFinite || !b.IsFinite || !c.IsFinite)
                    return $"{label}: non-finite vertex in triangle {t}";
                double ar = 0.5 * ((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
                if (!(ar > 0))
                    return $"{label}: non-positive triangle {t} area {ar:R}";
                meshArea += ar;
                for (int k = 0; k < 3; ++k) {
                    var e = (tv[k], tv[(k + 1) % 3]);
                    if (!dirEdges.Add(e))
                        return $"{label}: duplicate directed edge {e}";
                }
            }
            double bndPerim = 0;
            foreach (var e in dirEdges)
                if (!dirEdges.Contains((e.Item2, e.Item1)))
                    bndPerim += mesh.Vertices[e.Item1].Distance(mesh.Vertices[e.Item2]);
            if (Math.Abs(meshArea - expectedArea) > areaTol)
                return $"{label}: area {meshArea:R} vs expected {expectedArea:R} (diff {Math.Abs(meshArea - expectedArea):E3} > tol {areaTol:E3})";
            if (Math.Abs(bndPerim - expectedPerim) > perimTol)
                return $"{label}: perimeter {bndPerim:R} vs expected {expectedPerim:R} (diff {Math.Abs(bndPerim - expectedPerim):E3} > tol {perimTol:E3})";
            return "";
        }
    }
}
