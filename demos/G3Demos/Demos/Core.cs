using System.Diagnostics;
using System.Globalization;
using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary> one buffer set for the viewer (positions in single precision: only the drawing is single precision) </summary>
    public sealed class RenderMesh
    {
        // properties, lower case: System.Text.Json (the JS interop) serializes properties, not fields
        public float[] positions { get; set; }
        public int[] indices { get; set; }
        public float[] colors { get; set; }
        public float[] uvs { get; set; }
        public string color { get; set; } = "#5b8def";
        public double opacity { get; set; } = 1;
        public bool lines { get; set; }
        public bool edges { get; set; }
        public bool checkerboard { get; set; }
        public bool points { get; set; }
        public double pointSize { get; set; } = 0.025;

        public static float SafeFloat(double d) => (double.IsFinite(d) && Math.Abs(d) <= 1e30) ? (float)d : 0f;

        /// <summary> the triangles of m, positions divided by frameScale (so a 2^k scale does not move the camera) </summary>
        public static RenderMesh Of(DMesh3 m, string color, double opacity = 1, double frameScale = 1, bool edges = false)
        {
            var map = new int[m.MaxVertexID];
            var pos = new List<float>(m.VertexCount * 3);
            int n = 0;
            foreach (int vid in m.VertexIndices()) {
                map[vid] = n++;
                Vector3d v = m.GetVertex(vid) / frameScale;
                pos.Add(SafeFloat(v.x)); pos.Add(SafeFloat(v.y)); pos.Add(SafeFloat(v.z));
            }
            var idx = new List<int>(m.TriangleCount * 3);
            foreach (int tid in m.TriangleIndices()) {
                Index3i t = m.GetTriangle(tid);
                idx.Add(map[t.a]); idx.Add(map[t.b]); idx.Add(map[t.c]);
            }
            return new RenderMesh { positions = pos.ToArray(), indices = idx.ToArray(), color = color, opacity = opacity, edges = edges };
        }

        /// <summary> triangles of m colored per vertex (rgb in [0,1]) </summary>
        public static RenderMesh OfVertexColored(DMesh3 m, Func<int, (float r, float g, float b)> colorOf, double opacity = 1, double frameScale = 1, bool edges = false)
        {
            var map = new int[m.MaxVertexID];
            var pos = new List<float>(m.VertexCount * 3);
            var col = new List<float>(m.VertexCount * 3);
            int n = 0;
            foreach (int vid in m.VertexIndices()) {
                map[vid] = n++;
                Vector3d v = m.GetVertex(vid) / frameScale;
                pos.Add(SafeFloat(v.x)); pos.Add(SafeFloat(v.y)); pos.Add(SafeFloat(v.z));
                var (r, g, b) = colorOf(vid);
                col.Add(SafeFloat(r)); col.Add(SafeFloat(g)); col.Add(SafeFloat(b));
            }
            var idx = new List<int>(m.TriangleCount * 3);
            foreach (int tid in m.TriangleIndices()) {
                Index3i t = m.GetTriangle(tid);
                idx.Add(map[t.a]); idx.Add(map[t.b]); idx.Add(map[t.c]);
            }
            return new RenderMesh { positions = pos.ToArray(), indices = idx.ToArray(), colors = col.ToArray(), color = "#ffffff", opacity = opacity, edges = edges };
        }

        /// <summary> triangles of m colored per triangle (unwelded for sharp face colors) </summary>
        public static RenderMesh OfFaceColored(DMesh3 m, Func<int, (float r, float g, float b)> colorOf, double opacity = 1, double frameScale = 1, bool edges = false)
        {
            var pos = new List<float>(m.TriangleCount * 9);
            var col = new List<float>(m.TriangleCount * 9);
            var idx = new List<int>(m.TriangleCount * 3);
            int n = 0;
            foreach (int tid in m.TriangleIndices()) {
                Index3i t = m.GetTriangle(tid);
                var (r, g, b) = colorOf(tid);
                foreach (int vid in new[] { t.a, t.b, t.c }) {
                    Vector3d v = m.GetVertex(vid) / frameScale;
                    pos.Add(SafeFloat(v.x)); pos.Add(SafeFloat(v.y)); pos.Add(SafeFloat(v.z));
                    col.Add(SafeFloat(r)); col.Add(SafeFloat(g)); col.Add(SafeFloat(b));
                    idx.Add(n++);
                }
            }
            return new RenderMesh { positions = pos.ToArray(), indices = idx.ToArray(), colors = col.ToArray(), color = "#ffffff", opacity = opacity, edges = edges };
        }

        /// <summary> triangles of m with vertex UVs (checkerboard texture in the viewer) </summary>
        public static RenderMesh OfUv(DMesh3 m, bool checkerboard = true, double frameScale = 1, bool edges = false)
        {
            var map = new int[m.MaxVertexID];
            var pos = new List<float>(m.VertexCount * 3);
            var uv = new List<float>(m.VertexCount * 2);
            int n = 0;
            bool hasUv = m.HasVertexUVs;
            foreach (int vid in m.VertexIndices()) {
                map[vid] = n++;
                Vector3d v = m.GetVertex(vid) / frameScale;
                pos.Add(SafeFloat(v.x)); pos.Add(SafeFloat(v.y)); pos.Add(SafeFloat(v.z));
                Vector2f t = hasUv ? m.GetVertexUV(vid) : new Vector2f(SafeFloat(v.x), SafeFloat(v.y));
                uv.Add(SafeFloat(t.x)); uv.Add(SafeFloat(t.y));
            }
            var idx = new List<int>(m.TriangleCount * 3);
            foreach (int tid in m.TriangleIndices()) {
                Index3i t = m.GetTriangle(tid);
                idx.Add(map[t.a]); idx.Add(map[t.b]); idx.Add(map[t.c]);
            }
            return new RenderMesh { positions = pos.ToArray(), indices = idx.ToArray(), uvs = uv.ToArray(), checkerboard = checkerboard, color = "#ffffff", edges = edges };
        }

        /// <summary> a DPolyMesh as triangulated fill plus true polygon edges (no triangulation diagonals) </summary>
        public static List<RenderMesh> OfPolyMesh(DPolyMesh pm, string fillColor, string edgeColor = "#1e293b", double frameScale = 1)
        {
            var outList = new List<RenderMesh>();
            int nv = pm.VertexCount;
            var pos = new List<float>(nv * 3);
            for (int vid = 0; vid < nv; ++vid) {
                Vector3d v = pm.GetVertex(vid) / frameScale;
                pos.Add(SafeFloat(v.x)); pos.Add(SafeFloat(v.y)); pos.Add(SafeFloat(v.z));
            }
            var idx = new List<int>();
            var edgePos = new List<float>();
            var seenEdges = new HashSet<long>();
            for (int fid = 0; fid < pm.FaceCount; ++fid) {
                int[] fv = pm.GetFace(fid);
                if (fv == null || fv.Length < 3) continue;
                for (int i = 1; i + 1 < fv.Length; ++i) {
                    idx.Add(fv[0]); idx.Add(fv[i]); idx.Add(fv[i + 1]);
                }
                for (int i = 0; i < fv.Length; ++i) {
                    int a = fv[i], b = fv[(i + 1) % fv.Length];
                    int lo = Math.Min(a, b), hi = Math.Max(a, b);
                    long key = (long)lo * Math.Max(1, nv) + hi;
                    if (!seenEdges.Add(key)) continue;
                    Vector3d va = pm.GetVertex(a) / frameScale, vb = pm.GetVertex(b) / frameScale;
                    edgePos.Add(SafeFloat(va.x)); edgePos.Add(SafeFloat(va.y)); edgePos.Add(SafeFloat(va.z));
                    edgePos.Add(SafeFloat(vb.x)); edgePos.Add(SafeFloat(vb.y)); edgePos.Add(SafeFloat(vb.z));
                }
            }
            outList.Add(new RenderMesh { positions = pos.ToArray(), indices = idx.ToArray(), color = fillColor, opacity = 1, edges = false });
            if (edgePos.Count > 0)
                outList.Add(new RenderMesh { positions = edgePos.ToArray(), indices = new int[0], color = edgeColor, lines = true });
            return outList;
        }

        /// <summary> line segments from pairs (a, b) </summary>
        public static RenderMesh Segments(IList<(Vector3d a, Vector3d b)> segs, string color, double frameScale = 1, double opacity = 1)
        {
            var pos = new List<float>(segs.Count * 6);
            foreach (var (a, b) in segs) {
                Vector3d pa = a / frameScale, pb = b / frameScale;
                pos.Add(SafeFloat(pa.x)); pos.Add(SafeFloat(pa.y)); pos.Add(SafeFloat(pa.z));
                pos.Add(SafeFloat(pb.x)); pos.Add(SafeFloat(pb.y)); pos.Add(SafeFloat(pb.z));
            }
            return new RenderMesh { positions = pos.ToArray(), indices = new int[0], color = color, lines = true, opacity = opacity };
        }

        /// <summary> polyline segments along a point sequence </summary>
        public static RenderMesh Polyline(IList<Vector3d> pts, string color, bool closed = false, double frameScale = 1)
        {
            var segs = new List<(Vector3d, Vector3d)>();
            for (int i = 0; i + 1 < pts.Count; ++i)
                segs.Add((pts[i], pts[i + 1]));
            if (closed && pts.Count > 2)
                segs.Add((pts[pts.Count - 1], pts[0]));
            return Segments(segs, color, frameScale);
        }

        /// <summary> point cloud rendered as GL points </summary>
        public static RenderMesh PointCloud(IList<Vector3d> pts, string color, double pointSize = 0.025, double frameScale = 1, Func<int, (float r, float g, float b)> colorOf = null)
        {
            var pos = new List<float>(pts.Count * 3);
            List<float> col = colorOf != null ? new List<float>(pts.Count * 3) : null;
            for (int i = 0; i < pts.Count; ++i) {
                Vector3d v = pts[i] / frameScale;
                pos.Add(SafeFloat(v.x)); pos.Add(SafeFloat(v.y)); pos.Add(SafeFloat(v.z));
                if (col != null) {
                    var (r, g, b) = colorOf(i);
                    col.Add(SafeFloat(r)); col.Add(SafeFloat(g)); col.Add(SafeFloat(b));
                }
            }
            return new RenderMesh {
                positions = pos.ToArray(), indices = new int[0], colors = col?.ToArray(),
                color = color, points = true, pointSize = pointSize
            };
        }

        /// <summary> the boundary edges of m (open edges) as red line segments </summary>
        public static RenderMesh BoundaryEdges(DMesh3 m, double frameScale = 1)
        {
            var pos = new List<float>();
            foreach (int eid in m.BoundaryEdgeIndices()) {
                Index2i ev = m.GetEdgeV(eid);
                foreach (int vid in new[] { ev.a, ev.b }) {
                    Vector3d v = m.GetVertex(vid) / frameScale;
                    pos.Add(SafeFloat(v.x)); pos.Add(SafeFloat(v.y)); pos.Add(SafeFloat(v.z));
                }
            }
            return new RenderMesh { positions = pos.ToArray(), indices = new int[0], color = "#e11d48", lines = true };
        }
    }

    /// <summary> compact, perceptually clear color maps for vertex/face scalar fields </summary>
    public static class ColorMap
    {
        static readonly (float r, float g, float b)[] ViridisStops = {
            (0.267f, 0.005f, 0.329f),
            (0.230f, 0.322f, 0.546f),
            (0.128f, 0.566f, 0.551f),
            (0.369f, 0.789f, 0.383f),
            (0.993f, 0.906f, 0.144f)
        };

        static readonly (float r, float g, float b)[] CoolWarmStops = {
            (0.230f, 0.299f, 0.754f),
            (0.865f, 0.865f, 0.865f),
            (0.706f, 0.016f, 0.150f)
        };

        static (float r, float g, float b) Sample((float r, float g, float b)[] stops, double t)
        {
            if (double.IsNaN(t)) return (0.5f, 0.5f, 0.5f);
            double u = Math.Max(0, Math.Min(1, t)) * (stops.Length - 1);
            int i = Math.Min(stops.Length - 2, (int)Math.Floor(u));
            float f = (float)(u - i);
            var a = stops[i]; var b = stops[i + 1];
            return (a.r + (b.r - a.r) * f, a.g + (b.g - a.g) * f, a.b + (b.b - a.b) * f);
        }

        public static (float r, float g, float b) Viridis(double t) => Sample(ViridisStops, t);
        public static (float r, float g, float b) CoolWarm(double t) => Sample(CoolWarmStops, t);

        /// <summary> quality map: red (0) -> amber (0.35) -> green (0.75..1) </summary>
        public static (float r, float g, float b) Quality(double t)
        {
            double u = Math.Max(0, Math.Min(1, t));
            if (u < 0.5) {
                float f = (float)(u * 2);
                return (0.86f + 0.09f * f, 0.15f + 0.50f * f, 0.18f - 0.10f * f);
            } else {
                float f = (float)((u - 0.5) * 2);
                return (0.95f - 0.82f * f, 0.65f + 0.08f * f, 0.08f + 0.34f * f);
            }
        }
    }

    public enum RowState { Info, Good, Bad, Warn }

    public sealed class StatusRow
    {
        public string Name, Value;
        public RowState State;
        public StatusRow(string name, string value, RowState state = RowState.Info) { Name = name; Value = value; State = state; }
    }

    public sealed class StatusGroup
    {
        public string Title;
        public List<StatusRow> Rows = new List<StatusRow>();
        public StatusGroup(string title) { Title = title; }
        public StatusGroup Add(string name, string value, RowState state = RowState.Info) { Rows.Add(new StatusRow(name, value, state)); return this; }
        public StatusGroup Check(string name, bool ok, string okText = "yes", string badText = "NO") { Rows.Add(new StatusRow(name, ok ? okText : badText, ok ? RowState.Good : RowState.Bad)); return this; }
    }

    /// <summary> what a demo returns: what to draw, what to show, and a one-line verdict </summary>
    public sealed class DemoResult
    {
        public List<RenderMesh> Meshes = new List<RenderMesh>();
        public List<StatusGroup> Groups = new List<StatusGroup>();
        public string Headline = "";
        public RowState HeadlineState = RowState.Info;
        public string FitKey = "";
        public string FitMode = "3d";   // 3d | 2d
        /// <summary> optional legend text for scalar color maps </summary>
        public string ColorLegend = "";
        /// <summary> optional primary outputs for client-side file export </summary>
        public DMesh3 ExportMesh;
        public DPolyMesh ExportPolyMesh;
        public Func<string> ExportCustomFactory;
        public string ExportCustomName;
        /// <summary> a hash of the input coordinates (bit patterns), to tell a platform difference of the input from one of the operation </summary>
        public string InputHash = "";
        /// <summary> the same hash of the result mesh </summary>
        public string OutputHash = "";
    }

    /// <summary> the result checks the status panel shows for every mesh (the same checks a customer would run) </summary>
    public sealed class MeshCheck
    {
        public int Triangles, Vertices, BoundaryEdges, BowtieVertices, NonFiniteVertices, Components;
        public bool Closed, WindingClosed;
        public string NotCleanReasons = "";
        public double Volume, Area;
        public long Milliseconds;

        public bool Manifold => BowtieVertices == 0;
        public bool Finite => NonFiniteVertices == 0;
        public bool Clean => NotCleanReasons.Length == 0;

        public static MeshCheck Of(DMesh3 m, bool selfIntersections = true)
        {
            var sw = Stopwatch.StartNew();
            var c = new MeshCheck { Triangles = m.TriangleCount, Vertices = m.VertexCount };
            foreach (int vid in m.VertexIndices()) {
                Vector3d v = m.GetVertex(vid);
                if (!(double.IsFinite(v.x) && double.IsFinite(v.y) && double.IsFinite(v.z)))
                    c.NonFiniteVertices++;
                if (m.IsBowtieVertex(vid))
                    c.BowtieVertices++;
            }
            foreach (int eid in m.BoundaryEdgeIndices())
                c.BoundaryEdges++;
            c.Closed = m.IsClosed();
            c.WindingClosed = m.TriangleCount > 0 && ExactMeshBoolean.IsWindingClosed(m);
            var mcc = new MeshConnectedComponents(m);
            mcc.FindConnectedT();
            c.Components = mcc.Count;
            Vector2d va = MeshMeasurements.VolumeArea(m, m.TriangleIndices(), m.GetVertex);
            c.Volume = va.x; c.Area = va.y;
            c.NotCleanReasons = m.TriangleCount == 0 ? "empty" : MeshRobustRepair.NotCleanReasons(m, selfIntersections);
            c.Milliseconds = sw.ElapsedMilliseconds;
            return c;
        }

        public StatusGroup ToGroup(string title, double expectedVolume = double.NaN, double volumeTolerance = 1e-9)
        {
            var g = new StatusGroup(title);
            g.Add("triangles / vertices", $"{Triangles} / {Vertices}");
            g.Check("closed (no boundary edges)", Closed, "yes", $"NO ({BoundaryEdges} boundary edges)");
            g.Check("closed (winding, IsWindingClosed)", WindingClosed);
            g.Check("manifold vertices", Manifold, "yes", $"NO ({BowtieVertices} bowties)");
            g.Check("finite", Finite, "yes", $"NO ({NonFiniteVertices} vertices)");
            g.Add("components", Components.ToString());
            g.Check("NotCleanReasons", Clean, "\"\" (clean)", "\"" + NotCleanReasons + "\"");
            g.Add("volume / area", $"{F(Volume)} / {F(Area)}");
            if (!double.IsNaN(expectedVolume)) {
                double rel = Math.Abs(Volume - expectedVolume) / Math.Max(Math.Abs(expectedVolume), 1e-300);
                g.Add("expected volume", $"{F(expectedVolume)} (rel. error {rel:E2})",
                    rel <= volumeTolerance ? RowState.Good : rel <= Math.Max(1e-3, 10 * volumeTolerance) ? RowState.Warn : RowState.Bad);
            }
            g.Add("check time", $"{Milliseconds} ms");
            return g;
        }

        public static string F(double x) => x.ToString("G10", CultureInfo.InvariantCulture);
    }

    public static class Shapes
    {
        public static DMesh3 Box(Vector3d center, Vector3d halfExtents, int edgeVertices)
        {
            if (edgeVertices <= 2)
                return new TrivialBox3Generator() { Box = new Box3d(center, halfExtents) }.Generate().MakeDMesh();
            return new GridBox3Generator() { Box = new Box3d(center, halfExtents), EdgeVertices = edgeVertices }.Generate().MakeDMesh();
        }

        public static DMesh3 Sphere(Vector3d center, double radius, int edgeVertices)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = radius, EdgeVertices = edgeVertices }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, center);
            return m;
        }

        /// <summary>
        /// a point of the unit circle for u in [0, 1), from the rational parametrization ((1 - t^2), 2t) / (1 + t^2) per quarter
        /// (t in [0, 1)) and exact quarter turns: only + - * /, so the bits are the same on every platform. Math.Sin / Math.Cos
        /// are not (they differ between native .NET and the browser, docs/research/DOGFOODING_DEMOS_2026-11.md finding 16).
        /// Not uniform in angle (d angle / dt = 2 / (1 + t^2): 2:1 between the start and the end of each quarter), which does not matter here
        /// </summary>
        public static Vector2d Circle(double u)
        {
            double q = (u - Math.Floor(u)) * 4;
            int k = (int)Math.Floor(q);
            double t = q - k, d = 1 + t * t;
            double x = (1 - t * t) / d, y = 2 * t / d;
            switch (k & 3) {
                case 1: return new Vector2d(-y, x);
                case 2: return new Vector2d(-x, -y);
                case 3: return new Vector2d(y, -x);
                default: return new Vector2d(x, y);
            }
        }

        public static DMesh3 Torus(double major, double minor, int nu, int nv)
        {
            var m = new DMesh3();
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    Vector2d cu = Circle((double)i / nu), cv = Circle((double)j / nv);
                    double r = major + minor * cv.x;
                    m.AppendVertex(new Vector3d(r * cu.x, minor * cv.y, r * cu.y));
                }
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    int a = i * nv + j, b = ((i + 1) % nu) * nv + j, c = ((i + 1) % nu) * nv + (j + 1) % nv, d = i * nv + (j + 1) % nv;
                    m.AppendTriangle(a, c, b);
                    m.AppendTriangle(a, d, c);
                }
            if (MeshMeasurements.VolumeArea(m, m.TriangleIndices(), m.GetVertex).x < 0)
                m.ReverseOrientation();
            return m;
        }

        public static void Transform(DMesh3 m, Func<Vector3d, Vector3d> f)
        {
            foreach (int vid in m.VertexIndices())
                m.SetVertex(vid, f(m.GetVertex(vid)));
        }

        /// <summary> FNV-1a over the bit patterns of the vertex coordinates of the given meshes </summary>
        public static string Hash(params DMesh3[] meshes)
        {
            ulong h = 14695981039346656037UL;
            foreach (DMesh3 m in meshes)
                foreach (int vid in m.VertexIndices()) {
                    Vector3d v = m.GetVertex(vid);
                    foreach (double d in new[] { v.x, v.y, v.z }) {
                        h ^= (ulong)BitConverter.DoubleToInt64Bits(d);
                        h *= 1099511628211UL;
                    }
                }
            return h.ToString("x16");
        }

        public static double Volume(DMesh3 m) => MeshMeasurements.VolumeArea(m, m.TriangleIndices(), m.GetVertex).x;
    }
}
