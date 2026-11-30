// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using g3;

namespace g3cli
{
    /// <summary>
    /// boolean --volume-gradient: the gradient of the volume of the exact result with respect to every input vertex
    /// (BooleanVolumeGradient), written as .csv (one row per vertex) or .json (everything), with the volume, its bound and the
    /// contact regions (kinks of the volume) in the command's result.
    /// </summary>
    public static partial class Commands
    {
        static Param VolumeGradientParam() =>
            new Param("volume_gradient", ParamType.String, "also write the gradient of the volume of the exact result (before rounding) with respect to " +
                "every input vertex (BooleanVolumeGradient; turns on ExactMeshBoolean.RetainClassification) to this .csv (mesh, vertex, x, y, z, gx, gy, gz, " +
                "bx, by, bz: the entry and its error bound per component; vertex ids 0-based in the order of the mesh as read) or .json file (the same " +
                "per vertex, plus volume, volume_bound and the contacts); the result gets volume_gradient with the volume, its bound and the contacts " +
                "(flush faces where the volume has a kink: the gradient is the realized branch, each alternative the change to another one). " +
                "Every input must be closed (fails with operation_failed otherwise)");

        /// <summary> the format of the volume_gradient path (csv or json), checked before the boolean runs </summary>
        static string VolumeGradientFormat(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".csv" && ext != ".json")
                throw new CommandException(ResultCodes.UnknownFormat, $"cannot write '{path}': the volume gradient is written as .csv or .json");
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (Directory.Exists(dir) == false)
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': directory does not exist");
            if (Directory.Exists(path))
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': it is a directory");
            return ext.Substring(1);
        }

        /// <summary>
        /// computes the gradient of op (computed with RetainClassification) and writes it to a new temporary file next to path
        /// (temp; WriteMeshAndGradient moves it into place after the mesh is written, or removes it); returns the result's summary
        /// </summary>
        static JsonObject VolumeGradient(ExactMeshBoolean op, List<DMesh3> meshes, string path, string format, out string temp)
        {
            var g = new BooleanVolumeGradient(op);
            if (g.Compute() == false)
                throw new CommandException(ResultCodes.OperationFailed, "volume gradient failed: " + g.Error,
                    new JsonObject() { ["volume_gradient_error"] = g.Error, ["boolean"] = BooleanInfo(op) });
            JsonArray contacts = ContactsJson(g);
            int rows = 0;
            // (a name of its own, created new: an existing file is never overwritten or removed)
            temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "." + Path.GetFileName(path) + "." + Path.GetRandomFileName() + ".g3tmp");
            // ("R" round-trips on .NET Core 3.0 and later, which g3cli targets)
            string R(double d) => d.ToString("R", CultureInfo.InvariantCulture);
            try {
                using (var w = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write), new System.Text.UTF8Encoding(false))) {
                    if (format == "csv")
                        w.Write("mesh,vertex,x,y,z,gx,gy,gz,bx,by,bz\n");
                    else
                        w.Write("{\"volume\":" + R(g.Volume) + ",\"volume_bound\":" + R(g.VolumeBound) + ",\"contacts\":" + contacts.ToJsonString() + ",\"vertices\":[");
                    for (int m = 0; m < meshes.Count; ++m)
                        foreach (int v in meshes[m].VertexIndices()) {
                            Vector3d p = meshes[m].GetVertex(v);
                            Vector3d d = v < g.Gradient[m].Length ? g.Gradient[m][v] : Vector3d.Zero;
                            Vector3d b = v < g.Gradient[m].Length ? g.GradientBound[m][v] : Vector3d.Zero;
                            if (format == "csv")
                                w.Write($"{m},{v},{R(p.x)},{R(p.y)},{R(p.z)},{R(d.x)},{R(d.y)},{R(d.z)},{R(b.x)},{R(b.y)},{R(b.z)}\n");
                            else {
                                var e = new JsonObject() { ["mesh"] = m, ["vertex"] = v, ["position"] = MeshReport.Vec(p),
                                    ["gradient"] = MeshReport.Vec(d), ["bound"] = MeshReport.Vec(b) };
                                w.Write(rows == 0 ? "\n" : ",\n");
                                w.Write(e.ToJsonString());
                            }
                            rows++;
                        }
                    if (format == "json")
                        w.Write("\n]}\n");
                }
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                TryDelete(temp);
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': {e.Message}");
            }
            return new JsonObject() {
                ["output"] = path, ["format"] = format, ["rows"] = rows,
                ["volume"] = MeshReport.Num(g.Volume), ["volume_bound"] = MeshReport.Num(g.VolumeBound),
                ["contacts"] = contacts,
            };
        }

        /// <summary>
        /// copies an existing target to a hidden backup next to it and leaves the target itself in place, so the write that
        /// follows goes through the original path (a symlink stays a symlink, permissions, ACLs and the file identity are
        /// kept, and a process killed in between leaves the old content at the target path)
        /// </summary>
        static string BackupIfExists(string target)
        {
            if (string.IsNullOrEmpty(target) || !File.Exists(target))
                return null;
            string backup = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)), "." + Path.GetFileName(target) + "." + Path.GetRandomFileName() + ".g3bak");
            File.Copy(target, backup, false);
            return backup;
        }

        /// <summary>
        /// puts the backup content back into the target in place (the target file keeps its identity) and removes the
        /// backup; without a backup the target is deleted. If the copy fails the backup stays on disk.
        /// </summary>
        static void RestoreOrDelete(string target, string backup)
        {
            if (backup != null) {
                try {
                    File.Copy(backup, target, true);
                    TryDelete(backup);
                } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            } else {
                TryDelete(target);
            }
        }

        /// <summary>
        /// writes the mesh to output and, with one or more gradient files, moves each temporary file into place.
        /// Pre-existing targets are backed up first and restored on failure so a failed write or move neither leaves
        /// partial new files nor destroys previously existing targets.
        /// </summary>
        internal static void WriteMeshAndGradient(string output, DMesh3 mesh, bool binary, string temp, string gradientPath,
            string momentsTemp = null, string momentsPath = null, List<string> warnings = null)
        {
            if (temp == null && momentsTemp == null) {
                MeshFiles.Write(output, mesh, binary, warnings: warnings);
                return;
            }
            string outBak = null, gradBak = null, momBak = null;
            bool backupDone = false, wroteOut = false, movedGrad = false, movedMom = false;
            try {
                outBak = BackupIfExists(output);
                backupDone = true;
                MeshFiles.Write(output, mesh, binary, warnings: warnings);
                wroteOut = true;
            } catch (Exception e) {
                if (temp != null) TryDelete(temp);
                if (momentsTemp != null) TryDelete(momentsTemp);
                if (outBak != null)
                    RestoreOrDelete(output, outBak);
                else if (backupDone && !Directory.Exists(output))
                    TryDelete(output);
                if (e is IOException || e is UnauthorizedAccessException)
                    throw new CommandException(ResultCodes.WriteError, $"cannot write '{output}': {e.Message}");
                throw;
            }
            try {
                if (temp != null) {
                    gradBak = BackupIfExists(gradientPath);
                    File.Move(temp, gradientPath, true);
                    movedGrad = true;
                }
                if (momentsTemp != null) {
                    momBak = BackupIfExists(momentsPath);
                    File.Move(momentsTemp, momentsPath, true);
                    movedMom = true;
                }
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                if (temp != null && !movedGrad) TryDelete(temp);
                if (momentsTemp != null && !movedMom) TryDelete(momentsTemp);
                if (movedMom || momBak != null) RestoreOrDelete(momentsPath, momBak);
                if (movedGrad || gradBak != null) RestoreOrDelete(gradientPath, gradBak);
                if (wroteOut || outBak != null) RestoreOrDelete(output, outBak);
                string badPath = (temp != null && !movedGrad) ? gradientPath : momentsPath;
                string action = outBak != null ? "was restored" : "was removed";
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{badPath}': {e.Message} ('{output}' {action})");
            }
            if (outBak != null) TryDelete(outBak);
            if (gradBak != null) TryDelete(gradBak);
            if (momBak != null) TryDelete(momBak);
        }

        static Param MomentsGradientParam() =>
            new Param("moments_gradient", ParamType.String, "also write volumetric moments (volume, first moment, center of mass, second moment, central second moment, " +
                "inertia tensor), per-mesh SE(3) rigid-body gradients about se3_pivot, flush contacts, and per-vertex gradients (BooleanVolumeGradient with ComputeFirstMoment " +
                "and ComputeSecondMoment; turns on ExactMeshBoolean.RetainClassification) to this .json file; every input must be closed (fails with operation_failed otherwise)");

        static Param Se3PivotParam() =>
            new Param("se3_pivot", ParamType.String, "pivot point 'x,y,z' for SE(3) rotation gradients in moments_gradient (default: '0,0,0')");

        static void CheckMomentsGradientPath(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".json")
                throw new CommandException(ResultCodes.UnknownFormat, $"cannot write '{path}': moments_gradient is written as .json");
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (Directory.Exists(dir) == false)
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': directory does not exist");
            if (Directory.Exists(path))
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': it is a directory");
        }

        static Vector3d ParseSe3Pivot(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return Vector3d.Zero;
            string[] parts = text.Split(',');
            if (parts.Length != 3
                || !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                || !double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double z)
                || double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y) || double.IsNaN(z) || double.IsInfinity(z))
                throw new CommandException(ResultCodes.InvalidArguments, $"invalid se3_pivot '{text}': expected three finite numbers 'x,y,z'");
            return new Vector3d(x, y, z);
        }

        static JsonObject SymJson(BooleanVolumeGradient.Symmetric3 s) => new JsonObject() {
            ["xx"] = MeshReport.Num(s.XX), ["yy"] = MeshReport.Num(s.YY), ["zz"] = MeshReport.Num(s.ZZ),
            ["xy"] = MeshReport.Num(s.XY), ["xz"] = MeshReport.Num(s.XZ), ["yz"] = MeshReport.Num(s.YZ),
        };

        static JsonObject RigidBodyJson(BooleanVolumeGradient.RigidBodyGradient r) => new JsonObject() {
            ["translation"] = MeshReport.Vec(r.Translation),
            ["rotation"] = MeshReport.Vec(r.Rotation),
            ["translation_bound"] = MeshReport.Vec(r.TranslationBound),
            ["rotation_bound"] = MeshReport.Vec(r.RotationBound),
        };

        static bool IsFiniteVec(Vector3d v)
            => double.IsFinite(v.x) && double.IsFinite(v.y) && double.IsFinite(v.z);

        static bool IsFiniteRigidBody(BooleanVolumeGradient.RigidBodyGradient r)
            => IsFiniteVec(r.Translation) && IsFiniteVec(r.Rotation)
            && IsFiniteVec(r.TranslationBound) && IsFiniteVec(r.RotationBound);

        static JsonObject MomentsGradient(ExactMeshBoolean op, List<DMesh3> meshes, string path, Vector3d pivot, out string temp)
        {
            var g = new BooleanVolumeGradient(op) {
                ComputeFirstMoment = true,
                ComputeSecondMoment = true
            };
            if (g.Compute() == false)
                throw new CommandException(ResultCodes.OperationFailed, "moments gradient failed: " + g.Error,
                    new JsonObject() { ["moments_gradient_error"] = g.Error, ["boolean"] = BooleanInfo(op) });

            JsonArray contacts = ContactsJson(g);
            var comGrads = new Vector3d[3][][];
            var comBounds = new Vector3d[3][][];
            for (int a = 0; a < 3; ++a)
                comGrads[a] = g.CenterOfMassGradient(a, out comBounds[a]);
            var inertiaGrads = new Vector3d[6][][];
            var inertiaBounds = new Vector3d[6][][];
            for (int c = 0; c < 6; ++c)
                inertiaGrads[c] = g.InertiaTensorGradient(c, out inertiaBounds[c]);

            bool expectFiniteCentral = IsFiniteVec(g.CenterOfMassBound);
            string[] symNames = { "xx", "yy", "zz", "xy", "xz", "yz" };
            string[] axisNames = { "x", "y", "z" };
            var se3Arr = new JsonArray();
            for (int m = 0; m < meshes.Count; ++m) {
                var volSe3 = BooleanVolumeGradient.PullbackSE3(g.Gradient[m], meshes[m], pivot, g.GradientBound[m]);
                bool se3Finite = IsFiniteRigidBody(volSe3);
                var m1Se3 = new JsonObject();
                var comSe3 = new JsonObject();
                for (int a = 0; a < 3; ++a) {
                    var rM1 = BooleanVolumeGradient.PullbackSE3(g.FirstMomentGradient[a][m], meshes[m], pivot, g.FirstMomentGradientBound[a][m]);
                    var rCom = BooleanVolumeGradient.PullbackSE3(comGrads[a][m], meshes[m], pivot, comBounds[a][m]);
                    se3Finite &= IsFiniteRigidBody(rM1);
                    if (expectFiniteCentral) se3Finite &= IsFiniteRigidBody(rCom);
                    m1Se3[axisNames[a]] = RigidBodyJson(rM1);
                    comSe3[axisNames[a]] = RigidBodyJson(rCom);
                }
                var m2Se3 = new JsonObject();
                var inSe3 = new JsonObject();
                for (int c = 0; c < 6; ++c) {
                    var rM2 = BooleanVolumeGradient.PullbackSE3(g.SecondMomentGradient[c][m], meshes[m], pivot, g.SecondMomentGradientBound[c][m]);
                    var rIn = BooleanVolumeGradient.PullbackSE3(inertiaGrads[c][m], meshes[m], pivot, inertiaBounds[c][m]);
                    se3Finite &= IsFiniteRigidBody(rM2);
                    if (expectFiniteCentral) se3Finite &= IsFiniteRigidBody(rIn);
                    m2Se3[symNames[c]] = RigidBodyJson(rM2);
                    inSe3[symNames[c]] = RigidBodyJson(rIn);
                }
                if (!se3Finite)
                    throw new CommandException(ResultCodes.OperationFailed, "moments gradient SE(3) pullback overflowed double range (check se3_pivot)",
                        new JsonObject() { ["moments_gradient_error"] = "SE(3) pullback overflowed double range", ["boolean"] = BooleanInfo(op) });
                se3Arr.Add(new JsonObject() {
                    ["mesh"] = m,
                    ["volume"] = RigidBodyJson(volSe3),
                    ["first_moment"] = m1Se3,
                    ["center_of_mass"] = comSe3,
                    ["second_moment"] = m2Se3,
                    ["inertia_tensor"] = inSe3,
                });
            }

            var header = new JsonObject() {
                ["se3_pivot"] = MeshReport.Vec(pivot),
                ["volume"] = MeshReport.Num(g.Volume),
                ["volume_bound"] = MeshReport.Num(g.VolumeBound),
                ["moment_origin"] = MeshReport.Vec(g.MomentOrigin),
                ["first_moment"] = MeshReport.Vec(g.FirstMoment),
                ["first_moment_bound"] = MeshReport.Vec(g.FirstMomentBound),
                ["center_of_mass"] = MeshReport.Vec(g.CenterOfMass),
                ["center_of_mass_bound"] = MeshReport.Vec(g.CenterOfMassBound),
                ["second_moment"] = SymJson(g.SecondMoment),
                ["second_moment_bound"] = SymJson(g.SecondMomentBound),
                ["central_second_moment"] = SymJson(g.CentralSecondMoment),
                ["central_second_moment_bound"] = SymJson(g.CentralSecondMomentBound),
                ["inertia_tensor"] = SymJson(g.InertiaTensor),
                ["inertia_tensor_bound"] = SymJson(g.InertiaTensorBound),
                ["se3_gradients"] = se3Arr,
                ["contacts"] = contacts,
            };

            int rows = 0;
            temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "." + Path.GetFileName(path) + "." + Path.GetRandomFileName() + ".g3tmp");
            try {
                using (var w = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write), new System.Text.UTF8Encoding(false))) {
                    string headJson = header.ToJsonString();
                    w.Write(headJson.Substring(0, headJson.Length - 1));
                    w.Write(",\"vertices\":[");
                    for (int m = 0; m < meshes.Count; ++m) {
                        foreach (int v in meshes[m].VertexIndices()) {
                            Vector3d p = meshes[m].GetVertex(v);
                            Vector3d dv = v < g.Gradient[m].Length ? g.Gradient[m][v] : Vector3d.Zero;
                            Vector3d bv = v < g.GradientBound[m].Length ? g.GradientBound[m][v] : Vector3d.Zero;
                            var dm1 = new JsonObject();
                            var bm1 = new JsonObject();
                            for (int a = 0; a < 3; ++a) {
                                dm1[axisNames[a]] = MeshReport.Vec(v < g.FirstMomentGradient[a][m].Length ? g.FirstMomentGradient[a][m][v] : Vector3d.Zero);
                                bm1[axisNames[a]] = MeshReport.Vec(v < g.FirstMomentGradientBound[a][m].Length ? g.FirstMomentGradientBound[a][m][v] : Vector3d.Zero);
                            }
                            var dm2 = new JsonObject();
                            var bm2 = new JsonObject();
                            for (int c = 0; c < 6; ++c) {
                                dm2[symNames[c]] = MeshReport.Vec(v < g.SecondMomentGradient[c][m].Length ? g.SecondMomentGradient[c][m][v] : Vector3d.Zero);
                                bm2[symNames[c]] = MeshReport.Vec(v < g.SecondMomentGradientBound[c][m].Length ? g.SecondMomentGradientBound[c][m][v] : Vector3d.Zero);
                            }
                            var entry = new JsonObject() {
                                ["mesh"] = m,
                                ["vertex"] = v,
                                ["position"] = MeshReport.Vec(p),
                                ["volume_gradient"] = MeshReport.Vec(dv),
                                ["volume_bound"] = MeshReport.Vec(bv),
                                ["first_moment_gradient"] = dm1,
                                ["first_moment_bound"] = bm1,
                                ["second_moment_gradient"] = dm2,
                                ["second_moment_bound"] = bm2,
                            };
                            w.Write(rows == 0 ? "\n" : ",\n");
                            w.Write(entry.ToJsonString());
                            rows++;
                        }
                    }
                    w.Write("\n]}\n");
                }
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                TryDelete(temp);
                throw new CommandException(ResultCodes.WriteError, $"cannot write '{path}': {e.Message}");
            }

            var summary = new JsonObject() {
                ["output"] = path,
                ["format"] = "json",
                ["rows"] = rows,
                ["se3_pivot"] = MeshReport.Vec(pivot),
                ["volume"] = MeshReport.Num(g.Volume),
                ["volume_bound"] = MeshReport.Num(g.VolumeBound),
                ["moment_origin"] = MeshReport.Vec(g.MomentOrigin),
                ["first_moment"] = MeshReport.Vec(g.FirstMoment),
                ["first_moment_bound"] = MeshReport.Vec(g.FirstMomentBound),
                ["center_of_mass"] = MeshReport.Vec(g.CenterOfMass),
                ["center_of_mass_bound"] = MeshReport.Vec(g.CenterOfMassBound),
                ["second_moment"] = SymJson(g.SecondMoment),
                ["second_moment_bound"] = SymJson(g.SecondMomentBound),
                ["central_second_moment"] = SymJson(g.CentralSecondMoment),
                ["central_second_moment_bound"] = SymJson(g.CentralSecondMomentBound),
                ["inertia_tensor"] = SymJson(g.InertiaTensor),
                ["inertia_tensor_bound"] = SymJson(g.InertiaTensorBound),
                ["se3_gradients"] = JsonNode.Parse(se3Arr.ToJsonString()),
                ["contacts"] = JsonNode.Parse(contacts.ToJsonString()),
            };
            return summary;
        }

        static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        /// <summary> the contact regions: meshes, sheets, area and per other branch its sparse change of the gradient </summary>
        static JsonArray ContactsJson(BooleanVolumeGradient g)
        {
            var a = new JsonArray();
            foreach (BooleanVolumeGradient.ContactRegion region in g.Contacts) {
                var alternatives = new JsonArray();
                foreach (BooleanVolumeGradient.GradientTerm[] branch in region.Alternatives)
                    alternatives.Add(new JsonArray(branch.Select(t => (JsonNode)new JsonObject() {
                        ["mesh"] = t.Mesh, ["vertex"] = t.Vertex, ["value"] = MeshReport.Vec(t.Value), ["bound"] = MeshReport.Vec(t.Bound),
                    }).ToArray()));
                a.Add(new JsonObject() {
                    ["meshes"] = new JsonArray(region.Meshes.Select(m => (JsonNode)m).ToArray()),
                    ["sheets"] = region.Sheets, ["area"] = MeshReport.Num(region.Area), ["alternatives"] = alternatives,
                });
            }
            return a;
        }
    }
}
