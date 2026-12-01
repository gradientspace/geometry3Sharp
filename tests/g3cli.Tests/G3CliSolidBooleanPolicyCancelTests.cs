using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using g3;
using gs;
using Xunit;
using static g3cli.Tests.TestMeshes;

namespace g3cli.Tests
{
    /// <summary>
    /// Review fixes of Stage 5C (#1959): cancellation observed by SolidBooleanPipeline during Compute() / Diagnose(), the
    /// strict_agent refusals for solid_not_clean and thin_components_kept (and solid_with_contacts accepted on purpose),
    /// input_roles without empty entries, remediation deltas that keep the call's flags and emit only schema keys,
    /// the MCP server timeout as a cap, and diagnose_only refusing output / policy.
    /// </summary>
    public class G3CliSolidBooleanPolicyCancelTests : IClassFixture<TestMeshes>
    {
        readonly TestMeshes m;
        public G3CliSolidBooleanPolicyCancelTests(TestMeshes meshes) { m = meshes; }

        static JsonObject Call(int id, string tool, JsonObject arguments) => new JsonObject() {
            ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call",
            ["params"] = new JsonObject() { ["name"] = tool, ["arguments"] = arguments }
        };

        static JsonObject Sc(McpServer server, JsonObject request) =>
            server.Handle(request.ToJsonString()).AsObject()["result"]["structuredContent"].AsObject();

        static McpServer Server(int defaultTimeoutMs = 0, TimeProvider clock = null) =>
            new McpServer(TextReader.Null, TextWriter.Null, defaultTimeoutMs) { Clock = clock ?? TimeProvider.System };

        string Write(string name, DMesh3 mesh)
        {
            string path = m.Path_(name);
            MeshFiles.Write(path, mesh);
            return path;
        }

        static DMesh3 Box(Vector3d min, Vector3d max) =>
            new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(min, max)) }.Generate().MakeDMesh();

        static DMesh3 Grid(Vector3d c, Vector3d h, int ev) =>
            new GridBox3Generator() { Box = new Box3d(c, h), EdgeVertices = ev }.Generate().MakeDMesh();

        static DMesh3 Sphere(Vector3d shift, int edgeVertices)
        {
            DMesh3 s = new Sphere3Generator_NormalizedCube() { EdgeVertices = edgeVertices, Radius = 1.0 }.Generate().MakeDMesh();
            MeshTransforms.Translate(s, shift);
            return s;
        }

        // two overlapping spheres: a boolean that takes long enough for "returns well before the uncancelled run" to be measurable
        (string a, string b) Spheres()
        {
            return (Write("pc_s1.g3mesh", Sphere(Vector3d.Zero, 24)), Write("pc_s2.g3mesh", Sphere(new Vector3d(0.4, 0.2, 0.1), 24)));
        }

        static Args Parse(string tool, JsonObject arguments, bool mcp)
        {
            Command cmd = Commands.Find(tool);
            using JsonDocument doc = JsonDocument.Parse(arguments.ToJsonString());
            Args args = cmd.ParseJson(doc.RootElement);
            args.IsMcp = mcp;
            return args;
        }

        // ---- 1. cancellation seen by the pipeline (not the checks around the file reads) ----

        [Fact]
        public void SolidBoolean_TokenCancelledInsideCompute_ReportsPipelineCancelled_AndReturnsEarly()
        {
            var (a, b) = Spheres();
            string cancelledOut = m.Path_("pc_cancelled.obj");
            string fullOut = m.Path_("pc_full.obj");
            Command cmd = Commands.Find("solid_boolean");

            // the uncancelled run, for the time it takes
            var sw = Stopwatch.StartNew();
            JsonObject full = Commands.Run(cmd, Parse("solid_boolean", new JsonObject() {
                ["a"] = a, ["b"] = b, ["output"] = fullOut, ["op"] = "union" }, mcp: true));
            long fullMs = sw.ElapsedMilliseconds;
            Assert.Equal(ResultCodes.Ok, S(full["code"]));
            Assert.True(File.Exists(fullOut));

            // the token is cancelled from inside Compute() (ConfigureBoolean runs in the boolean stage, after the file reads)
            using var cts = new CancellationTokenSource();
            Args args = Parse("solid_boolean", new JsonObject() { ["a"] = a, ["b"] = b, ["output"] = cancelledOut, ["op"] = "union" }, mcp: true);
            args.Cancellation = cts.Token;
            bool configured = false;
            Commands.SolidBooleanBeforeRunHook = pipe => pipe.ConfigureBoolean = op => { configured = true; cts.Cancel(); };
            JsonObject res;
            try {
                sw.Restart();
                res = Commands.Run(cmd, args);
            } finally {
                Commands.SolidBooleanBeforeRunHook = null;
            }
            long cancelledMs = sw.ElapsedMilliseconds;
            Assert.True(configured, "the boolean stage was not reached");
            Assert.Equal("error", S(res["status"]));
            Assert.Equal(ResultCodes.Cancelled, S(res["code"]));
            Assert.Equal("cancelled", S(res["pipeline_status"]));      // the pipeline's own status, not the generic catch
            Assert.Equal("strict_agent", S(res["policy"]));
            Assert.NotNull(res["report"]);
            Assert.False(File.Exists(cancelledOut));
            Assert.True(cancelledMs * 2 < fullMs + 50, $"cancelled run took {cancelledMs} ms, uncancelled {fullMs} ms");
        }

        [Fact]
        public void SolidBooleanDiagnose_TokenCancelledBeforeDiagnose_ReportsPipelineCancelled()
        {
            var (a, b) = Spheres();
            foreach (string tool in new[] { "solid_boolean_diagnose", "solid_boolean" }) {
                var jargs = new JsonObject() { ["a"] = a, ["b"] = b, ["op"] = "union" };
                if (tool == "solid_boolean")
                    jargs["diagnose_only"] = true;
                using var cts = new CancellationTokenSource();
                Args args = Parse(tool, jargs, mcp: true);
                args.Cancellation = cts.Token;
                Commands.SolidBooleanBeforeRunHook = pipe => cts.Cancel();
                JsonObject res;
                try {
                    res = Commands.Run(Commands.Find(tool), args);
                } finally {
                    Commands.SolidBooleanBeforeRunHook = null;
                }
                Assert.Equal(ResultCodes.Cancelled, S(res["code"]));
                Assert.Equal("cancelled", S(res["pipeline_status"]));
                Assert.False(B(res["would_succeed"]));
                Assert.NotNull(res["input_diagnostics"]);

                // uncancelled, the same call is ok
                JsonObject ok = Commands.Run(Commands.Find(tool), Parse(tool, jargs, mcp: true));
                Assert.Equal(ResultCodes.Ok, S(ok["code"]));
                Assert.True(B(ok["would_succeed"]));
                Assert.Equal(2, ok["input_diagnostics"].AsArray().Count);
            }
        }

        // ---- 2. strict_agent: the two other refusals, and solid_with_contacts accepted on purpose ----

        [Fact]
        public void StrictAgent_RefusesSolidNotClean_DefaultPolicyReturnsIt()
        {
            // three crossing bars and a cube, reduced far below what the guard allows (PreventSelfIntersections off): degenerate triangles
            string x = Write("pc_nc_x.obj", Grid(Vector3d.Zero, new Vector3d(2, 0.3, 0.3), 8));
            string y = Write("pc_nc_y.obj", Grid(Vector3d.Zero, new Vector3d(0.3, 2, 0.3), 8));
            string z = Write("pc_nc_z.obj", Grid(Vector3d.Zero, new Vector3d(0.3, 0.3, 2), 8));
            string c = Write("pc_nc_c.obj", Grid(new Vector3d(1.7, 1.7, 0), new Vector3d(0.3, 0.3, 0.3), 4));
            string strictOut = m.Path_("pc_nc_strict.obj");
            string defaultOut = m.Path_("pc_nc_default.obj");
            JsonObject Args_(string output, string policy) {
                var o = new JsonObject() {
                    ["a"] = x, ["b"] = y, ["more"] = z + ";" + c, ["output"] = output, ["op"] = "union",
                    ["target_triangle_count"] = 80, ["prevent_self_intersections"] = false, ["min_triangle_quality"] = 0.0
                };
                if (policy != null) o["policy"] = policy;
                return o;
            }

            var server = Server();
            JsonObject strict = Sc(server, Call(1, "solid_boolean", Args_(strictOut, null)));
            Assert.Equal(ResultCodes.PolicyRefused, S(strict["code"]));
            Assert.Equal("solid_not_clean", S(strict["result_kind"]));
            Assert.Equal("degenerate triangles", S(strict["report"]["not_clean_reason"]));
            Assert.Single(strict["policy_reasons"].AsArray());
            Assert.StartsWith("result_kind is solid_not_clean", S(strict["policy_reasons"][0]));
            Assert.Equal(0, I(strict["report"]["thin_components_kept"]));
            Assert.Empty(strict["report"]["inputs_with_winding_outside_zero_one"].AsArray());
            Assert.False(File.Exists(strictOut));

            JsonObject dflt = Sc(server, Call(2, "solid_boolean", Args_(defaultOut, "default")));
            Assert.Equal(ResultCodes.Ok, S(dflt["code"]));
            Assert.Equal("solid_not_clean", S(dflt["result_kind"]));
            Assert.True(File.Exists(defaultOut));
        }

        static readonly double[] Layer0Vertices = {
            2227840.0000000005, 6633920, 78.06635000000006,
            2227872.0000000005, 6633920, 78.24112000000005,
            2227872.0000000005, 6633888.000000001, 78.32313000000003,
            2227840.0000000005, 6633888.000000001, 78.15238000000004,
            2227872.0000000005, 6633888.000000001, 78.32414000000004,
            2227840.0000000005, 6633920, 78.06779000000004,
            2227840.0000000005, 6633888.000000001, 78.15381000000004,
            2227808.0000000005, 6633920, 77.99773000000006,
            2227808.0000000005, 6633920, 77.99629000000002,
            2227808.0000000005, 6633888.000000001, 78.00854000000002,
            2227808.0000000005, 6633888.000000001, 78.00997000000005,
        };
        static readonly int[] Layer0Triangles = {
            0, 1, 2, 2, 3, 0, 1, 4, 2, 5, 4, 1, 5, 6, 4, 7, 5, 0, 0, 8, 7, 5, 1, 0,
            0, 3, 8, 3, 9, 8, 3, 6, 10, 6, 3, 2, 2, 4, 6, 10, 9, 3, 7, 8, 9, 9, 10, 7,
            7, 6, 5, 7, 10, 6,
        };
        static readonly double[] Layer1Vertices = {
            2227808.0000000005, 6633888.000000002, 78.00854000000004,
            2227776.0000000005, 6633920.000000001, 77.90063000000006,
            2227808.000000001, 6633920.000000003, 77.99629000000004,
            2227776.0000000005, 6633888.000000002, 77.93891000000006,
            2227808.0000000005, 6633888.000000002, 78.00997000000005,
            2227808.0000000005, 6633920.000000001, 77.99773000000006,
            2227776.000000001, 6633952.000000004, 77.75981000000006,
            2227808.000000001, 6633952.000000004, 77.92621000000004,
            2227840.000000001, 6633920.000000003, 78.06635000000007,
            2227840.000000001, 6633920.000000003, 78.06779000000007,
            2227840.000000001, 6633952.000000004, 77.98640000000005,
        };
        static readonly int[] Layer1Triangles = {
            0, 1, 2, 0, 3, 1, 4, 3, 0, 1, 3, 4, 0, 2, 5, 5, 4, 0, 1, 4, 5, 2, 1, 6,
            6, 1, 5, 2, 6, 7, 2, 7, 8, 6, 5, 7, 5, 2, 8, 8, 9, 5, 8, 7, 10, 10, 9, 8,
            7, 9, 10, 7, 5, 9,
        };

        static DMesh3 FromArrays(double[] v, int[] t)
        {
            var mesh = new DMesh3();
            for (int i = 0; i < v.Length; i += 3)
                mesh.AppendVertex(new Vector3d(v[i], v[i + 1], v[i + 2]));
            for (int i = 0; i < t.Length; i += 3)
                mesh.AppendTriangle(t[i], t[i + 1], t[i + 2]);
            return mesh;
        }

        [Fact]
        public void StrictAgent_RefusesThinComponentsKept_DefaultPolicyReturnsIt()
        {
            // two faceted layers about a millimetre thick at UTM-like coordinates (from SolidBooleanPipelineThinSolidTests): their union is
            // thinner than the strict rounding bound, the pipeline keeps it (clean) and counts it in thin_components_kept.
            // g3mesh keeps the coordinates bit for bit.
            string l0 = Write("pc_layer0.g3mesh", FromArrays(Layer0Vertices, Layer0Triangles));
            string l1 = Write("pc_layer1.g3mesh", FromArrays(Layer1Vertices, Layer1Triangles));
            string strictOut = m.Path_("pc_thin_strict.g3mesh");
            string defaultOut = m.Path_("pc_thin_default.g3mesh");

            var server = Server();
            JsonObject strict = Sc(server, Call(1, "solid_boolean", new JsonObject() {
                ["a"] = l0, ["b"] = l1, ["output"] = strictOut, ["op"] = "union" }));
            Assert.Equal(ResultCodes.PolicyRefused, S(strict["code"]));
            Assert.Equal("solid", S(strict["result_kind"]));
            Assert.True(I(strict["report"]["thin_components_kept"]) > 0);
            Assert.Single(strict["policy_reasons"].AsArray());
            Assert.StartsWith("thin_components_kept is ", S(strict["policy_reasons"][0]));
            Assert.False(File.Exists(strictOut));

            JsonObject dflt = Sc(server, Call(2, "solid_boolean", new JsonObject() {
                ["a"] = l0, ["b"] = l1, ["output"] = defaultOut, ["op"] = "union", ["policy"] = "default" }));
            Assert.Equal(ResultCodes.Ok, S(dflt["code"]));
            Assert.True(I(dflt["report"]["thin_components_kept"]) > 0);
            Assert.True(B(dflt["report"]["clean"]));
            Assert.True(File.Exists(defaultOut));
        }

        [Fact]
        public void StrictAgent_AcceptsSolidWithContacts_OnPurpose()
        {
            // two unit boxes touching along the edge x = 1, y = 1: the exact union is valid with a contact
            string a = Write("pc_contact_a.obj", Box(Vector3d.Zero, Vector3d.One));
            string b = Write("pc_contact_b.obj", Box(new Vector3d(1, 1, 0), new Vector3d(2, 2, 1)));
            string output = m.Path_("pc_contact_out.obj");
            JsonObject sc = Sc(Server(), Call(1, "solid_boolean", new JsonObject() {
                ["a"] = a, ["b"] = b, ["output"] = output, ["op"] = "union" }));
            Assert.Equal(ResultCodes.Ok, S(sc["code"]));
            Assert.Equal("strict_agent", S(sc["policy"]));
            Assert.Equal("solid_with_contacts", S(sc["result_kind"]));
            Assert.True(B(sc["report"]["only_contacts"]));
            Assert.True(File.Exists(output));
            DMesh3 r = StandardMeshReader.ReadMesh(output);
            Assert.True(r.IsClosed());
            Assert.InRange(MeshMeasurements.VolumeArea(r, r.TriangleIndices(), r.GetVertex).x, 2 - 1e-9, 2 + 1e-9);
        }

        // ---- 4. input_roles: no empty entries ----

        [Fact]
        public void InputRoles_EmptyEntries_AreInvalid_TrailingOmissionIsAllowed()
        {
            string open = Write("pc_roles_sheet.obj", Box(new Vector3d(5, 5, 5), new Vector3d(6, 6, 6)));
            var server = Server();
            foreach (string roles in new[] { "solid,,sheet", ",sheet", "solid,", "solid;;sheet", "solid, ,sheet" }) {
                JsonObject sc = Sc(server, Call(1, "solid_boolean_diagnose", new JsonObject() {
                    ["a"] = m.Cube, ["b"] = m.Shifted, ["more"] = open, ["op"] = "difference", ["input_roles"] = roles }));
                Assert.Equal(ResultCodes.InvalidArguments, S(sc["code"]));
                Assert.Contains("empty", S(sc["message"]));
            }
            // a shorter list leaves the trailing inputs unstated
            JsonObject okSc = Sc(server, Call(2, "solid_boolean_diagnose", new JsonObject() {
                ["a"] = m.Cube, ["b"] = m.Shifted, ["more"] = open, ["op"] = "difference", ["input_roles"] = "solid" }));
            Assert.Equal(ResultCodes.Ok, S(okSc["code"]));
            JsonObject full = Sc(server, Call(3, "solid_boolean_diagnose", new JsonObject() {
                ["a"] = m.Cube, ["b"] = m.Shifted, ["more"] = open, ["op"] = "difference", ["input_roles"] = "solid; solid ;solid" }));
            Assert.Equal(ResultCodes.Ok, S(full["code"]));
        }

        // ---- 5. remediation deltas: the call's flags OR-ed in, only schema keys ----

        [Fact]
        public void RemediationDelta_AutomaticSteps_OrsIntoCurrentFlags_AndEmitsOnlySchemaKeys()
        {
            JsonObject schemaProps = Commands.Find("solid_boolean").InputSchema()["properties"].AsObject();
            var gridRem = new SolidBooleanRemediation {
                ActionId = "grid", TargetInput = -1,
                ParameterDelta = new Dictionary<string, string> { { "AutomaticSteps", "Grid" } }
            };
            var cur = SolidBooleanPipeline.AutomaticStepModes.GridBeforeFallback | SolidBooleanPipeline.AutomaticStepModes.GridAfterRoundingNotClean;
            Assert.Equal("grid,grid_before_fallback,grid_after_rounding_not_clean",
                S(Commands.MapRemediationParameterDelta(gridRem, 2, 0, null, cur)["automatic_steps"]));
            Assert.Equal("grid", S(Commands.MapRemediationParameterDelta(gridRem, 2, 0, null, SolidBooleanPipeline.AutomaticStepModes.None)["automatic_steps"]));
            Assert.Equal("grid", S(Commands.MapRemediationParameterDelta(gridRem, 2, 0, null, SolidBooleanPipeline.AutomaticStepModes.Grid)["automatic_steps"]));
            var afterRem = new SolidBooleanRemediation {
                ActionId = "after", TargetInput = -1,
                ParameterDelta = new Dictionary<string, string> { { "AutomaticSteps", "GridAfterRoundingNotClean" } }
            };
            Assert.Equal("grid_before_fallback,grid_after_rounding_not_clean",
                S(Commands.MapRemediationParameterDelta(afterRem, 2, 0, null, SolidBooleanPipeline.AutomaticStepModes.GridBeforeFallback)["automatic_steps"]));

            // keys without a solid_boolean parameter are not emitted; they are reported as unmapped
            var odd = new SolidBooleanRemediation {
                ActionId = "odd", TargetInput = -1,
                ParameterDelta = new Dictionary<string, string> {
                    { "UnknownCustomOption", "SomeValue" }, { "ConfigureBoolean", "SafeRounding" }, { "MinThickness", "0.5" } }
            };
            var unmapped = new JsonObject();
            JsonObject d = Commands.MapRemediationParameterDelta(odd, 2, 0, null, null, unmapped);
            Assert.Single(d);
            Assert.Equal(0.5, D(d["min_thickness"]));
            foreach (var kv in d)
                Assert.True(schemaProps.ContainsKey(kv.Key), kv.Key);
            Assert.Equal("SomeValue", S(unmapped["UnknownCustomOption"]));
            Assert.Equal("SafeRounding", S(unmapped["ConfigureBoolean"]));
            Assert.Empty(Commands.MapRemediationParameterDelta(odd, 2, 0, null, null, null).Where(kv => kv.Key != "min_thickness"));

            // InputRoles with 3+ inputs: earlier unstated positions are stated as solid (documented: not 1-to-1)
            var roleRem = new SolidBooleanRemediation {
                ActionId = "role", TargetInput = 2,
                ParameterDelta = new Dictionary<string, string> { { "InputRoles", "Sheet" } }
            };
            Assert.Equal("solid,solid,sheet", S(Commands.MapRemediationParameterDelta(roleRem, 3)["input_roles"]));
        }

        [Fact]
        public void RemediationDelta_OfARealRefusal_KeepsTheCallsAutomaticSteps()
        {
            // a stated sheet that stops short of the workpiece's walls: RimInsideWorkpiece, with a remediation that adds the Grid step
            string workpiece = Write("pc_rim_workpiece.obj", Box(Vector3d.Zero, new Vector3d(10, 10, 10)));
            var sheet = new DMesh3();
            int v0 = sheet.AppendVertex(new Vector3d(0.1, -1, 5)), v1 = sheet.AppendVertex(new Vector3d(9.9, -1, 5));
            int v2 = sheet.AppendVertex(new Vector3d(9.9, 11, 5)), v3 = sheet.AppendVertex(new Vector3d(0.1, 11, 5));
            sheet.AppendTriangle(v0, v1, v2);
            sheet.AppendTriangle(v0, v2, v3);
            string sheetPath = Write("pc_rim_sheet.obj", sheet);
            JsonObject sc = Sc(Server(), Call(1, "solid_boolean", new JsonObject() {
                ["a"] = workpiece, ["b"] = sheetPath, ["output"] = m.Path_("pc_rim_out.obj"), ["op"] = "difference",
                ["input_roles"] = "solid,sheet", ["automatic_steps"] = "grid_after_rounding_not_clean" }));
            Assert.Equal("rim_inside_workpiece", S(sc["sheet_reason"]));
            JsonNode gridRem = sc["remediations"].AsArray().FirstOrDefault(r => r["parameter_delta"]["automatic_steps"] != null);
            Assert.NotNull(gridRem);
            Assert.Equal("grid,grid_after_rounding_not_clean", S(gridRem["parameter_delta"]["automatic_steps"]));
            foreach (JsonNode r in sc["remediations"].AsArray())
                Assert.Null(r["unmapped_parameter_delta"]);
        }

        // ---- 6. the MCP server timeout caps the per-call timeout_ms ----

        [Fact]
        public void Mcp_ServerTimeout_IsACap_PerCallZeroOrLongerCannotLiftIt()
        {
            // On a clock under which every call takes 1 s (#2013: on the wall clock a 1 ms limit missed a union that finished
            // first): a limit of at most 1 s fires before the work's first cancellation check, one of 600 s never does. So the
            // outcome tells which limits the call ran under, whatever the machine's speed.
            var clock = new ElapsedClock(TimeSpan.FromSeconds(1));
            var (a, b) = Spheres();
            var timed = Server(defaultTimeoutMs: 1, clock);
            foreach (int perCall in new[] { 0, 600000 }) {
                string output = m.Path_($"pc_cap_{perCall}.obj");
                JsonObject sc = Sc(timed, Call(1, "solid_boolean", new JsonObject() {
                    ["a"] = a, ["b"] = b, ["output"] = output, ["op"] = "union", ["timeout_ms"] = perCall }));
                Assert.Equal(ResultCodes.Cancelled, S(sc["code"]));
                Assert.False(File.Exists(output));
            }
            // a shorter per-call limit still applies under a long server limit
            var longServer = Server(defaultTimeoutMs: 600000, clock);
            string shortOut = m.Path_("pc_cap_short.obj");
            JsonObject shortCall = Sc(longServer, Call(2, "solid_boolean", new JsonObject() {
                ["a"] = a, ["b"] = b, ["output"] = shortOut, ["op"] = "union", ["timeout_ms"] = 1 }));
            Assert.Equal(ResultCodes.Cancelled, S(shortCall["code"]));
            Assert.False(File.Exists(shortOut));
            // and both long: the call runs to the end on the same clock and inputs (so the cancellations above are the limits')
            string longOut = m.Path_("pc_cap_long.obj");
            JsonObject longCall = Sc(longServer, Call(3, "solid_boolean", new JsonObject() {
                ["a"] = a, ["b"] = b, ["output"] = longOut, ["op"] = "union", ["timeout_ms"] = 600000 }));
            Assert.Equal(ResultCodes.Ok, S(longCall["code"]));
            Assert.True(File.Exists(longOut));
        }

        // ---- 8. diagnose_only refuses output and policy ----

        [Fact]
        public void DiagnoseOnly_RefusesOutputAndPolicy()
        {
            var server = Server();
            string output = m.Path_("pc_diag_only.obj");
            JsonObject withOutput = Sc(server, Call(1, "solid_boolean", new JsonObject() {
                ["a"] = m.Cube, ["b"] = m.Shifted, ["output"] = output, ["op"] = "union", ["diagnose_only"] = true }));
            Assert.Equal(ResultCodes.InvalidArguments, S(withOutput["code"]));
            Assert.Contains("'output'", S(withOutput["message"]));
            Assert.False(File.Exists(output));
            JsonObject withPolicy = Sc(server, Call(2, "solid_boolean", new JsonObject() {
                ["a"] = m.Cube, ["b"] = m.Shifted, ["op"] = "union", ["diagnose_only"] = true, ["policy"] = "strict_agent" }));
            Assert.Equal(ResultCodes.InvalidArguments, S(withPolicy["code"]));
            Assert.Contains("'policy'", S(withPolicy["message"]));
            JsonObject plain = Sc(server, Call(3, "solid_boolean", new JsonObject() {
                ["a"] = m.Cube, ["b"] = m.Shifted, ["op"] = "union", ["diagnose_only"] = true }));
            Assert.Equal(ResultCodes.Ok, S(plain["code"]));
            Assert.True(B(plain["diagnosed"]));

            // CLI: positional output with --diagnose-only
            var (exit, res) = Run("solid_boolean", m.Cube, m.Shifted, output, "--op", "union", "--diagnose-only");
            Assert.Equal(ResultCodes.ExitCode(ResultCodes.InvalidArguments), exit);
            Assert.Equal(ResultCodes.InvalidArguments, S(res["code"]));
        }

        // ---- 3. sheet_extend's timeout_ms says it is checked between steps only ----

        [Fact]
        public void SheetExtend_TimeoutDescription_SaysNotCooperative()
        {
            foreach (string tool in new[] { "sheet_extend", "sheet_extend_diagnose" }) {
                string text = S(Commands.Find(tool).InputSchema()["properties"]["timeout_ms"]["description"]);
                Assert.Contains("between steps only", text);
                Assert.Contains("does not stop a running extension", text);
            }
            foreach (string tool in new[] { "solid_boolean", "solid_boolean_diagnose" })
                Assert.DoesNotContain("between steps only", S(Commands.Find(tool).InputSchema()["properties"]["timeout_ms"]["description"]));
        }
    }
}
