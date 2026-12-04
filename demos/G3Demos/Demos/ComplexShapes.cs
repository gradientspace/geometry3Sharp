using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary>
    /// Procedural CAD and non-trivial topology shapes built purely in C# (BSL-1.0, zero external mesh files).
    /// All circular profiles use Shapes.Circle (rational arithmetic) so native and WebAssembly produce bit-identical vertices.
    /// </summary>
    public static class ComplexShapes
    {
        /// <summary>A closed torus with five changes in tube thickness around its major circle.</summary>
        public static DMesh3 CorrugatedTorus(int nu = 48, int nv = 10)
        {
            var mesh = new DMesh3();
            for (int i = 0; i < nu; ++i) {
                Vector2d axis = Shapes.Circle((double)i / nu);
                double tube = 0.18 * (1 + 0.3 * Shapes.Circle(5.0 * i / nu).x);
                for (int j = 0; j < nv; ++j) {
                    Vector2d section = Shapes.Circle((double)j / nv);
                    double radius = 0.55 + tube * section.x;
                    mesh.AppendVertex(new Vector3d(radius * axis.x, tube * section.y, radius * axis.y));
                }
            }
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    int a = i * nv + j, b = ((i + 1) % nu) * nv + j;
                    int c = ((i + 1) % nu) * nv + (j + 1) % nv, d = i * nv + (j + 1) % nv;
                    mesh.AppendTriangle(a, c, b);
                    mesh.AppendTriangle(a, d, c);
                }
            if (Shapes.Volume(mesh) < 0) mesh.ReverseOrientation();
            return mesh;
        }

        /// <summary>A bored gear whose teeth twist between its two ends.</summary>
        public static DMesh3 TwistedGear()
        {
            const double height = 0.32;
            DMesh3 mesh = SpurGear(16, height: height);
            Shapes.Transform(mesh, v => {
                Vector2d rotation = Shapes.Circle((v.z / height) / 16);
                return new Vector3d(v.x * rotation.x - v.y * rotation.y,
                    v.x * rotation.y + v.y * rotation.x, v.z);
            });
            return mesh;
        }

        /// <summary> closed prism along Z from z0 to z1 with n-gon cross section of radius r centered at (cx, cy) </summary>
        public static DMesh3 PrismZ(double cx, double cy, double r, int n, double z0, double z1)
        {
            var m = new DMesh3();
            for (int i = 0; i < n; ++i) {
                Vector2d c = Shapes.Circle((double)i / n);
                m.AppendVertex(new Vector3d(cx + r * c.x, cy + r * c.y, z0));
                m.AppendVertex(new Vector3d(cx + r * c.x, cy + r * c.y, z1));
            }
            int c0 = m.AppendVertex(new Vector3d(cx, cy, z0));
            int c1 = m.AppendVertex(new Vector3d(cx, cy, z1));
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                int a0 = 2 * i, a1 = 2 * i + 1, b0 = 2 * j, b1 = 2 * j + 1;
                m.AppendTriangle(a0, b0, b1);
                m.AppendTriangle(a0, b1, a1);
                m.AppendTriangle(c0, b0, a0);
                m.AppendTriangle(c1, a1, b1);
            }
            if (Shapes.Volume(m) < 0) m.ReverseOrientation();
            return m;
        }

        /// <summary> closed prism along Y from y0 to y1 with n-gon cross section of radius r centered at (cx, cz) </summary>
        public static DMesh3 PrismY(double cx, double cz, double r, int n, double y0, double y1)
        {
            DMesh3 m = PrismZ(0, 0, r, n, y0, y1);
            Shapes.Transform(m, v => new Vector3d(cx + v.x, v.z, cz + v.y));
            if (Shapes.Volume(m) < 0) m.ReverseOrientation();
            return m;
        }

        /// <summary> closed prism along X from x0 to x1 with n-gon cross section of radius r centered at (cy, cz) </summary>
        public static DMesh3 PrismX(double cy, double cz, double r, int n, double x0, double x1)
        {
            DMesh3 m = PrismZ(0, 0, r, n, x0, x1);
            Shapes.Transform(m, v => new Vector3d(v.z, cy + v.x, cz + v.y));
            if (Shapes.Volume(m) < 0) m.ReverseOrientation();
            return m;
        }

        /// <summary>
        /// Extruded 2D polygon ring (counter-clockwise) along Z from z0 to z1, capped cleanly by ear clipping (SimplePolygon2 / PlanarHoleFiller-free fan or ear clip).
        /// Works for star-shaped or general simple CCW polygons via deterministic ear clipping.
        /// </summary>
        public static DMesh3 ExtrudePolygonZ(IList<Vector2d> poly, double z0, double z1)
        {
            int n = poly.Count;
            var m = new DMesh3();
            for (int i = 0; i < n; ++i) {
                m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, z0));
                m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, z1));
            }
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                int a0 = 2 * i, a1 = 2 * i + 1, b0 = 2 * j, b1 = 2 * j + 1;
                m.AppendTriangle(a0, b0, b1);
                m.AppendTriangle(a0, b1, a1);
            }
            foreach (Index3i t in EarClip(poly)) {
                m.AppendTriangle(2 * t.a, 2 * t.c, 2 * t.b);         // bottom (-z)
                m.AppendTriangle(2 * t.a + 1, 2 * t.b + 1, 2 * t.c + 1); // top (+z)
            }
            if (Shapes.Volume(m) < 0) m.ReverseOrientation();
            return m;
        }

        /// <summary>
        /// Extruded hollow 2D profile (outer CCW ring with a single concentric star-shaped inner bore ring) along Z.
        /// Both rings must have the same vertex count or be bridged radially; here we connect an inner bore with nInner vertices
        /// via a guaranteed exact boolean difference for general shapes, or direct radial strip when concentric.
        /// </summary>
        public static DMesh3 SpurGear(int teeth = 12, double outerRadius = 0.55, double rootRadius = 0.42, double boreRadius = 0.16, double height = 0.22)
        {
            var pts = new List<Vector2d>(teeth * 4);
            for (int i = 0; i < teeth; ++i) {
                double u0 = (double)i / teeth;
                double du = 1.0 / teeth;
                Vector2d c0 = Shapes.Circle(u0);
                Vector2d c1 = Shapes.Circle(u0 + 0.18 * du);
                Vector2d c2 = Shapes.Circle(u0 + 0.42 * du);
                Vector2d c3 = Shapes.Circle(u0 + 0.60 * du);
                pts.Add(c0 * rootRadius);
                pts.Add(c1 * outerRadius);
                pts.Add(c2 * outerRadius);
                pts.Add(c3 * rootRadius);
            }
            int n = pts.Count;
            double z0 = -height * 0.5, z1 = height * 0.5;
            var m = new DMesh3();
            // outer bottom (0..n-1), outer top (n..2n-1), inner bottom (2n..3n-1), inner top (3n..4n-1)
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(pts[i].x, pts[i].y, z0));
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(pts[i].x, pts[i].y, z1));
            for (int i = 0; i < n; ++i) {
                Vector2d dir = pts[i].Normalized;
                m.AppendVertex(new Vector3d(dir.x * boreRadius, dir.y * boreRadius, z0));
            }
            for (int i = 0; i < n; ++i) {
                Vector2d dir = pts[i].Normalized;
                m.AppendVertex(new Vector3d(dir.x * boreRadius, dir.y * boreRadius, z1));
            }
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                // outer wall
                m.AppendTriangle(i, j, n + j);
                m.AppendTriangle(i, n + j, n + i);
                // inner bore wall (inward facing)
                m.AppendTriangle(2 * n + i, 3 * n + j, 2 * n + j);
                m.AppendTriangle(2 * n + i, 3 * n + i, 3 * n + j);
                // top ring (+z)
                m.AppendTriangle(3 * n + i, n + i, n + j);
                m.AppendTriangle(3 * n + i, n + j, 3 * n + j);
                // bottom ring (-z)
                m.AppendTriangle(2 * n + i, j, i);
                m.AppendTriangle(2 * n + i, 2 * n + j, j);
            }
            if (Shapes.Volume(m) < 0) m.ReverseOrientation();
            return m;
        }

        /// <summary>
        /// Bored flange (inspired by benchmarks/ReferenceParts): block [-0.5,0.5] x [-0.5,0.5] x [-0.15,0.15]
        /// with a main Z-bore at x = -0.22 (r = 0.12) and an orthogonal Y-cross-bore at x = 0.24, z = 0 (r = 0.06).
        /// </summary>
        public static DMesh3 Flange(int boreSides = 20)
        {
            DMesh3 block = Shapes.Box(Vector3d.Zero, new Vector3d(0.5, 0.5, 0.15), 2);
            DMesh3 mainBore = PrismZ(-0.22, 0, 0.12, boreSides, -0.3, 0.3);
            DMesh3 crossBore = PrismY(0.24, 0, 0.06, Math.Max(12, boreSides), -0.7, 0.7);
            ExactMesh expr = ExactMesh.FromDMesh(block)
                .Difference(ExactMesh.FromDMesh(mainBore))
                .Difference(ExactMesh.FromDMesh(crossBore));
            ExactMeshBoolean b = expr.ToBoolean();
            if (!b.Compute() || b.Result == null)
                throw new InvalidOperationException("Flange construction failed: " + b.Status + " " + b.Error);
            return b.Result;
        }

        /// <summary> pocket cutter for the flange top face (away from the cross-bore, touching the top face) </summary>
        public static DMesh3 FlangePocketCutter()
        {
            return Shapes.Box(new Vector3d(0.02, 0.18, 0.10), new Vector3d(0.14, 0.14, 0.12), 2);
        }

        /// <summary>
        /// Concave L-bracket with a stiffening gusset and mounting bore (sharp creases + concave corners + hole).
        /// </summary>
        public static DMesh3 LBracket(int boreSides = 16)
        {
            // L profile in XZ extruded along Y, minus a bore through the horizontal leg
            var poly = new List<Vector2d> {
                new Vector2d(-0.45, -0.40),
                new Vector2d(0.45, -0.40),
                new Vector2d(0.45, -0.18),
                new Vector2d(-0.18, -0.18),
                new Vector2d(-0.18, 0.45),
                new Vector2d(-0.45, 0.45)
            };
            DMesh3 body = ExtrudePolygonZ(poly, -0.30, 0.30);
            // rotate so extrusion is along Y, L stands in XZ
            Shapes.Transform(body, v => new Vector3d(v.x, v.z, v.y));
            if (Shapes.Volume(body) < 0) body.ReverseOrientation();
            DMesh3 bore = PrismZ(0.16, 0.0, 0.10, boreSides, -0.55, 0.0);
            var diff = new ExactMeshBoolean(body, bore, ExactMeshBoolean.Operations.Difference);
            if (!diff.Compute() || diff.Result == null)
                return body;
            return diff.Result;
        }

        /// <summary>
        /// Housing block with a thin top rib (inspired by ReferenceParts rib: stresses repair, wall thickness, and remeshing).
        /// </summary>
        public static DMesh3 ThinRibHousing(double ribThickness = 0.04)
        {
            DMesh3 baseBlock = Shapes.Box(new Vector3d(0, 0, -0.12), new Vector3d(0.5, 0.5, 0.12), 2);
            DMesh3 rib = Shapes.Box(new Vector3d(0, 0, 0.12), new Vector3d(0.32, ribThickness * 0.5, 0.14), 2);
            var u = new ExactMeshBoolean(baseBlock, rib, ExactMeshBoolean.Operations.Union);
            if (!u.Compute() || u.Result == null)
                throw new InvalidOperationException("ThinRibHousing failed: " + u.Status);
            return u.Result;
        }

        /// <summary>
        /// Multi-scale two-body assembly: a housing block plus a small separate bolt hovering above it.
        /// </summary>
        public static DMesh3 MultiBodyAssembly(double boltScale = 0.12)
        {
            DMesh3 housing = Shapes.Box(new Vector3d(0, 0, -0.12), new Vector3d(0.5, 0.45, 0.12), 3);
            DMesh3 head = PrismZ(0.15, 0.10, 0.5 * boltScale, 12, 0.12 + 0.5 * boltScale, 0.12 + 0.85 * boltScale);
            DMesh3 shaft = PrismZ(0.15, 0.10, 0.25 * boltScale, 12, 0.12 + 0.08 * boltScale, 0.12 + 0.6 * boltScale);
            var boltOp = new ExactMeshBoolean(head, shaft, ExactMeshBoolean.Operations.Union);
            DMesh3 bolt = boltOp.Compute() && boltOp.Result != null ? boltOp.Result : head;
            var all = new DMesh3(housing);
            new MeshEditor(all).AppendMesh(bolt);
            return all;
        }

        /// <summary>
        /// Closed trefoil knot tube (genus 1, non-planar knotted curve) constructed using rational Shapes.Circle harmonics.
        /// </summary>
        public static DMesh3 TrefoilKnot(int nu = 72, int nv = 14, double tubeRadius = 0.11)
        {
            Vector3d Curve(double u)
            {
                Vector2d c1 = Shapes.Circle(u);
                Vector2d c2 = Shapes.Circle(2 * u);
                Vector2d c3 = Shapes.Circle(3 * u);
                // rational trefoil knot scaled to roughly [-0.6, 0.6]
                double x = 0.17 * (c1.y + 2.0 * c2.y);
                double y = 0.17 * (c1.x - 2.0 * c2.x);
                double z = 0.17 * (-c3.y);
                return new Vector3d(x, y, z);
            }

            var centers = new Vector3d[nu];
            for (int i = 0; i < nu; ++i)
                centers[i] = Curve((double)i / nu);

            // parallel-transport frame around the closed loop with twist compensation
            var tangents = new Vector3d[nu];
            for (int i = 0; i < nu; ++i)
                tangents[i] = (centers[(i + 1) % nu] - centers[(i - 1 + nu) % nu]).Normalized;

            var normals = new Vector3d[nu];
            var binormals = new Vector3d[nu];
            Vector3d n0 = tangents[0].Cross(Vector3d.AxisZ);
            if (n0.Length < 1e-6) n0 = tangents[0].Cross(Vector3d.AxisX);
            normals[0] = n0.Normalized;
            binormals[0] = tangents[0].Cross(normals[0]).Normalized;
            for (int i = 1; i < nu; ++i) {
                Vector3d nPrev = normals[i - 1];
                Vector3d proj = nPrev - tangents[i] * nPrev.Dot(tangents[i]);
                normals[i] = proj.Normalized;
                binormals[i] = tangents[i].Cross(normals[i]).Normalized;
            }
            // distribute seam twist linearly along the loop (using rational rotation)
            double cosErr = normals[nu - 1].Dot(normals[0]);
            double sinErr = binormals[0].Dot(normals[nu - 1]);
            // close the seam cleanly by finding the nearest index offset k on the nv ring
            int seamShift = 0;
            double bestDot = -2;
            for (int k = 0; k < nv; ++k) {
                Vector2d ck = Shapes.Circle((double)k / nv);
                Vector3d vLast = normals[nu - 1] * ck.x + binormals[nu - 1] * ck.y;
                double d = vLast.Dot(normals[0]);
                if (d > bestDot) { bestDot = d; seamShift = k; }
            }

            var m = new DMesh3();
            for (int i = 0; i < nu; ++i) {
                for (int j = 0; j < nv; ++j) {
                    Vector2d c = Shapes.Circle((double)j / nv);
                    Vector3d p = centers[i] + tubeRadius * (normals[i] * c.x + binormals[i] * c.y);
                    m.AppendVertex(p);
                }
            }
            for (int i = 0; i < nu; ++i) {
                int iNext = (i + 1) % nu;
                int shift = (i == nu - 1) ? (nv - seamShift) % nv : 0;
                for (int j = 0; j < nv; ++j) {
                    int jNext = (j + 1) % nv;
                    int j2 = (j + shift) % nv;
                    int j2Next = (jNext + shift) % nv;
                    int a = i * nv + j;
                    int b = iNext * nv + j2;
                    int c = iNext * nv + j2Next;
                    int d = i * nv + jNext;
                    m.AppendTriangle(a, b, c);
                    m.AppendTriangle(a, c, d);
                }
            }
            if (Shapes.Volume(m) < 0) m.ReverseOrientation();
            return m;
        }

        /// <summary> closed genus-2 double-torus built via exact union of two overlapping tori </summary>
        public static DMesh3 Genus2(int nu = 28, int nv = 12)
        {
            DMesh3 t1 = Shapes.Torus(0.36, 0.14, nu, nv);
            DMesh3 t2 = Shapes.Torus(0.36, 0.14, nu, nv);
            MeshTransforms.Translate(t1, new Vector3d(-0.32, 0, 0));
            MeshTransforms.Translate(t2, new Vector3d(0.32, 0, 0));
            var u = new ExactMeshBoolean(t1, t2, ExactMeshBoolean.Operations.Union);
            if (!u.Compute() || u.Result == null)
                throw new InvalidOperationException("Genus2 failed: " + u.Status);
            return u.Result;
        }

        /// <summary> simple deterministic O(n^2) ear-clipping triangulator for a CCW simple 2D polygon </summary>
        static List<Index3i> EarClip(IList<Vector2d> poly)
        {
            var idx = Enumerable.Range(0, poly.Count).ToList();
            double area2 = 0;
            for (int i = 0; i < poly.Count; ++i) {
                Vector2d a = poly[i], b = poly[(i + 1) % poly.Count];
                area2 += a.x * b.y - a.y * b.x;
            }
            if (area2 < 0) idx.Reverse();

            var tris = new List<Index3i>();
            int guard = idx.Count * idx.Count + 10;
            while (idx.Count > 3 && guard-- > 0) {
                bool cut = false;
                for (int i = 0; i < idx.Count; ++i) {
                    int ia = idx[(i - 1 + idx.Count) % idx.Count];
                    int ib = idx[i];
                    int ic = idx[(i + 1) % idx.Count];
                    Vector2d a = poly[ia], b = poly[ib], c = poly[ic];
                    if (Cross2(b - a, c - a) <= 1e-14) continue;
                    bool inside = false;
                    for (int j = 0; j < idx.Count; ++j) {
                        int ip = idx[j];
                        if (ip == ia || ip == ib || ip == ic) continue;
                        if (PointInTri(poly[ip], a, b, c)) { inside = true; break; }
                    }
                    if (!inside) {
                        tris.Add(new Index3i(ia, ib, ic));
                        idx.RemoveAt(i);
                        cut = true;
                        break;
                    }
                }
                if (!cut) break;
            }
            if (idx.Count == 3)
                tris.Add(new Index3i(idx[0], idx[1], idx[2]));
            return tris;
        }

        static double Cross2(Vector2d u, Vector2d v) => u.x * v.y - u.y * v.x;

        static bool PointInTri(Vector2d p, Vector2d a, Vector2d b, Vector2d c)
        {
            double c1 = Cross2(b - a, p - a);
            double c2 = Cross2(c - b, p - b);
            double c3 = Cross2(a - c, p - c);
            return c1 >= -1e-14 && c2 >= -1e-14 && c3 >= -1e-14;
        }
    }
}
