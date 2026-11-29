// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using g3;

namespace g3cli
{
    /// <summary> Reading and writing mesh files, with failures as CommandException result codes. </summary>
    public static class MeshFiles
    {
        public static readonly string[] ReadFormats = { "stl", "obj", "off", "ply", "3mf", "gltf", "glb", "g3mesh" };
        public static readonly string[] WriteFormats = { "stl", "obj", "off", "ply", "3mf", "gltf", "glb", "g3mesh" };

        static string Extension(string path)
        {
            string ext = Path.GetExtension(path ?? "");
            return ext.Length > 1 ? ext.Substring(1).ToLowerInvariant() : "";
        }

        /// <summary> Fails with unknown_format unless the extension of path can be written. </summary>
        public static void CheckWritable(string path)
        {
            if (WriteFormats.Contains(Extension(path)) == false)
                throw new CommandException(ResultCodes.UnknownFormat,
                    $"cannot write '{path}': supported output formats are {string.Join(", ", WriteFormats)}");
        }

        /// <summary>
        /// Reads all meshes of the file into one mesh. Fails with read_error, unknown_format or (no
        /// triangles) empty_mesh. Reader warnings are added to warnings.
        /// </summary>
        public static DMesh3 Read(string path, List<string> warnings, bool allowEmpty = false)
        {
            string ext = Extension(path);
            if (ReadFormats.Contains(ext) == false)
                throw new CommandException(ResultCodes.UnknownFormat,
                    $"cannot read '{path}': supported input formats are {string.Join(", ", ReadFormats)}");
            if (File.Exists(path) == false)
                throw new CommandException(ResultCodes.ReadError, $"file not found: {path}");

            var builder = new DMesh3Builder();
            var reader = new StandardMeshReader() { MeshBuilder = builder };
            reader.warningEvent += (message, extra) => warnings?.Add(message);
            IOReadResult result = reader.Read(path, ReadOptions.Defaults);
            if (result.code == IOCode.UnknownFormatError || result.code == IOCode.FormatNotSupportedError)
                throw new CommandException(ResultCodes.UnknownFormat, $"cannot read '{path}': {result.message}");
            if (result.code != IOCode.Ok)
                throw new CommandException(ResultCodes.ReadError, $"cannot read '{path}': {result.code}: {result.message}");

            DMesh3 mesh;
            if (builder.Meshes.Count == 1) {
                mesh = builder.Meshes[0];
            } else {
                mesh = new DMesh3();
                var editor = new MeshEditor(mesh);
                foreach (DMesh3 m in builder.Meshes)
                    editor.AppendMesh(m);
            }
            if (mesh.TriangleCount == 0 && allowEmpty == false)
                throw new CommandException(ResultCodes.EmptyMesh, $"'{path}' contains no triangles");
            return mesh;
        }

        /// <summary> formats that store per-vertex UVs </summary>
        public static readonly string[] UVFormats = { "obj", "ply", "gltf", "glb", "g3mesh" };

        public static bool StoresUVs(string path) => UVFormats.Contains(Extension(path));

        /// <summary>
        /// Writes the mesh (compacted), with its vertex UVs if uvs and its triangle groups if groups (OBJ: 'g' lines);
        /// fails with unknown_format or write_error. Binary STL stores float32: after the write the float32 rounding of the
        /// vertices is checked (<see cref="CheckFloat32Stl"/>); a loss is added to warnings, a destroyed result fails with
        /// operation_failed (the file stays on disk).
        /// </summary>
        public static void Write(string path, DMesh3 mesh, bool binary = true, bool uvs = false, bool groups = false, List<string> warnings = null)
        {
            CheckWritable(path);
            DMesh3 compact = mesh.IsCompact ? mesh : new DMesh3(mesh, true);
            WriteOptions options = WriteOptions.Defaults;
            options.bWriteBinary = binary;
            options.bPerVertexUVs = uvs;
            options.bWriteGroups = groups && mesh.HasTriangleGroups;
            IOWriteResult result;
            try {
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (Directory.Exists(dir) == false)
                    throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': directory does not exist");
                result = StandardMeshWriter.WriteMesh(path, compact, options);
            } catch (CommandException) {
                throw;
            } catch (Exception e) {
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': {e.Message}");
            }
            if (result.code != IOCode.Ok)
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': {result.code}: {result.message}");

            if (binary && Extension(path) == "stl") {
                string loss = CheckFloat32Stl(compact, out bool destroyed);
                if (loss != null) {
                    string text = $"'{path}': {loss}; binary STL stores float32 coordinates, write a double format (--binary=false for ASCII STL, or obj, ply, off, g3mesh) to keep the result";
                    if (destroyed)
                        throw new CommandException(ResultCodes.OperationFailed, "the written " + text);
                    warnings?.Add("the written " + text);
                }
            }
        }

        /// <summary> relative change of the area or the volume above which the float32 rounding of a binary STL is reported </summary>
        public const double Float32LossTolerance = 1e-4;

        /// <summary>
        /// What reading back a binary STL of the mesh would give: every vertex rounded to float32. Returns null if the
        /// rounding loses nothing noteworthy, else a description (triangles with two equal corners, which the reader drops, relative change of the
        /// area and the volume, coordinates out of the float32 range). destroyed: no triangle with area is left (or a
        /// coordinate is out of range), the file reads back empty or invalid.
        /// </summary>
        public static string CheckFloat32Stl(DMesh3 mesh, out bool destroyed)
        {
            destroyed = false;
            if (mesh.TriangleCount == 0)
                return null;
            AxisAlignedBox3d bounds = mesh.GetBounds();
            Vector3d c = bounds.Center;
            double areaD = 0, areaF = 0, volD = 0, volF = 0;
            int collapsed = 0, outOfRange = 0, total = 0;
            foreach (int tid in mesh.TriangleIndices()) {
                Index3i t = mesh.GetTriangle(tid);
                Vector3d a = mesh.GetVertex(t.a), b = mesh.GetVertex(t.b), d = mesh.GetVertex(t.c);
                Vector3d fa = ToFloat32(a), fb = ToFloat32(b), fd = ToFloat32(d);
                total++;
                if (IsFinite(fa) == false || IsFinite(fb) == false || IsFinite(fd) == false) {
                    outOfRange++;
                    continue;
                }
                Vector3d nD = (b - a).Cross(d - a), nF = (fb - fa).Cross(fd - fa);
                areaD += 0.5 * nD.Length;
                double lenF = 0.5 * nF.Length;
                areaF += lenF;
                if (fa == fb || fb == fd || fa == fd)
                    collapsed++;
                volD += (a - c).Dot((b - c).Cross(d - c)) / 6.0;
                volF += (fa - c).Dot((fb - c).Cross(fd - c)) / 6.0;
            }
            var parts = new List<string>();
            if (outOfRange > 0) {
                parts.Add($"{outOfRange} of {total} triangles have a coordinate outside the float32 range");
                destroyed = true;
            }
            if (collapsed > 0) {
                parts.Add($"{collapsed} of {total} triangles collapse (two corners become equal) and are lost when the file is read");
                if (collapsed + outOfRange == total)
                    destroyed = true;
            }
            if (areaD > 0 && Math.Abs(areaF - areaD) > Float32LossTolerance * areaD)
                parts.Add($"the surface area changes by {(areaF - areaD) / areaD:P2}");
            double diag = bounds.DiagonalLength;
            if (Math.Abs(volD) > 1e-6 * diag * diag * diag && Math.Abs(volF - volD) > Float32LossTolerance * Math.Abs(volD))
                parts.Add($"the volume changes by {(volF - volD) / volD:P2}");
            return parts.Count == 0 ? null : "float32 rounding of the coordinates: " + string.Join(", ", parts);
        }

        static Vector3d ToFloat32(Vector3d v) => new Vector3d((float)v.x, (float)v.y, (float)v.z);

        static bool IsFinite(Vector3d v) => double.IsNaN(v.x + v.y + v.z) == false && double.IsInfinity(v.x + v.y + v.z) == false;
    }
}
