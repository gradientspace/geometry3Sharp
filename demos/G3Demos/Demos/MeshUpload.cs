using System.IO;
using System.Text;
using g3;

namespace G3Demos.Demos
{
    /// <summary>
    /// Client-side mesh upload &amp; export in WebAssembly memory: parses uploaded files through StandardMeshReader
    /// (Stream overload, zero filesystem or server storage) and writes results back via MemoryStream.
    /// </summary>
    public sealed class UploadedMesh
    {
        public const long MaxUploadBytes = 25L * 1024 * 1024;
        public const int LargeTriangleThreshold = 25000;
        public static readonly string AcceptAttribute = ".obj,.stl,.off,.ply,.3mf,.glb,.gltf,.xyz,.g3mesh";

        public string FileName = "";
        public string Format = "";
        public DMesh3 Mesh;
        public List<Vector3d> Points;
        public bool IsPointCloud;
        public int RawMeshCount;
        public AxisAlignedBox3d OriginalBounds;
        public Vector3d RecenterOffset;
        public bool Recentered;
        public List<string> Warnings = new List<string>();
        public string Error = "";

        public bool IsValid => string.IsNullOrEmpty(Error) && (Mesh != null || (Points != null && Points.Count > 0));
        public bool IsLarge => (Mesh != null && Mesh.TriangleCount > LargeTriangleThreshold) || (Points != null && Points.Count > LargeTriangleThreshold);

        public string Summary => !IsValid ? Error
            : IsPointCloud
                ? $"{FileName}: {Points.Count} points (point cloud){(Recentered ? ", recentered" : "")}"
                : $"{FileName}: {Mesh.TriangleCount} tris, {Mesh.VertexCount} verts{(RawMeshCount > 1 ? $" ({RawMeshCount} parts merged)" : "")}{(Recentered ? ", recentered" : "")}";

        public DMesh3 CloneMesh() => Mesh != null ? new DMesh3(Mesh) : null;
        public List<Vector3d> ClonePoints() => Points != null ? new List<Vector3d>(Points)
            : Mesh != null ? Mesh.VertexIndices().Select(Mesh.GetVertex).ToList() : null;

        public static UploadedMesh Parse(string fileName, byte[] bytes, bool recenter = false)
        {
            var u = new UploadedMesh { FileName = fileName ?? "upload" };
            if (bytes == null || bytes.Length == 0) {
                u.Error = "File is empty.";
                return u;
            }
            if (bytes.Length > MaxUploadBytes) {
                u.Error = $"File exceeds the {MaxUploadBytes / (1024 * 1024)} MB browser limit.";
                return u;
            }
            string ext = Path.GetExtension(u.FileName).TrimStart('.').ToLowerInvariant();
            if (string.IsNullOrEmpty(ext)) {
                u.Error = "File has no extension (expected obj, stl, off, ply, 3mf, glb, gltf, xyz, or g3mesh).";
                return u;
            }
            u.Format = ext;

            var builder = new DMesh3Builder();
            var reader = new StandardMeshReader { MeshBuilder = builder };
            reader.warningEvent += (msg, _) => { if (u.Warnings.Count < 8) u.Warnings.Add(msg); };
            if (!reader.SupportsFormat(ext)) {
                u.Error = $"Unsupported format '.{ext}'.";
                return u;
            }

            IOReadResult rr;
            using (var ms = new MemoryStream(bytes, writable: false)) {
                if (ext == "3mf") {
                    // Cap 3MF element expansion in 32-bit WebAssembly (default ThreeMFReader.MaxElements is 50M)
                    var tmf = new ThreeMFReader { MaxElements = 500_000 };
                    rr = tmf.Read(ms, ReadOptions.Defaults, builder);
                } else {
                    rr = reader.Read(ms, ext, ReadOptions.Defaults);
                }
            }

            if (rr.code != IOCode.Ok) {
                u.Error = $"Read failed ({rr.code}): {rr.message}";
                return u;
            }
            if (builder.Meshes.Count == 0) {
                u.Error = "File contained no meshes or vertices.";
                return u;
            }

            u.RawMeshCount = builder.Meshes.Count;
            DMesh3 combined = new DMesh3(builder.Meshes[0]);
            for (int i = 1; i < builder.Meshes.Count; ++i)
                new MeshEditor(combined).AppendMesh(builder.Meshes[i]);

            if (combined.VertexCount == 0) {
                u.Error = "Mesh has zero vertices.";
                return u;
            }
            foreach (int vid in combined.VertexIndices()) {
                Vector3d v = combined.GetVertex(vid);
                if (!(double.IsFinite(v.x) && double.IsFinite(v.y) && double.IsFinite(v.z))
                    || Math.Abs(v.x) > 1e30 || Math.Abs(v.y) > 1e30 || Math.Abs(v.z) > 1e30) {
                    u.Error = "Mesh contains non-finite or extreme (> 1e30) coordinates unsuitable for WebGL.";
                    return u;
                }
            }

            u.OriginalBounds = combined.GetBounds();
            if (recenter) {
                Vector3d c = u.OriginalBounds.Center;
                if (double.IsFinite(c.x) && double.IsFinite(c.y) && double.IsFinite(c.z)) {
                    MeshTransforms.Translate(combined, -c);
                    u.RecenterOffset = c;
                    u.Recentered = true;
                }
            }

            if (combined.TriangleCount == 0) {
                u.IsPointCloud = true;
                u.Points = combined.VertexIndices().Select(combined.GetVertex).ToList();
                u.Mesh = combined;
            } else {
                u.Mesh = combined;
            }
            return u;
        }

        public static (byte[] bytes, string mime, string fileName, string error) ExportMesh(DMesh3 mesh, string baseName, string ext)
        {
            if (mesh == null)
                return (null, null, null, "No mesh to export.");
            ext = ext.TrimStart('.').ToLowerInvariant();
            string name = $"{baseName}.{ext}";
            string mime = ext switch {
                "glb" => "model/gltf-binary",
                "stl" => "model/stl",
                "ply" => "application/octet-stream",
                _ => "text/plain"
            };
            WriteOptions opt = WriteOptions.Defaults;
            opt.bWriteBinary = ext is "stl" or "ply" or "glb";
            using var ms = new MemoryStream();
            var writer = new StandardMeshWriter {
                OpenStreamF = _ => ms,
                CloseStreamF = _ => { }
            };
            IOWriteResult res = writer.Write(name, new List<WriteMesh> { new WriteMesh(mesh) }, opt);
            if (res.code != IOCode.Ok)
                return (null, null, null, $"Write failed ({res.code}): {res.message}");
            return (ms.ToArray(), mime, name, null);
        }

        public static (byte[] bytes, string mime, string fileName, string error) ExportPolyMeshObj(DPolyMesh pm, string baseName)
        {
            if (pm == null)
                return (null, null, null, "No poly mesh to export.");
            using var sw = new StringWriter();
            IOWriteResult res = PolyMeshIO.WriteOBJ(sw, pm);
            if (res.code != IOCode.Ok)
                return (null, null, null, $"WriteOBJ failed ({res.code}): {res.message}");
            return (Encoding.UTF8.GetBytes(sw.ToString()), "text/plain", baseName + ".obj", null);
        }
    }
}
