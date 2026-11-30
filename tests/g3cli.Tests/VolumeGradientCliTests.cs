using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using g3;
using g3cli;
using static g3cli.Tests.TestMeshes;

namespace g3cli.Tests
{
    /// <summary> boolean --volume-gradient (BooleanVolumeGradient): the .csv and .json formats, the contacts, the defaults unchanged, the errors, MCP. </summary>
    public class VolumeGradientCliTests : IClassFixture<TestMeshes>
    {
        readonly TestMeshes m;
        public VolumeGradientCliTests(TestMeshes meshes) { m = meshes; }

        static double P(string s) => double.Parse(s, CultureInfo.InvariantCulture);

        /// <summary> the cube [-1,1]^3 moved by +2 in x: it touches the cube's +x face (a flush contact of area 4) </summary>
        string Touching()
        {
            string path = m.Path_("touching.obj");
            if (File.Exists(path) == false)
                Assert.Equal(IOCode.Ok, StandardMeshWriter.WriteMesh(path, CubeMesh(new Vector3d(2, 0, 0)), WriteOptions.Defaults).code);
            return path;
        }

        [Fact]
        public void Csv_OneRowPerInputVertex_SumsAreTheRigidMotionDerivatives()
        {
            // union of the cube and the cube shifted by +1 in x: V = 8 + 8 - 4; moving the shifted cube by +x grows V by its
            // cross-section 4 (the sum of the x entries of its vertices), moving the cube by +x shrinks it by 4
            string grad = m.Path_("union_gradient.csv");
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("union_g.stl"), "--op", "union", "--volume-gradient", grad, "--compact");
            Assert.Equal(0, exit);
            JsonNode vg = r["volume_gradient"];
            Assert.Equal(grad, S(vg["output"]));
            Assert.Equal("csv", S(vg["format"]));
            Assert.Equal(12.0, D(vg["volume"]), 12);
            Assert.InRange(D(vg["volume_bound"]), 0, 1e-12);
            Assert.Equal(4, vg["contacts"].AsArray().Count);         // the side faces y = +-1, z = +-1 overlap flush in 0 <= x <= 1

            string[] lines = File.ReadAllLines(grad);
            Assert.Equal("mesh,vertex,x,y,z,gx,gy,gz,bx,by,bz", lines[0]);
            string[][] rows = lines.Skip(1).Select(l => l.Split(',')).ToArray();
            Assert.Equal(16, rows.Length);
            Assert.Equal(16, I(vg["rows"]));
            Assert.All(rows, row => Assert.Equal(11, row.Length));
            Assert.Equal(new[] { 0, 1 }, rows.Select(row => int.Parse(row[0])).Distinct().ToArray());
            double sumA = rows.Where(row => row[0] == "0").Sum(row => P(row[5])), sumB = rows.Where(row => row[0] == "1").Sum(row => P(row[5]));
            Assert.Equal(-4.0, sumA, 12);
            Assert.Equal(4.0, sumB, 12);
            Assert.Equal(0.0, rows.Sum(row => P(row[6])), 12);       // no y motion changes V
            // the positions are those of the mesh as read, and every bound is a small nonnegative number
            DMesh3 b = StandardMeshReader.ReadMesh(m.Shifted);
            foreach (string[] row in rows.Where(row => row[0] == "1")) {
                Vector3d p = b.GetVertex(int.Parse(row[1]));
                Assert.Equal(p, new Vector3d(P(row[2]), P(row[3]), P(row[4])));
            }
            Assert.All(rows, row => Assert.All(row.Skip(8), x => Assert.InRange(P(x), 0, 1e-12)));
        }

        [Fact]
        public void Json_HasVerticesVolumeAndContactsWithAlternatives()
        {
            // the touching cubes: their union has a kink at the common face; the gradient is the realized (merged) branch, the
            // alternative the change to the separated one
            string grad = m.Path_("touching_gradient.json");
            var (exit, r) = Run("boolean", m.Cube, Touching(), m.Path_("touching_union.stl"), "--op", "union", "--volume-gradient", grad, "--compact");
            Assert.Equal(0, exit);
            JsonNode file = JsonNode.Parse(File.ReadAllText(grad));
            Assert.Equal(16, I(r["volume_gradient"]["rows"]));
            Assert.Equal("json", S(r["volume_gradient"]["format"]));
            Assert.Equal(16.0, D(file["volume"]), 12);
            Assert.Equal(D(r["volume_gradient"]["volume"]), D(file["volume"]));
            Assert.Equal(D(r["volume_gradient"]["volume_bound"]), D(file["volume_bound"]));
            Assert.Equal(r["volume_gradient"]["contacts"].ToJsonString(), file["contacts"].ToJsonString());
            JsonArray contacts = file["contacts"].AsArray();
            Assert.Single(contacts);
            Assert.Equal(new[] { 0, 1 }, contacts[0]["meshes"].AsArray().Select(I).ToArray());
            Assert.Equal(2, I(contacts[0]["sheets"]));
            Assert.Equal(4.0, D(contacts[0]["area"]), 12);
            JsonArray alternatives = contacts[0]["alternatives"].AsArray();
            Assert.NotEmpty(alternatives);
            foreach (JsonNode t in alternatives[0].AsArray()) {
                Assert.InRange(I(t["mesh"]), 0, 1);
                Assert.Equal(3, t["value"].AsArray().Count);
                Assert.Equal(3, t["bound"].AsArray().Count);
            }

            JsonArray vertices = file["vertices"].AsArray();
            Assert.Equal(16, vertices.Count);
            // dV/dt for the touching cube moving along x: the realized (merged) branch only moves its far face, +4 (the derivative
            // when it moves into the cube); the other branch, the gradient plus the alternative, is that of the separated cubes, 0
            double realized = vertices.Where(v => I(v["mesh"]) == 1).Sum(v => D(v["gradient"][0]));
            double other = realized + alternatives[0].AsArray().Where(t => I(t["mesh"]) == 1).Sum(t => D(t["value"][0]));
            Assert.Equal(4.0, realized, 12);
            Assert.Equal(0.0, other, 12);
            foreach (JsonNode v in vertices) {
                Assert.Equal(3, v["position"].AsArray().Count);
                Assert.Equal(3, v["gradient"].AsArray().Count);
                Assert.All(v["bound"].AsArray(), x => Assert.InRange(D(x), 0, 1e-12));
            }
        }

        [Fact]
        public void NAry_AtLeastTwo_RowsPerInputInOrder()
        {
            // inside at least 2 of cube, shifted and far: the overlap of the first two, V = 4; moving the shifted cube by +x
            // shrinks it by 4, moving the cube by +x grows it by 4, the far cube (disjoint) changes nothing
            string grad = m.Path_("at_least_gradient.csv");
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("at_least.stl"), "--op", "at_least", "--k", "2", "--more", m.Far,
                "--orientation", "area_majority", "--volume-gradient", grad, "--compact");
            Assert.Equal(0, exit);
            Assert.Equal(4.0, D(r["volume_gradient"]["volume"]), 12);
            string[][] rows = File.ReadAllLines(grad).Skip(1).Select(l => l.Split(',')).ToArray();
            Assert.Equal(24, rows.Length);
            Assert.Equal(new[] { 0, 1, 2 }, rows.Select(row => int.Parse(row[0])).Distinct().ToArray());
            double Sum(string mesh) => rows.Where(row => row[0] == mesh).Sum(row => P(row[5]));
            Assert.Equal(4.0, Sum("0"), 12);
            Assert.Equal(-4.0, Sum("1"), 12);
            Assert.Equal(0.0, Sum("2"), 12);
            DMesh3 far = StandardMeshReader.ReadMesh(m.Far);
            foreach (string[] row in rows.Where(row => row[0] == "2"))
                Assert.Equal(far.GetVertex(int.Parse(row[1])), new Vector3d(P(row[2]), P(row[3]), P(row[4])));
        }

        [Fact]
        public void FailedMeshWrite_LeavesNoGradientFile()
        {
            // the output path is a directory: the mesh cannot be written, so the gradient is not either
            string output = m.Path_("is_a_directory.stl"), grad = m.Path_("dir_gradient.csv");
            Directory.CreateDirectory(output);
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, output, "--op", "union", "--volume-gradient", grad, "--compact");
            Assert.NotEqual(0, exit);
            Assert.Equal("error", S(r["status"]));
            Assert.False(File.Exists(grad));
            Assert.Empty(Directory.GetFiles(m.Dir, "*.g3tmp"));
        }

        [Fact]
        public void DirectoryAsGradientPath_FailsBeforeTheBoolean()
        {
            string grad = m.Path_("grad_dir.csv"), output = m.Path_("grad_dir_union.stl");
            Directory.CreateDirectory(grad);
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, output, "--op", "union", "--volume-gradient", grad, "--compact");
            Assert.Equal(ResultCodes.WriteError, S(r["code"]));
            Assert.Equal(ResultCodes.ExitCode(ResultCodes.WriteError), exit);
            Assert.Contains("it is a directory", S(r["message"]));      // (the check up front, not a failed move after the boolean)
            Assert.False(File.Exists(output));
            Assert.Null(r["boolean"]);                          // (rejected before the boolean ran)
        }

        [Fact]
        public void FailedGradientMove_RemovesTheMesh()
        {
            // the move of the written gradient fails after the mesh was written (here: the target became a directory): neither
            // file is left, and the error says so
            string output = m.Path_("move_fail.stl"), grad = m.Path_("move_fail_dir.json"), temp = m.Path_(".move_fail.tmp.g3tmp");
            Directory.CreateDirectory(grad);
            File.WriteAllText(temp, "{}");
            var e = Assert.Throws<CommandException>(() => Commands.WriteMeshAndGradient(output, CubeMesh(Vector3d.Zero), true, temp, grad));
            Assert.Equal(ResultCodes.WriteError, e.Code);
            Assert.Contains("was removed", e.Message);
            Assert.False(File.Exists(output));
            Assert.False(File.Exists(temp));
            Assert.True(Directory.Exists(grad));

            // and the plain path: both written, the temporary file gone
            string ok = m.Path_("move_ok.json");
            File.WriteAllText(temp, "{}");
            Commands.WriteMeshAndGradient(output, CubeMesh(Vector3d.Zero), true, temp, ok);
            Assert.True(File.Exists(output));
            Assert.Equal("{}", File.ReadAllText(ok));
            Assert.False(File.Exists(temp));
        }

        [Fact]
        public void ExistingOutput_IsWrittenThroughInPlace_AndRestoredInPlace()
        {
            // master writes the mesh through the output path; the backup the gradient files need must not change the file's
            // identity: a symlinked output stays a symlink (here), else (no symlink privilege, eg Windows CI) the creation time stays
            string real = m.Path_("inplace_real.obj"), output = m.Path_("inplace_link.obj"), grad = m.Path_("inplace_grad.json"), temp = m.Path_(".inplace.tmp.g3tmp");
            File.WriteAllText(real, "OLD_MESH");
            bool linked = false;
            try { File.CreateSymbolicLink(output, real); linked = true; } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PlatformNotSupportedException) { }
            DateTime stamp = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            if (linked == false) {
                if (OperatingSystem.IsWindows() == false)
                    return; // no symlink and no reliable creation time: nothing to check here
                output = real;
                File.SetCreationTimeUtc(output, stamp);
            }
            void CheckIdentity()
            {
                if (linked)
                    Assert.NotNull(new FileInfo(output).LinkTarget);
                else
                    Assert.Equal(stamp, File.GetCreationTimeUtc(output));
            }

            // 1. failed gradient move: the old mesh is back in the same file
            string dirGrad = m.Path_("inplace_dir.json");
            Directory.CreateDirectory(dirGrad);
            File.WriteAllText(temp, "{}");
            var e1 = Assert.Throws<CommandException>(() => Commands.WriteMeshAndGradient(output, CubeMesh(Vector3d.Zero), true, temp, dirGrad));
            Assert.Contains("was restored", e1.Message);
            Assert.Equal("OLD_MESH", File.ReadAllText(real));
            CheckIdentity();

            // 2. success: the new mesh went through the same path, no backup is left
            File.WriteAllText(temp, "{}");
            Commands.WriteMeshAndGradient(output, CubeMesh(Vector3d.Zero), true, temp, grad);
            Assert.NotEqual("OLD_MESH", File.ReadAllText(real));
            Assert.True(new FileInfo(real).Length > 0);
            CheckIdentity();
            Assert.Empty(Directory.GetFiles(m.Dir, "*.g3bak"));
        }

        [Fact]
        public void ExistingTempLikeFile_IsNotTouched()
        {
            // the temporary file has a name of its own: a file named like the old path + ".g3tmp" survives
            string grad = m.Path_("keep.csv"), other = grad + ".g3tmp";
            File.WriteAllText(other, "mine");
            var (exit, _) = Run("boolean", m.Cube, m.Shifted, m.Path_("keep.stl"), "--op", "union", "--volume-gradient", grad, "--compact");
            Assert.Equal(0, exit);
            Assert.Equal("mine", File.ReadAllText(other));
            Assert.True(File.Exists(grad));
            File.Delete(other);
        }

        [Fact]
        public void WithoutTheOption_TheResultIsUnchanged()
        {
            string plain = m.Path_("plain_union.stl"), withGradient = m.Path_("gradient_union.stl");
            var (e0, r0) = Run("boolean", m.Cube, m.Shifted, plain, "--op", "union", "--compact");
            var (e1, r1) = Run("boolean", m.Cube, m.Shifted, withGradient, "--op", "union", "--volume-gradient", m.Path_("g.json"), "--compact");
            Assert.Equal(0, e0);
            Assert.Equal(0, e1);
            Assert.Null(r0["volume_gradient"]);
            Assert.NotNull(r1["volume_gradient"]);
            Assert.Equal(File.ReadAllBytes(plain), File.ReadAllBytes(withGradient));     // RetainClassification does not change the result
            Assert.Equal(r0["mesh"].ToJsonString(), r1["mesh"].ToJsonString());
            Assert.Equal(r0["boolean"].ToJsonString(), r1["boolean"].ToJsonString());
        }

        [Fact]
        public void OpenInput_FailsAndWritesNothing()
        {
            // --allow-open lets the boolean run; the volume of an open result is not defined, so the gradient fails
            string grad = m.Path_("open_gradient.csv"), output = m.Path_("open_union.stl");
            var (exit, r) = Run("boolean", m.Cube, m.Open, output, "--op", "union", "--allow-open", "--volume-gradient", grad, "--compact");
            Assert.Equal(ResultCodes.ExitCode(ResultCodes.OperationFailed), exit);
            Assert.Equal(ResultCodes.OperationFailed, S(r["code"]));
            Assert.Contains("not closed", S(r["message"]));
            Assert.Contains("not closed", S(r["volume_gradient_error"]));
            Assert.False(File.Exists(grad));
            Assert.False(File.Exists(output));
            Assert.Empty(Directory.GetFiles(m.Dir, "*.g3tmp"));
        }

        [Fact]
        public void UnknownFormatAndMissingDirectory_FailBeforeTheBoolean()
        {
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("x.stl"), "--op", "union", "--volume-gradient", m.Path_("g.txt"), "--compact");
            Assert.Equal(ResultCodes.UnknownFormat, S(r["code"]));
            Assert.Equal(ResultCodes.ExitCode(ResultCodes.UnknownFormat), exit);
            (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("x.stl"), "--op", "union", "--volume-gradient", Path.Combine(m.Dir, "missing", "g.csv"), "--compact");
            Assert.Equal(ResultCodes.WriteError, S(r["code"]));
            Assert.False(File.Exists(m.Path_("x.stl")));
        }

        [Fact]
        public void Mcp_BooleanTakesVolumeGradient()
        {
            var server = new McpServer(TextReader.Null, TextWriter.Null);
            JsonNode list = server.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}");
            JsonNode boolean = list["result"]["tools"].AsArray().First(t => S(t["name"]) == "boolean");
            Assert.Equal("string", S(boolean["inputSchema"]["properties"]["volume_gradient"]["type"]));
            Assert.DoesNotContain("volume_gradient", boolean["inputSchema"]["required"].AsArray().Select(S));

            string grad = m.Path_("mcp_gradient.json");
            var call = new JsonObject() { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call", ["params"] = new JsonObject() {
                ["name"] = "boolean", ["arguments"] = new JsonObject() { ["a"] = m.Cube, ["b"] = m.Shifted, ["output"] = m.Path_("mcp_union.stl"),
                    ["op"] = "union", ["volume_gradient"] = grad } } };
            JsonNode res = server.Handle(call.ToJsonString());
            Assert.False(B(res["result"]["isError"]));
            Assert.Equal(12.0, D(res["result"]["structuredContent"]["volume_gradient"]["volume"]), 12);
            Assert.Equal(16, JsonNode.Parse(File.ReadAllText(grad))["vertices"].AsArray().Count);
        }

        [Fact]
        public void MomentsGradient_JsonSchema_MomentsAndSe3PivotAreExact()
        {
            // Union of [-1,1]^3 and [0,2]x[-1,1]^2 is [-1,2]x[-1,1]^2:
            // V = 12, CoM = (0.5, 0, 0), M1 = (6, 0, 0)
            // M2_cm: dx=3, dy=2, dz=2 -> M2_cm_xx = 12 * 3^2 / 12 = 9, M2_cm_yy = 12 * 2^2 / 12 = 4, M2_cm_zz = 4
            // Inertia: I_xx = 4 + 4 = 8, I_yy = 9 + 4 = 13, I_zz = 9 + 4 = 13, off-diagonals = 0
            // With off-axis pivot (1, 2, 0):
            //   mesh 0 moving face x=-1 (centroid (-1,0,0)), sum g = (-4,0,0) -> r x g = (-2,-2,0) x (-4,0,0) = (0,0,-8)
            //   mesh 1 moving face x=+2 (centroid (2,0,0)),  sum g = (+4,0,0) -> r x g = (1,-2,0)  x (+4,0,0) = (0,0,+8)
            string mom = m.Path_("union_moments.json");
            string outMesh = m.Path_("union_mom.stl");
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union",
                "--moments-gradient", mom, "--se3-pivot", "1.0, 2.0, 0.0", "--compact");
            Assert.Equal(0, exit);
            JsonNode mg = r["moments_gradient"];
            Assert.NotNull(mg);
            Assert.Equal(mom, S(mg["output"]));
            Assert.Equal("json", S(mg["format"]));
            Assert.Equal(16, I(mg["rows"]));
            Assert.Equal(12.0, D(mg["volume"]), 12);
            Assert.Equal(6.0, D(mg["first_moment"][0]), 12);
            Assert.Equal(0.5, D(mg["center_of_mass"][0]), 12);
            Assert.Equal(0.0, D(mg["center_of_mass"][1]), 12);
            Assert.Equal(9.0, D(mg["central_second_moment"]["xx"]), 12);
            Assert.Equal(4.0, D(mg["central_second_moment"]["yy"]), 12);
            Assert.Equal(8.0, D(mg["inertia_tensor"]["xx"]), 12);
            Assert.Equal(13.0, D(mg["inertia_tensor"]["yy"]), 12);
            Assert.Equal(13.0, D(mg["inertia_tensor"]["zz"]), 12);
            Assert.Equal(0.0, D(mg["inertia_tensor"]["xy"]), 12);
            Assert.Equal(1.0, D(mg["se3_pivot"][0]), 12);
            Assert.Equal(2.0, D(mg["se3_pivot"][1]), 12);
            Assert.InRange(D(mg["volume_bound"]), 0, 1e-12);
            Assert.All(mg["center_of_mass_bound"].AsArray(), x => Assert.InRange(D(x), 0, 1e-12));
            Assert.InRange(D(mg["inertia_tensor_bound"]["xx"]), 0, 1e-12);

            JsonNode file = JsonNode.Parse(File.ReadAllText(mom));
            Assert.Equal(16, file["vertices"].AsArray().Count);
            Assert.Equal(2, file["se3_gradients"].AsArray().Count);
            // Translation AND off-axis rotation torque (verifies --se3-pivot is actually passed to PullbackSE3)
            Assert.Equal(-4.0, D(file["se3_gradients"][0]["volume"]["translation"][0]), 12);
            Assert.Equal(4.0, D(file["se3_gradients"][1]["volume"]["translation"][0]), 12);
            Assert.Equal(-8.0, D(file["se3_gradients"][0]["volume"]["rotation"][2]), 12);
            Assert.Equal(8.0, D(file["se3_gradients"][1]["volume"]["rotation"][2]), 12);
            Assert.All(file["se3_gradients"][0]["volume"]["rotation_bound"].AsArray(), x => Assert.InRange(D(x), 0, 1e-12));
            Assert.All(file["se3_gradients"][1]["volume"]["rotation_bound"].AsArray(), x => Assert.InRange(D(x), 0, 1e-12));
            // Every vertex entry carries volume, first_moment (x,y,z), and second_moment (xx..yz) gradients AND certified bounds
            JsonNode v0 = file["vertices"][0];
            Assert.Equal(3, v0["volume_gradient"].AsArray().Count);
            Assert.Equal(3, v0["volume_bound"].AsArray().Count);
            Assert.Equal(3, v0["first_moment_gradient"]["x"].AsArray().Count);
            Assert.Equal(3, v0["first_moment_bound"]["x"].AsArray().Count);
            Assert.All(v0["first_moment_bound"]["x"].AsArray(), x => Assert.InRange(D(x), 0, 1e-12));
            Assert.Equal(3, v0["second_moment_gradient"]["xy"].AsArray().Count);
            Assert.Equal(3, v0["second_moment_bound"]["xy"].AsArray().Count);
            Assert.All(v0["second_moment_bound"]["xy"].AsArray(), x => Assert.InRange(D(x), 0, 1e-12));

            // Simultaneous --volume-gradient + --moments-gradient writes both cleanly
            string bothVol = m.Path_("both_vol.csv"), bothMom = m.Path_("both_mom.json"), bothOut = m.Path_("both.stl");
            (exit, r) = Run("boolean", m.Cube, m.Shifted, bothOut, "--op", "union",
                "--volume-gradient", bothVol, "--moments-gradient", bothMom, "--compact");
            Assert.Equal(0, exit);
            Assert.True(File.Exists(bothVol));
            Assert.True(File.Exists(bothMom));
            Assert.NotNull(r["volume_gradient"]);
            Assert.NotNull(r["moments_gradient"]);

            // Case-distinct paths are distinct on case-sensitive filesystems (Linux)
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) {
                string lowerPath = m.Path_("case_distinct.json"), upperPath = m.Path_("Case_distinct.json"), caseOut = m.Path_("case_out.stl");
                (exit, r) = Run("boolean", m.Cube, m.Shifted, caseOut, "--op", "union",
                    "--volume-gradient", lowerPath, "--moments-gradient", upperPath, "--compact");
                Assert.Equal(0, exit);
                Assert.True(File.Exists(lowerPath));
                Assert.True(File.Exists(upperPath));
            }

            // Zero-straddling sliver succeeds with --moments-gradient (infinite central bounds serialize as null, not false SE(3) overflow)
            Matrix3d rot = Matrix3d.AxisAngleD(Vector3d.AxisZ, 31) * Matrix3d.AxisAngleD(Vector3d.AxisX, 17);
            DMesh3 sliverA = CubeMesh(Vector3d.Zero);
            foreach (int vid in sliverA.VertexIndices())
                sliverA.SetVertex(vid, rot * sliverA.GetVertex(vid));
            Vector3d nAxis = rot * Vector3d.AxisX;
            Vector3d sliverShift = (2.0 - 6e-16) * nAxis; // CubeMesh is [-1,1]^3 (side 2), so overlap is ~6e-16 thick
            DMesh3 sliverB = new DMesh3(sliverA);
            foreach (int vid in sliverB.VertexIndices())
                sliverB.SetVertex(vid, sliverB.GetVertex(vid) + sliverShift);
            string sAPath = m.Path_("sliver_a.g3mesh"), sBPath = m.Path_("sliver_b.g3mesh");
            string sOut = m.Path_("sliver_out.stl"), sMom = m.Path_("sliver_mom.json");
            Assert.Equal(IOCode.Ok, StandardMeshWriter.WriteMesh(sAPath, sliverA, WriteOptions.Defaults).code);
            Assert.Equal(IOCode.Ok, StandardMeshWriter.WriteMesh(sBPath, sliverB, WriteOptions.Defaults).code);
            (exit, r) = Run("boolean", sAPath, sBPath, sOut, "--op", "intersection", "--moments-gradient", sMom, "--compact");
            Assert.Equal(0, exit);
            Assert.True(File.Exists(sMom));
            Assert.Null(r["moments_gradient"]["center_of_mass_bound"][0]);
        }

        [Fact]
        public void MomentsGradient_ErrorPaths_AndAtomicCleanup()
        {
            string outMesh = m.Path_("mom_err.stl");
            // 1. Non-.json extension rejected before boolean
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--moments-gradient", m.Path_("bad.csv"), "--compact");
            Assert.Equal(ResultCodes.UnknownFormat, S(r["code"]));
            Assert.Equal(ResultCodes.ExitCode(ResultCodes.UnknownFormat), exit);
            Assert.False(File.Exists(outMesh));

            // 2. --se3-pivot without --moments-gradient, malformed pivot, and non-finite pivots rejected before boolean
            (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--se3-pivot", "1,0,0", "--compact");
            Assert.Equal(ResultCodes.InvalidArguments, S(r["code"]));
            (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--moments-gradient", m.Path_("p.json"), "--se3-pivot", "1,2", "--compact");
            Assert.Equal(ResultCodes.InvalidArguments, S(r["code"]));
            (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--moments-gradient", m.Path_("p.json"), "--se3-pivot", "NaN,0,0", "--compact");
            Assert.Equal(ResultCodes.InvalidArguments, S(r["code"]));
            (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--moments-gradient", m.Path_("p.json"), "--se3-pivot", "1e400,0,0", "--compact");
            Assert.Equal(ResultCodes.InvalidArguments, S(r["code"]));

            // 2b. Huge finite --se3-pivot causing SE(3) pullback overflow fails closed with operation_failed (no null JSON or files)
            string hugeMom = m.Path_("huge_pivot_mom.json");
            (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--moments-gradient", hugeMom, "--se3-pivot", "1e308,0,0", "--compact");
            Assert.Equal(ResultCodes.OperationFailed, S(r["code"]));
            Assert.Equal(ResultCodes.ExitCode(ResultCodes.OperationFailed), exit);
            Assert.Contains("overflowed", S(r["moments_gradient_error"]));
            Assert.False(File.Exists(hugeMom));
            Assert.False(File.Exists(outMesh));

            // 3. Missing directory, directory target, and colliding paths rejected before boolean
            (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--moments-gradient", Path.Combine(m.Dir, "no_such_dir", "m.json"), "--compact");
            Assert.Equal(ResultCodes.WriteError, S(r["code"]));
            string momDir = m.Path_("mom_dir.json");
            Directory.CreateDirectory(momDir);
            (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--moments-gradient", momDir, "--compact");
            Assert.Equal(ResultCodes.WriteError, S(r["code"]));
            string samePath = m.Path_("same.json");
            (exit, r) = Run("boolean", m.Cube, m.Shifted, outMesh, "--op", "union", "--volume-gradient", samePath, "--moments-gradient", samePath, "--compact");
            Assert.Equal(ResultCodes.InvalidArguments, S(r["code"]));
            Assert.False(File.Exists(outMesh));

            // 4. Open input fails cleanly with no files left behind
            string openMom = m.Path_("open_mom.json");
            (exit, r) = Run("boolean", m.Cube, m.Open, outMesh, "--op", "union", "--allow-open", "--moments-gradient", openMom, "--compact");
            Assert.Equal(ResultCodes.OperationFailed, S(r["code"]));
            Assert.Contains("not closed", S(r["moments_gradient_error"]));
            Assert.False(File.Exists(openMom));
            Assert.False(File.Exists(outMesh));
            Assert.Empty(Directory.GetFiles(m.Dir, "*.g3tmp"));

            // 5. WriteMeshAndGradient move failure on momentsTemp alone AND alongside temp: names momentsPath and removes all files
            string moveOut = m.Path_("mom_move_fail.stl");
            string momTemp1 = m.Path_(".mom_move_1.g3tmp");
            File.WriteAllText(momTemp1, "{}");
            var ex1 = Assert.Throws<CommandException>(() => Commands.WriteMeshAndGradient(moveOut, CubeMesh(Vector3d.Zero), true, null, null, momTemp1, momDir));
            Assert.Equal(ResultCodes.WriteError, ex1.Code);
            Assert.Contains(momDir, ex1.Message);
            Assert.Contains("was removed", ex1.Message);
            Assert.False(File.Exists(moveOut));
            Assert.False(File.Exists(momTemp1));

            string gradOk = m.Path_("grad_rolled_back.json");
            string gradTemp2 = m.Path_(".grad_move_2.g3tmp"), momTemp2 = m.Path_(".mom_move_2.g3tmp");
            File.WriteAllText(gradTemp2, "{}");
            File.WriteAllText(momTemp2, "{}");
            var ex2 = Assert.Throws<CommandException>(() => Commands.WriteMeshAndGradient(moveOut, CubeMesh(Vector3d.Zero), true, gradTemp2, gradOk, momTemp2, momDir));
            Assert.Equal(ResultCodes.WriteError, ex2.Code);
            Assert.Contains(momDir, ex2.Message);
            Assert.False(File.Exists(moveOut));
            Assert.False(File.Exists(gradOk));
            Assert.False(File.Exists(gradTemp2));
            Assert.False(File.Exists(momTemp2));

            // 6. Rollback restores pre-existing output and gradient files instead of deleting them on move failure
            string prevOut = m.Path_("prev_out.stl");
            string prevGrad = m.Path_("prev_grad.json");
            File.WriteAllText(prevOut, "PREVIOUS_MESH_CONTENT");
            File.WriteAllText(prevGrad, "{\"previous\":true}");
            string gradTemp3 = m.Path_(".grad_move_3.g3tmp"), momTemp3 = m.Path_(".mom_move_3.g3tmp");
            File.WriteAllText(gradTemp3, "{\"new\":true}");
            File.WriteAllText(momTemp3, "{}");
            var ex3 = Assert.Throws<CommandException>(() => Commands.WriteMeshAndGradient(prevOut, CubeMesh(Vector3d.Zero), true, gradTemp3, prevGrad, momTemp3, momDir));
            Assert.Equal(ResultCodes.WriteError, ex3.Code);
            Assert.Contains("was restored", ex3.Message);
            Assert.Equal("PREVIOUS_MESH_CONTENT", File.ReadAllText(prevOut));
            Assert.Equal("{\"previous\":true}", File.ReadAllText(prevGrad));
            Assert.False(File.Exists(gradTemp3));
            Assert.False(File.Exists(momTemp3));
            Assert.Empty(Directory.GetFiles(m.Dir, "*.g3bak"));
        }

        [Fact]
        public void Mcp_BooleanTakesMomentsGradientAndSe3Pivot()
        {
            var server = new McpServer(TextReader.Null, TextWriter.Null);
            JsonNode list = server.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}");
            JsonNode boolean = list["result"]["tools"].AsArray().First(t => S(t["name"]) == "boolean");
            Assert.Equal("string", S(boolean["inputSchema"]["properties"]["moments_gradient"]["type"]));
            Assert.Equal("string", S(boolean["inputSchema"]["properties"]["se3_pivot"]["type"]));
            Assert.DoesNotContain("moments_gradient", boolean["inputSchema"]["required"].AsArray().Select(S));

            string mom = m.Path_("mcp_moments.json");
            var call = new JsonObject() {
                ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "tools/call",
                ["params"] = new JsonObject() {
                    ["name"] = "boolean",
                    ["arguments"] = new JsonObject() {
                        ["a"] = m.Cube, ["b"] = m.Shifted, ["output"] = m.Path_("mcp_mom_union.stl"),
                        ["op"] = "union", ["moments_gradient"] = mom, ["se3_pivot"] = "0.5,0,0"
                    }
                }
            };
            JsonNode res = server.Handle(call.ToJsonString());
            Assert.False(B(res["result"]["isError"]));
            Assert.Equal(0.5, D(res["result"]["structuredContent"]["moments_gradient"]["center_of_mass"][0]), 12);
            Assert.Equal(8.0, D(res["result"]["structuredContent"]["moments_gradient"]["inertia_tensor"]["xx"]), 12);
            Assert.Equal(16, JsonNode.Parse(File.ReadAllText(mom))["vertices"].AsArray().Count);
        }
    }
}

