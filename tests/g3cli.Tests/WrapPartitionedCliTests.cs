using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using Xunit;
using g3;
using gs;
using static g3cli.Tests.TestMeshes;

namespace g3cli.Tests
{
    /// <summary> wrap (MeshAlphaWrap) and simplify --partitioned (PartitionedReducer). </summary>
    public class WrapPartitionedCliTests : IClassFixture<TestMeshes>
    {
        readonly TestMeshes m;
        public WrapPartitionedCliTests(TestMeshes meshes) { m = meshes; }

        static void AssertError(int exit, JsonObject r, string code)
        {
            Assert.Equal("error", S(r["status"]));
            Assert.Equal(code, S(r["code"]));
            Assert.Equal(ResultCodes.ExitCode(code), exit);
        }

        static DMesh3 ReadMesh(string path)
        {
            DMesh3 mesh = StandardMeshReader.ReadMesh(path);
            Assert.NotNull(mesh);
            return mesh;
        }

        /// <summary> every vertex of input lies inside the wrap or on it (up to 1e-9) </summary>
        static void AssertEncloses(DMesh3 wrap, DMesh3 input)
        {
            var dev = new MeshDeviation(input, wrap) { Sign = MeshDeviation.Signs.WindingNumber };
            Assert.True(dev.Compute());
            Assert.True(dev.VertexStatistics.Max <= 1e-9, "a vertex of the input lies outside the wrap: " + dev.VertexStatistics.Max);
        }


        // ---- wrap ----

        [Fact]
        public void Wrap_Cube_IsAClosedCleanSolidThatEnclosesTheInput_WithTheLibraryDefaults()
        {
            string output = m.Path_("wrap_cube.stl");
            var (exit, r) = Run("wrap", m.Cube, output, "--compact");
            Assert.Equal(0, exit);
            Assert.Equal("success", S(r["wrap_status"]));
            double diag = 2 * Math.Sqrt(3);
            Assert.Equal(diag / 20, D(r["used_alpha"]), 9);                 // RelativeAlpha 20
            Assert.Equal(diag / 600, D(r["used_offset"]), 9);               // RelativeOffset 600
            Assert.True(B(r["mesh"]["closed"]));
            Assert.True(B(r["mesh"]["clean"]), r["mesh"].ToJsonString());
            Assert.Equal(1, I(r["mesh"]["components"]));
            Assert.InRange(D(r["mesh"]["volume"]), 8.0, 8.0 * 1.2);           // encloses the cube, close to it
            Assert.NotEmpty(r["counts"].AsObject());
            Assert.NotEmpty(r["phase_ms"].AsObject());
            AssertEncloses(ReadMesh(output), ReadMesh(m.Cube));
        }

        [Fact]
        public void Wrap_OpenAndOverlappingInputs_GiveClosedSolids()
        {
            foreach (string input in new[] { m.Open, m.Overlapping, m.Flipped }) {
                string output = m.Path_("wrap_" + Path.GetFileNameWithoutExtension(input) + ".ply");
                var (exit, r) = Run("wrap", input, output, "--compact");
                Assert.Equal(0, exit);
                Assert.True(B(r["mesh"]["clean"]), input + " " + r["mesh"].ToJsonString());
                AssertEncloses(ReadMesh(output), ReadMesh(input));
            }
        }

        [Fact]
        public void Wrap_AlphaAndOffsetOptions_AreUsed()
        {
            var (e1, r1) = Run("wrap", m.Sphere, m.Path_("w1.obj"), "--alpha", "0.3", "--offset", "0.01", "--compact");
            Assert.Equal(0, e1);
            Assert.Equal(0.3, D(r1["used_alpha"]), 12);
            Assert.Equal(0.01, D(r1["used_offset"]), 12);
            var (e2, r2) = Run("wrap", m.Sphere, m.Path_("w2.obj"), "--relative-alpha", "10", "--relative-offset", "100", "--compact");
            Assert.Equal(0, e2);
            double diag = 2 * Math.Sqrt(3);                                       // the sphere's bounding box [-1,1]^3
            Assert.Equal(diag / 10, D(r2["used_alpha"]), 6);
            Assert.Equal(diag / 100, D(r2["used_offset"]), 6);
        }

        [Fact]
        public void Wrap_SmallerAlpha_FollowsMoreDetail()
        {
            var (_, coarse) = Run("wrap", m.Overlapping, m.Path_("wc.obj"), "--alpha", "1.0", "--offset", "0.05", "--compact");
            var (_, fine) = Run("wrap", m.Overlapping, m.Path_("wf.obj"), "--alpha", "0.25", "--offset", "0.05", "--compact");
            Assert.True(I(fine["mesh"]["triangles"]) > I(coarse["mesh"]["triangles"]));
        }

        [Fact]
        public void Wrap_PointLimit_IsAValidWrapWithAWarning()
        {
            string output = m.Path_("wrap_limit.obj");
            var (exit, r) = Run("wrap", m.Sphere, output, "--alpha", "0.1", "--offset", "0.01", "--max-steiner-points", "50", "--compact");
            Assert.Equal(0, exit);
            Assert.Equal("point_limit_reached", S(r["wrap_status"]));
            Assert.Contains(r["warnings"].AsArray().Select(S), w => w.Contains("max_steiner_points"));
            Assert.True(B(r["mesh"]["closed"]));
            AssertEncloses(ReadMesh(output), ReadMesh(m.Sphere));
        }

        [Fact]
        public void Wrap_RefinementOptions_EachChangeTheResult()
        {
            string[] common = { "--alpha", "0.3", "--offset", "0.02", "--compact" };
            int Tris(params string[] more)
            {
                var (e, r) = Run(new[] { "wrap", m.Overlapping, m.Path_("wr.obj") }.Concat(common).Concat(more).ToArray());
                Assert.Equal(0, e);
                Assert.True(B(r["mesh"]["closed"]));
                return I(r["mesh"]["triangles"]);
            }
            int baseline = Tris();
            Assert.Equal(baseline, Tris("--refine-non-manifold", "--refine-min-angle", "15"));     // the library defaults, spelled out
            Assert.NotEqual(baseline, Tris("--refine-min-angle", "0"));
            Assert.NotEqual(baseline, Tris("--refine-min-angle", "30"));
            Assert.NotEqual(Tris("--refine-min-angle", "0"), Tris("--refine-min-angle", "30"));
            // refine_non_manifold only acts where the carved surface is non-manifold, which none of the small generated inputs produces
            // (no triangle count changes with it): here it is only checked that the switch is accepted and the wrap stays closed
            var (en, rn) = Run(new[] { "wrap", m.Overlapping, m.Path_("wn.obj"), "--no-refine-non-manifold" }.Concat(common).ToArray());
            Assert.Equal(0, en);
            Assert.True(B(rn["mesh"]["closed"]));
        }

        [Fact]
        public void Wrap_ZeroExtentInput_IsInvalidArguments_AndNothingIsWritten()
        {
            string point = m.Path_("point.obj");
            File.WriteAllText(point, "v 1 1 1\nv 1 1 1\nv 1 1 1\nf 1 2 3\n");
            string output = m.Path_("wrap_point.obj");
            var (exit, r) = Run("wrap", point, output, "--compact");
            Assert.NotEqual(0, exit);
            Assert.Equal("error", S(r["status"]));
            Assert.False(File.Exists(output));
            Assert.NotNull(r["wrap_status"]);
        }

        [Fact]
        public void Wrap_LimitsOnUntrustedValues()
        {
            foreach (string[] bad in new[] {
                new[] { "--max-steiner-points", "2000001" }, new[] { "--relative-alpha", "1001" }, new[] { "--relative-offset", "100001" },
                new[] { "--alpha", "0.001" }, new[] { "--offset", "1e-9" } }) {
                var (exit, r) = Run(new[] { "wrap", m.Cube, m.Path_("lim.obj") }.Concat(bad).ToArray());
                AssertError(exit, r, "invalid_arguments");
                Assert.False(File.Exists(m.Path_("lim.obj")));
            }
        }

        [Fact]
        public void Wrap_Deviation_IsReported()
        {
            var (exit, r) = Run("wrap", m.Cube, m.Path_("wd.obj"), "--deviation", "--compact");
            Assert.Equal(0, exit);
            Assert.InRange(D(r["hausdorff"]["distance"]), 0, 0.5);
        }

        [Theory]
        [InlineData("--alpha", "0")]
        [InlineData("--alpha", "-1")]
        [InlineData("--offset", "0")]
        [InlineData("--relative-alpha", "-2")]
        [InlineData("--relative-offset", "0")]
        [InlineData("--max-steiner-points", "0")]
        [InlineData("--refine-min-angle", "60")]
        [InlineData("--refine-min-angle", "-1")]
        public void Wrap_BadOptions_AreInvalidArguments(string name, string value)
        {
            var (exit, r) = Run("wrap", m.Path_("missing.obj"), m.Path_("o.obj"), name, value);
            AssertError(exit, r, "invalid_arguments");
        }

        [Fact]
        public void Wrap_ConflictingAndBadInputs_AreResultCodes()
        {
            var (e1, r1) = Run("wrap", m.Cube, m.Path_("o.obj"), "--alpha", "0.1", "--relative-alpha", "10"); AssertError(e1, r1, "invalid_arguments");
            var (e2, r2) = Run("wrap", m.Cube, m.Path_("o.obj"), "--offset", "0.1", "--relative-offset", "10"); AssertError(e2, r2, "invalid_arguments");
            var (e3, r3) = Run("wrap", m.Garbage, m.Path_("o.obj")); AssertError(e3, r3, "read_error");
            var (e4, r4) = Run("wrap", m.Empty, m.Path_("o.obj")); AssertError(e4, r4, "empty_mesh");
            var (e5, r5) = Run("wrap", m.Cube, m.Path_("no_such_dir/o.obj")); AssertError(e5, r5, "write_error");
            Assert.False(File.Exists(m.Path_("o.obj")));
        }
        static string MakeRandomSoup42(TestMeshes m)
        {
            string path = m.Path_("soup42.obj");
            if (File.Exists(path)) return path;
            var rnd = new Random(1);
            DMesh3 soup = null;
            for (int s = 0; s <= 42; ++s) {
                soup = new DMesh3();
                int nt = 3 + rnd.Next(40);
                for (int t = 0; t < nt; ++t) {
                    Vector3d c = new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble());
                    double sz = 0.05 + 0.4 * rnd.NextDouble();
                    Func<Vector3d> jitter = () => new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5);
                    int a = soup.AppendVertex(c + sz * jitter()), b = soup.AppendVertex(c + sz * jitter()), d = soup.AppendVertex(c + sz * jitter());
                    soup.AppendTriangle(a, b, d);
                }
            }
            StandardMeshWriter.WriteMesh(path, soup, WriteOptions.Defaults);
            return path;
        }

        [Fact]
        public void Wrap_SnapToInput_MovesVerticesOntoInputAndReportsCertifiedHausdorff()
        {
            string plainOut = m.Path_("wrap_plain.obj");
            var (ep, rp) = Run("wrap", m.Cube, plainOut, "--relative-alpha", "10", "--relative-offset", "100", "--deviation", "--compact");
            Assert.Equal(0, ep);
            Assert.Null(rp["snap_report"]);
            double plainHausdorff = D(rp["hausdorff"]["distance"]);

            string snapOut = m.Path_("wrap_snap.obj");
            var (es, rs) = Run("wrap", m.Cube, snapOut, "--relative-alpha", "10", "--relative-offset", "100", "--snap-to-input", "--compact");
            Assert.Equal(0, es);
            Assert.Equal("success", S(rs["wrap_status"]));
            Assert.True(B(rs["mesh"]["clean"]), rs["mesh"].ToJsonString());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(ReadMesh(snapOut), true));

            JsonNode sr = rs["snap_report"];
            Assert.NotNull(sr);
            Assert.True(I(sr["vertices"]) > 0);
            Assert.True(I(sr["moved_fully"]) > 0);
            Assert.True(D(sr["moved_fully_share"]) > 0.5);
            Assert.True(I(sr["refused_degenerate"]) >= 0 && I(sr["refused_flip"]) >= 0 && I(sr["refused_intersection"]) >= 0);
            Assert.True(D(sr["hausdorff_tolerance"]) > 0);
            Assert.True(B(sr["hausdorff_converged"]));
            Assert.True(D(sr["min_angle_degrees"]) > 0 && D(sr["max_angle_degrees"]) < 180);
            double lo = D(sr["hausdorff_lower"]), hi = D(sr["hausdorff_upper"]);
            Assert.True(lo >= 0 && lo <= hi);
            Assert.True(hi < plainHausdorff, $"expected snapped Hausdorff {hi} < plain {plainHausdorff}");

            // When max_steiner_points stops the wrap, snap_to_input does not run and an explicit warning is emitted
            var (el, rl) = Run("wrap", m.Sphere, m.Path_("wrap_snap_lim.obj"), "--alpha", "0.1", "--offset", "0.01", "--max-steiner-points", "50", "--snap-to-input", "--compact");
            Assert.Equal(0, el);
            Assert.Equal("point_limit_reached", S(rl["wrap_status"]));
            Assert.Null(rl["snap_report"]);
            Assert.Contains(rl["warnings"].AsArray().Select(S), w => w.Contains("snap_to_input did not run"));
        }

        [Fact]
        public void Wrap_BudgetAndCoarseningCap_ControlAlphaAndValidate()
        {
            double diag = 2 * Math.Sqrt(3);
            // Zero values are valid (off)
            var (eZero, rZero) = Run("wrap", m.Cube, m.Path_("wb_zero.obj"), "--max-estimated-triangles", "0", "--max-alpha-coarsening", "0", "--compact");
            Assert.Equal(0, eZero);
            Assert.Equal(1.0, D(rZero["alpha_coarsening"]), 12);

            var (eUn, rUn) = Run("wrap", m.Sphere, m.Path_("wb_un.obj"), "--relative-alpha", "40", "--max-estimated-triangles", "150", "--compact");
            Assert.Equal(0, eUn);
            Assert.True(B(rUn["mesh"]["clean"]), rUn["mesh"].ToJsonString());
            Assert.True(D(rUn["estimated_triangles"]) > 150);
            Assert.True(D(rUn["alpha_coarsening"]) > 1.25);
            Assert.True(D(rUn["used_alpha"]) > diag / 40.0);

            var (eCap, rCap) = Run("wrap", m.Sphere, m.Path_("wb_cap.obj"), "--relative-alpha", "40", "--max-estimated-triangles", "150", "--max-alpha-coarsening", "1.25", "--compact");
            Assert.Equal(0, eCap);
            Assert.True(B(rCap["mesh"]["clean"]), rCap["mesh"].ToJsonString());
            Assert.InRange(D(rCap["alpha_coarsening"]), 1.0, 1.25 + 1e-9);
            Assert.True(D(rCap["used_alpha"]) < D(rUn["used_alpha"]));

            foreach (string[] bad in new[] {
                new[] { "--max-alpha-coarsening", "2.0" },
                new[] { "--max-estimated-triangles", "-1" },
                new[] { "--max-estimated-triangles", "100", "--max-alpha-coarsening", "-1" },
                new[] { "--max-estimated-triangles", "100", "--max-alpha-coarsening", "0.5" },
            }) {
                var (eb, rb) = Run(new[] { "wrap", m.Sphere, m.Path_("wb_bad.obj") }.Concat(bad).ToArray());
                AssertError(eb, rb, "invalid_arguments");
            }
            Assert.False(File.Exists(m.Path_("wb_bad.obj")));
        }

        [Fact]
        public void Wrap_PullPinchPoints_InsertsPulledPointsAndProducesCleanWrap()
        {
            string soup = MakeRandomSoup42(m);
            var (ep, rp) = Run("wrap", soup, m.Path_("soup_plain.obj"), "--relative-alpha", "20", "--relative-offset", "200", "--compact");
            Assert.Equal(0, ep);
            Assert.True(rp["counts"]["pinch_pulled_points"] == null || I(rp["counts"]["pinch_pulled_points"]) == 0);

            string output = m.Path_("soup_pull.obj");
            var (exit, r) = Run("wrap", soup, output, "--relative-alpha", "20", "--relative-offset", "200", "--pull-pinch-points", "--compact");
            Assert.Equal(0, exit);
            Assert.Equal("success", S(r["wrap_status"]));
            Assert.True(B(r["mesh"]["clean"]), r["mesh"].ToJsonString());
            Assert.NotNull(r["counts"]["pinch_pulled_points"]);
            Assert.True(I(r["counts"]["pinch_pulled_points"]) > 0, "expected PullPinchPoints to insert pulled points on soup42");
            DMesh3 wrapped = ReadMesh(output);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(wrapped, true));
            AssertEncloses(wrapped, ReadMesh(soup));
        }

        // ---- passage_wrap ----

        string MakeTwoPillarChannelMesh()
        {
            string path = m.Path_("two_pillars.obj");
            if (File.Exists(path)) return path;
            DMesh3 left = new TrivialBox3Generator() { Box = new Box3d(new Vector3d(-2, 0, 0), Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ, new Vector3d(1, 1, 1)) }.Generate().MakeDMesh();
            DMesh3 right = new TrivialBox3Generator() { Box = new Box3d(new Vector3d(2, 0, 0), Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ, new Vector3d(1, 1, 1)) }.Generate().MakeDMesh();
            MeshEditor.Append(left, right);
            StandardMeshWriter.WriteMesh(path, left, WriteOptions.Defaults);
            return path;
        }

        [Fact]
        public void PassageWrap_OpenChannel_CertifiesPin_InlineFileAndEveryOption()
        {
            string input = MakeTwoPillarChannelMesh();
            string out1 = m.Path_("pw_inline.stl");
            string pinsJson = "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.4}]";
            var (e1, r1) = Run("passage_wrap", input, out1, "--pins", pinsJson, "--compact");
            Assert.Equal(0, e1);
            Assert.Equal("success", S(r1["passage_status"]));
            Assert.Equal("success", S(r1["wrap_status"]));
            Assert.True(B(r1["all_passed"]));
            Assert.True(B(r1["mesh"]["clean"]), r1["mesh"].ToJsonString());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(ReadMesh(out1), true));
            Assert.Equal(D(r1["alpha"]) / 30.0, D(r1["offset"]), 12);
            double defaultBound = D(r1["bound_alpha"]);
            JsonNode pr = r1["pin_results"].AsArray()[0];
            Assert.True(B(pr["passed"]));
            Assert.True(B(pr["axis_outside"]));
            Assert.True(D(pr["clearance_low"]) >= 0.4);
            Assert.True(D(pr["input_clearance"]) >= 0.99);

            // --offset-ratio 20 changes offset/alpha ratio and lowers bound_alpha
            var (eRat, rRat) = Run("passage_wrap", input, m.Path_("pw_rat.obj"), "--pins", pinsJson, "--offset-ratio", "20", "--compact");
            Assert.Equal(0, eRat);
            Assert.Equal(D(rRat["alpha"]) / 20.0, D(rRat["offset"]), 12);
            Assert.True(D(rRat["bound_alpha"]) < defaultBound);

            // --pull-pinch-points uses 2*offset in the clearance bound, strictly lowering bound_alpha
            var (ePull, rPull) = Run("passage_wrap", input, m.Path_("pw_pull.obj"), "--pins", pinsJson, "--pull-pinch-points", "--compact");
            Assert.Equal(0, ePull);
            Assert.True(D(rPull["bound_alpha"]) < defaultBound, $"pull bound {D(rPull["bound_alpha"])} should be < default {defaultBound}");

            // @file pins (with UTF-8 BOM) + --no-simplify + --max-alpha-limit + --fallback-factor + --max-fallback-steps + --deviation
            string pinFile = m.Path_("pins.json");
            File.WriteAllText(pinFile, pinsJson, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            string out2 = m.Path_("pw_file.obj");
            var (e2, r2) = Run("passage_wrap", input, out2, "--pins", "@" + pinFile, "--no-simplify", "--max-alpha-limit", "0.45",
                "--fallback-factor", "0.75", "--max-fallback-steps", "2", "--deviation", "--compact");
            Assert.Equal(0, e2);
            Assert.Equal("success", S(r2["passage_status"]));
            Assert.False(B(r2["simplified"]));
            Assert.True(D(r2["alpha"]) <= 0.45 + 1e-9);
            Assert.True(B(r2["all_passed"]));
            Assert.NotNull(r2["hausdorff"]);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(ReadMesh(out2), true));

            // Zero boundary values (off / 0 fallback steps) + single-point ball pin
            var (eBall, rBall) = Run("passage_wrap", input, m.Path_("pw_ball.obj"), "--pins", "[{\"axis\":[[0,0,0]],\"radius\":0.4}]",
                "--max-triangles", "0", "--max-alpha-limit", "0", "--max-fallback-steps", "0", "--compact");
            Assert.Equal(0, eBall);
            Assert.True(B(rBall["all_passed"]));
        }

        [Fact]
        public void PassageWrap_BlockedPinBudgetAndZeroExtent_FailWithoutWritingOutput()
        {
            string input = MakeTwoPillarChannelMesh();
            string blockedOut = m.Path_("pw_blocked.stl");
            // Multi-pin: first open, second blocked -> reports both pin_results, wrap_status is null (no wrap ran)
            var (eb, rb) = Run("passage_wrap", input, blockedOut, "--pins",
                "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.4},{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":1.5}]", "--compact");
            AssertError(eb, rb, "operation_failed");
            Assert.Equal("pin_blocked_by_input", S(rb["passage_status"]));
            Assert.Null(rb["wrap_status"]);
            Assert.Equal(2, rb["pin_results"].AsArray().Count);
            Assert.False(File.Exists(blockedOut));

            string budgetOut = m.Path_("pw_budget.stl");
            var (et, rt) = Run("passage_wrap", input, budgetOut, "--pins", "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.4}]", "--max-triangles", "10", "--compact");
            AssertError(et, rt, "operation_failed");
            Assert.Equal("budget_exceeded", S(rt["passage_status"]));
            Assert.Null(rt["wrap_status"]);
            Assert.False(File.Exists(budgetOut));

            // Zero-extent input fails cleanly as operation_failed (invalid_input) and writes nothing
            string point = m.Path_("pw_point.obj");
            File.WriteAllText(point, "v 1 1 1\nv 1 1 1\nv 1 1 1\nf 1 2 3\n");
            string zOut = m.Path_("pw_zero.obj");
            var (ez, rz) = Run("passage_wrap", point, zOut, "--pins", "[{\"axis\":[[5,5,5]],\"radius\":0.4}]", "--compact");
            AssertError(ez, rz, "operation_failed");
            Assert.Equal("invalid_input", S(rz["passage_status"]));
            Assert.False(File.Exists(zOut));
        }

        [Fact]
        public void PassageWrap_BadOptionsAndPins_AreInvalidArguments_AndNothingIsWritten()
        {
            string input = MakeTwoPillarChannelMesh();
            string outPath = m.Path_("pw_bad.obj");
            string validPins = "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.4}]";
            string tooManyPins = "[" + string.Join(",", Enumerable.Repeat("{\"axis\":[[0,0,0]],\"radius\":0.4}", 1025)) + "]";
            string tooManyPtsOnePin = "[{\"axis\":[" + string.Join(",", Enumerable.Repeat("[0,0,0]", 10001)) + "],\"radius\":0.4}]";
            string nineKPts = "{\"axis\":[" + string.Join(",", Enumerable.Repeat("[0,0,0]", 9000)) + "],\"radius\":0.4}";
            string tooManyPtsTotal = "[" + string.Join(",", Enumerable.Repeat(nineKPts, 6)) + "]";
            string deepJson = new string('[', 20) + "0" + new string(']', 20);
            string bigFile = m.Path_("oversized_pins.json");
            File.WriteAllText(bigFile, new string(' ', 4 * 1024 * 1024 + 16));
            string emptyFile = m.Path_("empty_pins.json");
            File.WriteAllText(emptyFile, "");

            var badCases = new System.Collections.Generic.List<string[]> {
                new[] { "--pins", "" },
                new[] { "--pins", "not-json" },
                new[] { "--pins", "{}" },
                new[] { "--pins", "[]" },
                new[] { "--pins", "[123]" },
                new[] { "--pins", deepJson },
                new[] { "--pins", "[{\"axis\":[[0,0,0]],\"radius\":0}]" },
                new[] { "--pins", "[{\"axis\":[[0,0,0]],\"radius\":-1}]" },
                new[] { "--pins", "[{\"axis\":[[0,0,0]],\"radius\":1e101}]" },
                new[] { "--pins", "[{\"axis\":[[0,0,0]],\"radius\":1e400}]" },
                new[] { "--pins", "[{\"axis\":[[1e101,0,0]],\"radius\":0.4}]" },
                new[] { "--pins", "[{\"axis\":[],\"radius\":0.4}]" },
                new[] { "--pins", "[{\"axis\":[[0,0]],\"radius\":0.4}]" },
                new[] { "--pins", "[{\"axis\":[[0,0,0]],\"radius\":0.4,\"extra\":1}]" },
                new[] { "--pins", "[{\"axis\":[[0,0,0]],\"radius\":0.4,\"radius\":0.5}]" },
                new[] { "--pins", tooManyPins },
                new[] { "--pins", tooManyPtsOnePin },
                new[] { "--pins", tooManyPtsTotal },
                new[] { "--pins", "@" + m.Path_("no_such_pins.json") },
                new[] { "--pins", "@" + bigFile },
                new[] { "--pins", "@" + emptyFile },
                new[] { "--pins", "@/dev/null" },
                new[] { "--pins", validPins, "--offset-ratio", "2" },
                new[] { "--pins", validPins, "--offset-ratio", "100001" },
                new[] { "--pins", validPins, "--max-triangles", "-1" },
                new[] { "--pins", validPins, "--max-alpha-limit", "-1" },
                new[] { "--pins", validPins, "--max-alpha-limit", "1e-9" },
                new[] { "--pins", validPins, "--max-alpha-limit", "0.1", "--offset-ratio", "50000" },
                // Kills pw.FallbackFactor = f and pw.MaxFallbackSteps = steps mutants:
                // diagonal ~ 6.633, default 0.8^3 = 0.512 gives 0.015*0.512 = 0.00768 >= diag/1000 (0.00663),
                // while fallback_factor=0.5 (0.015*0.125) or max_fallback_steps=6 (0.015*0.262) breach the floor.
                new[] { "--pins", validPins, "--max-alpha-limit", "0.015", "--fallback-factor", "0.5" },
                new[] { "--pins", validPins, "--max-alpha-limit", "0.015", "--max-fallback-steps", "6" },
                // Unblocked tiny-alpha/offset pin DoS (rejected even with huge --max-triangles):
                // ball pin at clearance 1.0 with radius 0.9998 -> MaxAlpha ~ 0.0056 < safety floor;
                // polyline pin at clearance 1.0 with radius 0.99 and offset-ratio 2000 -> offset below diag/100000 floor.
                new[] { "--pins", "[{\"axis\":[[0,0,0]],\"radius\":0.9998}]" },
                new[] { "--pins", "[{\"axis\":[[0,0,0]],\"radius\":0.9998}]", "--max-triangles", "2147483647" },
                new[] { "--pins", "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.99}]", "--offset-ratio", "2000", "--max-triangles", "2147483647" },
                new[] { "--pins", validPins, "--fallback-factor", "0.49" },
                new[] { "--pins", validPins, "--fallback-factor", "1" },
                new[] { "--pins", validPins, "--max-fallback-steps", "-1" },
                new[] { "--pins", validPins, "--max-fallback-steps", "11" },
            };
            if (!OperatingSystem.IsWindows() && File.Exists("/dev/zero")) {
                string link = m.Path_("dev_zero_link.json");
                if (!File.Exists(link)) File.CreateSymbolicLink(link, "/dev/zero");
                badCases.Add(new[] { "--pins", "@" + link });
                string dirLink = m.Path_("dev_dir_link");
                if (!Directory.Exists(dirLink)) Directory.CreateSymbolicLink(dirLink, "/dev");
                badCases.Add(new[] { "--pins", "@" + Path.Combine(dirLink, "zero") });
            }
            foreach (string[] bad in badCases) {
                var (exit, r) = Run(new[] { "passage_wrap", input, outPath }.Concat(bad).ToArray());
                AssertError(exit, r, "invalid_arguments");
                Assert.False(File.Exists(outPath));
            }
        }

        // PR #2100 review (High): a pin whose long decoy segments exhaust the 2048-split pre-check budget must be
        // refused fail-closed with invalid_arguments instead of bypassing the CLI safety floor into an unbounded wrap.
        [Fact]
        public void PassageWrap_DecoyPinExhaustingPrecheckBudget_IsRefusedFast()
        {
            string cubePath = m.Path_("pw_decoy_cube.obj");
            if (!File.Exists(cubePath)) {
                DMesh3 cube = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, Vector3d.One) }.Generate().MakeDMesh();
                StandardMeshWriter.WriteMesh(cubePath, cube, WriteOptions.Defaults);
            }
            var sb = new StringBuilder();
            sb.Append("[{\"axis\":[[1.002,0,0],[3,0,0],[3,0,1.5]");
            for (int i = 0; i < 9990; ++i) {
                double x = (i % 2 == 0) ? -3.0 : 3.0;
                double z = 1.5 + 1e-5 * i;
                sb.AppendFormat(CultureInfo.InvariantCulture, ",[{0:G17},0,{1:G17}]", x, z);
            }
            sb.Append("],\"radius\":0.0001}]");
            string pinsFile = m.Path_("pw_decoy_pins.json");
            File.WriteAllText(pinsFile, sb.ToString());
            string outPath = m.Path_("pw_decoy_out.obj");

            var sw = Stopwatch.StartNew();
            var (exit, r) = Run("passage_wrap", cubePath, outPath, "--pins", "@" + pinsFile, "--compact");
            sw.Stop();
            AssertError(exit, r, "invalid_arguments");
            Assert.Contains("pre-check budget", S(r["message"]));
            Assert.False(File.Exists(outPath));
            Assert.True(sw.Elapsed.TotalSeconds < 5.0, $"Decoy pin pre-check took {sw.Elapsed.TotalSeconds:F2} s");
        }

        // PR #2100 review (Medium): timeout_ms and CancellationToken (both CLI and MCP server --timeout-ms) stop
        // wrap and passage_wrap cooperatively, return cancelled (exit 5), and write no output.
        [Fact]
        public void WrapAndPassageWrap_TimeoutAndCancellation_StopAndWriteNothing()
        {
            string input = MakeTwoPillarChannelMesh();
            string validPins = "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.4}]";

            // Negative timeout_ms is invalid_arguments for both commands
            var (ewBad, rwBad) = Run("wrap", m.Sphere, m.Path_("w_bad_to.obj"), "--timeout-ms", "-1");
            AssertError(ewBad, rwBad, "invalid_arguments");
            var (epBad, rpBad) = Run("passage_wrap", input, m.Path_("pw_bad_to.obj"), "--pins", validPins, "--timeout-ms", "-1");
            AssertError(epBad, rpBad, "invalid_arguments");

            // 1 ms timeout on a fine wrap and passage_wrap returns cancelled with no output written
            string wOut = m.Path_("w_timeout.obj");
            var (ew, rw) = Run("wrap", m.Sphere, wOut, "--relative-alpha", "120", "--timeout-ms", "1", "--compact");
            AssertError(ew, rw, "cancelled");
            Assert.False(File.Exists(wOut));

            string pwOut = m.Path_("pw_timeout.obj");
            var (ep, rp) = Run("passage_wrap", input, pwOut, "--pins", validPins, "--max-alpha-limit", "0.06", "--timeout-ms", "1", "--compact");
            AssertError(ep, rp, "cancelled");
            Assert.False(File.Exists(pwOut));

            // Pre-cancelled token via MCP server default timeout cancels both wrap and passage_wrap cleanly
            string mcpWrapOut = m.Path_("mcp_w_cancel.obj");
            string mcpPwOut = m.Path_("mcp_pw_cancel.obj");
            var reqs = new StringBuilder();
            reqs.AppendLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");
            reqs.AppendLine(new JsonObject {
                ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call",
                ["params"] = new JsonObject {
                    ["name"] = "wrap",
                    ["arguments"] = new JsonObject { ["input"] = m.Sphere, ["output"] = mcpWrapOut, ["relative_alpha"] = 120 }
                }
            }.ToJsonString());
            reqs.AppendLine(new JsonObject {
                ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "tools/call",
                ["params"] = new JsonObject {
                    ["name"] = "passage_wrap",
                    ["arguments"] = new JsonObject { ["input"] = input, ["output"] = mcpPwOut, ["pins"] = validPins, ["max_alpha_limit"] = 0.06 }
                }
            }.ToJsonString());
            var outWriter = new StringWriter();
            new McpServer(new StringReader(reqs.ToString()), outWriter, defaultTimeoutMs: 1).Run();
            var lines = outWriter.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(3, lines.Length);
            JsonObject mcpWrap = JsonNode.Parse(lines[1]).AsObject();
            JsonObject mcpPw = JsonNode.Parse(lines[2]).AsObject();
            Assert.True(B(mcpWrap["result"]["isError"]));
            Assert.Equal("cancelled", S(mcpWrap["result"]["structuredContent"]["code"]));
            Assert.True(B(mcpPw["result"]["isError"]));
            Assert.Equal("cancelled", S(mcpPw["result"]["structuredContent"]["code"]));
            Assert.False(File.Exists(mcpWrapOut));
            Assert.False(File.Exists(mcpPwOut));
        }

        // PR #2100 review (Low + Nits): SamePath(pins, output), isolated vertices via PointAABBTree3, and BoundSafety=0.999 margin.
        [Fact]
        public void PassageWrap_SamePathPins_IsolatedVertices_AndBoundSafetyMargin()
        {
            string input = MakeTwoPillarChannelMesh();
            string pinsContent = "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.4}]";
            string pinsPath = m.Path_("same_pins_out.obj");
            File.WriteAllText(pinsPath, pinsContent);
            var (es, rs) = Run("passage_wrap", input, pinsPath, "--pins", "@" + pinsPath, "--compact");
            AssertError(es, rs, "invalid_arguments");
            Assert.Contains("same path", S(rs["message"]));
            Assert.Equal(pinsContent, File.ReadAllText(pinsPath));

            // Isolated vertices handled via PointAABBTree3: many isolated points do not cause O(isolated * points) slowdown,
            // an isolated point creating tiny clearance trips the safety floor, and one inside the radius gives pin_blocked_by_input.
            DMesh3 withIsolated = ReadMesh(input);
            for (int i = 0; i < 2000; ++i)
                withIsolated.AppendVertex(new Vector3d(10 + 0.01 * i, 10, 0));
            withIsolated.AppendVertex(new Vector3d(0.4005, 0, 0)); // clearance 0.4005 from (0,0,0), radius 0.4 -> tiny alpha below floor
            string isoFloorPath = m.Path_("two_pillars_iso_floor.obj");
            StandardMeshWriter.WriteMesh(isoFloorPath, withIsolated, WriteOptions.Defaults);
            string isoOut = m.Path_("pw_iso_out.obj");
            var (ef, rf) = Run("passage_wrap", isoFloorPath, isoOut, "--pins", "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.4}]", "--compact");
            AssertError(ef, rf, "invalid_arguments");
            Assert.False(File.Exists(isoOut));

            withIsolated.AppendVertex(new Vector3d(0.2, 0, 0)); // clearance 0.2 < radius 0.4 -> blocked by isolated vertex
            string isoBlockedPath = m.Path_("two_pillars_iso_blocked.obj");
            StandardMeshWriter.WriteMesh(isoBlockedPath, withIsolated, WriteOptions.Defaults);
            var (eb, rb) = Run("passage_wrap", isoBlockedPath, isoOut, "--pins", "[{\"axis\":[[0,0,-2],[0,0,2]],\"radius\":0.4}]", "--compact");
            AssertError(eb, rb, "operation_failed");
            Assert.Equal("pin_blocked_by_input", S(rb["passage_status"]));
            Assert.False(File.Exists(isoOut));

            // BoundSafety = 0.999 margin: pick a pin radius on the two-pillar channel (clearance = 1.0, max_fallback_steps = 0)
            // whose raw MaxAlpha(1.0, r, 30) is just above diag/1000 while 0.999 * MaxAlpha(1.0, r, 30) is below diag/1000.
            double diag = ReadMesh(input).GetBounds().DiagonalLength;
            double floorAlpha = diag / 1000.0;
            // Solve MaxAlpha(1.0, r, 30) = targetAlpha = floorAlpha / 0.9995: (1 - a/30)^2 - a^2 = r^2
            double targetAlpha = floorAlpha / 0.9995;
            double k = 1.0 / 30.0;
            double rEdge = Math.Sqrt((1.0 - k * targetAlpha) * (1.0 - k * targetAlpha) - targetAlpha * targetAlpha);
            double rawA = PassageWrap.MaxAlpha(1.0, rEdge, 30.0, false);
            Assert.True(rawA > floorAlpha && 0.999 * rawA < floorAlpha);
            string edgePins = string.Format(CultureInfo.InvariantCulture, "[{{\"axis\":[[0,0,0]],\"radius\":{0:G17}}}]", rEdge);
            var (em, rm) = Run("passage_wrap", input, isoOut, "--pins", edgePins, "--max-fallback-steps", "0", "--compact");
            AssertError(em, rm, "invalid_arguments");
            Assert.False(File.Exists(isoOut));
        }


        // ---- simplify --partitioned ----

        string Big => BigSphere();
        string bigPath;
        string BigSphere()
        {
            if (bigPath != null) return bigPath;
            bigPath = m.Path_("big_sphere.ply");
            DMesh3 bigger = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 46 }.Generate().MakeDMesh();   // 6 * 2 * 45^2 = 24300 triangles
            Assert.True(bigger.TriangleCount >= 20000);
            Assert.Equal(IOCode.Ok, StandardMeshWriter.WriteMesh(bigPath, bigger, new WriteOptions() { bWriteBinary = true }).code);
            return bigPath;
        }

        [Fact]
        public void SimplifyPartitioned_ReducesAndIsIndependentOfThreads()
        {
            string o1 = m.Path_("p1.ply"), o4 = m.Path_("p4.ply");
            var (e1, r1) = Run("simplify", Big, o1, "--max-error", "1e-6", "--partitioned", "--threads", "1", "--compact");
            var (e4, r4) = Run("simplify", Big, o4, "--max-error", "1e-6", "--partitioned", "--threads", "4", "--compact");
            Assert.Equal(0, e1); Assert.Equal(0, e4);
            Assert.True(B(r1["used_partition"]));
            Assert.True(I(r1["mesh"]["triangles"]) < I(r1["input_mesh"]["triangles"]) / 2);
            Assert.True(B(r1["mesh"]["closed"]));
            Assert.True(B(r1["mesh"]["clean"]), r1["mesh"].ToJsonString());
            Assert.Equal(I(r1["mesh"]["triangles"]), I(r4["mesh"]["triangles"]));
            Assert.Equal(File.ReadAllBytes(o1), File.ReadAllBytes(o4));       // the same result for every thread count
        }

        [Fact]
        public void SimplifyPartitioned_SmallerMaxError_KeepsMoreTriangles()
        {
            int Tris(string maxError) => I(Run("simplify", Big, m.Path_("pm.ply"), "--max-error", maxError, "--partitioned", "--compact").result["mesh"]["triangles"]);
            int loose = Tris("1e-5"), tight = Tris("1e-8");
            Assert.True(tight > loose, $"{tight} <= {loose}");
            Assert.True(loose < 24300);
        }

        [Fact]
        public void SimplifyPartitioned_CreaseAngle_ReachesTheReducer()
        {
            // a cube-like ridge: a box subdivided by simplification keeps its sharp edges only with a crease angle
            var (e1, plain) = Run("simplify", m.Cube, m.Path_("pc1.obj"), "--max-error", "1", "--partitioned", "--compact");
            var (e2, crease) = Run("simplify", m.Cube, m.Path_("pc2.obj"), "--max-error", "1", "--partitioned", "--crease-angle", "30", "--compact");
            Assert.Equal(0, e1); Assert.Equal(0, e2);
            Assert.True(I(crease["mesh"]["triangles"]) >= I(plain["mesh"]["triangles"]));
        }

        [Fact]
        public void SimplifyPartitioned_SmallMeshRunsSerially_WithAWarning()
        {
            var (exit, r) = Run("simplify", m.Sphere, m.Path_("ps.obj"), "--max-error", "1e-4", "--partitioned", "--compact");
            Assert.Equal(0, exit);
            Assert.False(B(r["used_partition"]));
            Assert.Contains(r["warnings"].AsArray().Select(S), w => w.Contains("serial"));
        }

        [Fact]
        public void SimplifyPartitioned_OpenMesh_WarnsAboutTheBoundary()
        {
            var (exit, r) = Run("simplify", m.Open, m.Path_("po.obj"), "--max-error", "1e-4", "--partitioned", "--compact");
            Assert.Equal(0, exit);
            Assert.Contains(r["warnings"].AsArray().Select(S), w => w.Contains("boundary"));
        }

        [Fact]
        public void Simplify_WithoutPartitioned_IsUnchanged()
        {
            var (exit, r) = Run("simplify", m.Sphere, m.Path_("sp.obj"), "--ratio", "0.5", "--compact");
            Assert.Equal(0, exit);
            Assert.Null(r["used_partition"]);
        }

        [Theory]
        [InlineData("--ratio", "0.5")]
        [InlineData("--triangles", "100")]
        public void SimplifyPartitioned_NeedsMaxError(string name, string value)
        {
            var (exit, r) = Run("simplify", m.Sphere, m.Path_("pe.obj"), name, value, "--partitioned");
            AssertError(exit, r, "invalid_arguments");
        }

        [Fact]
        public void SimplifyPartitioned_BadThreadsAndError()
        {
            var (e1, r1) = Run("simplify", m.Sphere, m.Path_("pe.obj"), "--max-error", "1e-4", "--partitioned", "--threads", "-1"); AssertError(e1, r1, "invalid_arguments");
            var (e2, r2) = Run("simplify", m.Sphere, m.Path_("pe.obj"), "--max-error", "0", "--partitioned"); AssertError(e2, r2, "invalid_arguments");
            var (e3, r3) = Run("simplify", m.Path_("missing.obj"), m.Path_("pe.obj"), "--max-error", "1e-4", "--partitioned", "--threads", "257"); AssertError(e3, r3, "invalid_arguments");
            var (e4, r4) = Run("simplify", m.Path_("missing.obj"), m.Path_("pe.obj"), "--max-error", "-1", "--partitioned"); AssertError(e4, r4, "invalid_arguments");
        }
    }
}
