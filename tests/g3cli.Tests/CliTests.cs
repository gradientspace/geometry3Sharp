using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using g3;
using static g3cli.Tests.TestMeshes;

namespace g3cli.Tests
{
    public class CliTests : IClassFixture<TestMeshes>
    {
        readonly TestMeshes m;
        public CliTests(TestMeshes meshes) { m = meshes; }

        static void AssertOk(int exit, JsonObject r)
        {
            Assert.True(exit == 0, r.ToJsonString());
            Assert.Equal("ok", S(r["status"]));
            Assert.Equal("ok", S(r["code"]));
        }

        static void AssertError(int exit, JsonObject r, string code, int expectedExit)
        {
            Assert.Equal("error", S(r["status"]));
            Assert.Equal(code, S(r["code"]));
            Assert.False(string.IsNullOrEmpty(S(r["message"])));
            Assert.Equal(expectedExit, exit);
        }

        static void AssertCleanCube(JsonNode mesh, double volume)
        {
            Assert.True(B(mesh["closed"]), mesh.ToJsonString());
            Assert.True(B(mesh["clean"]), mesh.ToJsonString());
            Assert.Equal(0, I(mesh["self_intersections"]));
            Assert.InRange(D(mesh["volume"]), volume - 1e-6, volume + 1e-6);
        }


        // ---- measure ----

        [Fact]
        public void Measure_Cube()
        {
            var (exit, r) = Run("measure", m.Cube);
            AssertOk(exit, r);
            JsonNode mesh = r["mesh"];
            Assert.Equal(8, I(mesh["vertices"]));
            Assert.Equal(12, I(mesh["triangles"]));
            Assert.Equal(1, I(mesh["components"]));
            Assert.Equal(0, I(mesh["genus"]));
            Assert.True(B(mesh["winding_closed"]));
            Assert.InRange(D(mesh["area"]), 24 - 1e-9, 24 + 1e-9);
            Assert.Equal(-1, D(mesh["bounds"]["min"][0]), 9);
            Assert.Equal(2, D(mesh["bounds"]["size"][2]), 9);
            AssertCleanCube(mesh, 8);
            Assert.Null(mesh["not_clean_reason"]);
            Assert.Null(mesh["not_clean_reasons"]);
        }

        [Fact]
        public void Measure_OpenAndSelfIntersecting()
        {
            var (exit, r) = Run("measure", m.Open);
            AssertOk(exit, r);
            Assert.False(B(r["mesh"]["closed"]));
            Assert.Null(r["mesh"]["volume"]);
            Assert.Equal("not closed", S(r["mesh"]["not_clean_reason"]));

            (exit, r) = Run("measure", m.Overlapping);
            AssertOk(exit, r);
            Assert.True(B(r["mesh"]["closed"]));
            Assert.Equal(2, I(r["mesh"]["components"]));
            Assert.True(I(r["mesh"]["self_intersections"]) > 0);
            Assert.Equal("self-intersections", S(r["mesh"]["not_clean_reason"]));
            Assert.Equal("self-intersections", S(r["mesh"]["not_clean_reasons"]));

            // two defects: not_clean_reason names the first, not_clean_reasons both
            (exit, r) = Run("measure", m.InvertedOverlapping);
            AssertOk(exit, r);
            Assert.Equal(2, I(r["mesh"]["inverted_components"]));
            Assert.Equal("inside-out components", S(r["mesh"]["not_clean_reason"]));
            Assert.Equal("inside-out components, self-intersections", S(r["mesh"]["not_clean_reasons"]));

            (exit, r) = Run("measure", m.Flipped);
            AssertOk(exit, r);
            Assert.True(B(r["mesh"]["closed"]));
            Assert.True(I(r["mesh"]["inconsistent_orientation_edges"]) > 0);
            Assert.Equal("inconsistent orientation", S(r["mesh"]["not_clean_reason"]));
            Assert.False(B(r["mesh"]["clean"]));

            (exit, r) = Run("measure", m.Overlapping, "--no-self-intersections");
            AssertOk(exit, r);
            Assert.Null(r["mesh"]["self_intersections"]);
            Assert.False(B(r["mesh"]["clean"]));
        }

        [Fact]
        public void Measure_Hausdorff()
        {
            var (exit, r) = Run("measure", m.Cube, "--compare", m.Shifted, "--tolerance", "1e-6");
            AssertOk(exit, r);
            JsonNode h = r["hausdorff"];
            Assert.True(B(h["converged"]));
            Assert.InRange(D(h["lower_bound"]), 1 - 1e-6, 1 + 1e-9);
            Assert.InRange(D(h["distance"]), 1 - 1e-9, 1 + 1e-5);
        }


        // ---- convert ----

        [Theory]
        [InlineData("stl")]
        [InlineData("obj")]
        [InlineData("off")]
        [InlineData("ply")]
        [InlineData("3mf")]
        [InlineData("glb")]
        [InlineData("gltf")]
        [InlineData("g3mesh")]
        public void Convert_RoundTrip(string format)
        {
            string output = m.Path_("roundtrip." + format);
            var (exit, r) = Run("convert", m.Cube, output);
            AssertOk(exit, r);
            Assert.Equal(12, I(r["triangles"]));
            Assert.True(File.Exists(output));

            // and back to OBJ
            string back = m.Path_("roundtrip_" + format + ".obj");
            (exit, r) = Run("convert", output, back);
            AssertOk(exit, r);

            (exit, r) = Run("measure", back);
            AssertOk(exit, r);
            Assert.Equal(12, I(r["mesh"]["triangles"]));
            Assert.Equal(8, I(r["mesh"]["vertices"]));
            AssertCleanCube(r["mesh"], 8);
        }

        // ---- uv ----

        static string WriteTorus(TestMeshes m)
        {
            var torus = new g3.DMesh3();
            int nu = 32, nv = 12;
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    double u = 2 * Math.PI * i / nu, v = 2 * Math.PI * j / nv;
                    torus.AppendVertex(new g3.Vector3d((2 + 0.7 * Math.Cos(v)) * Math.Cos(u), (2 + 0.7 * Math.Cos(v)) * Math.Sin(u), 0.7 * Math.Sin(v)));
                }
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    int a = i * nv + j, b = ((i + 1) % nu) * nv + j, c = ((i + 1) % nu) * nv + (j + 1) % nv, d = i * nv + (j + 1) % nv;
                    torus.AppendTriangle(a, b, c);
                    torus.AppendTriangle(a, c, d);
                }
            string path = m.Path_("torus.obj");
            g3.StandardMeshWriter.WriteMesh(path, torus, g3.WriteOptions.Defaults);
            return path;
        }

        [Fact]
        public void Uv_TorusAndSphere_OverlapFreeAtlas()
        {
            foreach (string input in new[] { WriteTorus(m), m.Sphere, m.Cube }) {
                string output = m.Path_(Path.GetFileNameWithoutExtension(input) + "_atlas.g3mesh");
                var (exit, r) = Run("uv", input, output);
                AssertOk(exit, r);
                Assert.Equal("success", S(r["atlas_status"]));
                Assert.Equal(0, I(r["overlapping_pairs"]));
                Assert.Equal(0, I(r["inverted_triangles"]));
                Assert.Equal(0, I(r["distortion"]["flipped_triangles"]));
                Assert.Equal(0, I(r["float_rounding_defects"]));
                Assert.True(D(r["distortion"]["mean_area"]) < 0.25);
                Assert.True(I(r["charts"]) >= 1);
                Assert.True(D(r["seam_length"]) > 0);
                // the default padding fits: kept (at least 0.005), not lowered
                Assert.True(D(r["achieved_padding"]) >= 0.005, "achieved padding " + D(r["achieved_padding"]));
                Assert.False(r["padding_lowered"].GetValue<bool>());
                Assert.Empty(r["warnings"].AsArray());
                // the written mesh has the UVs, and the input's triangles
                g3.DMesh3 atlas = g3.StandardMeshReader.ReadMesh(output);
                Assert.True(atlas.HasVertexUVs);
                Assert.Equal(I(r["input_mesh"]["triangles"]), atlas.TriangleCount);
                Assert.Equal(I(r["vertices"]), atlas.VertexCount);
                Assert.True(g3.UVOverlap.Compute(atlas).IsInjective);
            }
            // the cube: cones at its corners
            var (e2, r2) = Run("uv", m.Cube, m.Path_("cube_atlas.obj"));
            AssertOk(e2, r2);
            Assert.Equal(8, I(r2["cones"]));
            Assert.Equal(1, I(r2["charts"]));
            Assert.Equal(1, I(r2["chart_methods"]["cones"]));
            Assert.Contains("vt ", File.ReadAllText(m.Path_("cube_atlas.obj")));
        }

        [Fact]
        public void Uv_LimitsAndWarnings()
        {
            // one chart of a sphere exceeds the limits: ok, but reported
            var (exit, r) = Run("uv", m.Sphere, m.Path_("single.obj"), "--method", "single");
            AssertOk(exit, r);
            Assert.Equal("distortion_limit_exceeded", S(r["atlas_status"]));
            Assert.Equal(1, I(r["charts_over_limit"]));
            Assert.Equal(0, I(r["overlapping_pairs"]));
            Assert.NotEmpty(r["warnings"].AsArray());

            // many charts at a padding near its bound: the gap is lowered to fit, reported and warned about
            (exit, r) = Run("uv", WriteTorus(m), m.Path_("padded.obj"), "--method", "charts", "--padding", "0.24");
            AssertOk(exit, r);
            Assert.True(I(r["charts"]) > 1, "charts " + I(r["charts"]));
            Assert.True(r["padding_lowered"].GetValue<bool>());
            Assert.True(D(r["achieved_padding"]) > 0 && D(r["achieved_padding"]) < 0.24, "achieved padding " + D(r["achieved_padding"]));
            Assert.Equal(0, I(r["overlapping_pairs"]));
            Assert.Contains(r["warnings"].AsArray(), w => S(w).Contains("the gap was lowered"));

            // STL does not store UVs
            (exit, r) = Run("uv", m.Cube, m.Path_("atlas.stl"));
            AssertOk(exit, r);
            Assert.Contains(r["warnings"].AsArray(), w => S(w).Contains("does not store UVs"));

            (exit, r) = Run("uv", m.Cube, m.Path_("a.obj"), "--max_charts", "0");
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("uv", m.Cube, m.Path_("a.obj"), "--padding", "0.5");
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("uv", m.Cube, m.Path_("a.obj"), "--method", "magic");
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("uv", m.Empty, m.Path_("a.obj"));
            AssertError(exit, r, "empty_mesh", 1);
        }

        [Fact]
        public void Convert_AsciiStl()
        {
            string output = m.Path_("ascii.stl");
            var (exit, r) = Run("convert", m.Sphere, output, "--binary=false");
            AssertOk(exit, r);
            Assert.StartsWith("solid", File.ReadAllText(output));
            (exit, r) = Run("measure", output, "--compare", m.Sphere, "--tolerance", "1e-7");
            AssertOk(exit, r);
            // ASCII STL stores floats
            Assert.InRange(D(r["hausdorff"]["distance"]), 0, 1e-6);
        }


        // ---- repair ----

        [Theory]
        [InlineData("robust")]
        [InlineData("auto")]
        public void Repair_ClosesOpenCube(string method)
        {
            string output = m.Path_("repaired_" + method + ".stl");
            var (exit, r) = Run("repair", m.Open, output, "--method", method);
            AssertOk(exit, r);
            Assert.False(B(r["input_mesh"]["closed"]));
            AssertCleanCube(r["mesh"], 8);

            (exit, r) = Run("measure", output);
            AssertOk(exit, r);
            AssertCleanCube(r["mesh"], 8);
        }

        [Fact]
        public void Repair_RobustReportsFallback()
        {
            // overlapping shells: MeshAutoRepair keeps the self-intersections, so they are resolved exactly
            var (exit, r) = Run("repair", m.Overlapping, m.Path_("repaired_overlap.obj"), "--solidify-resolution", "64");
            AssertOk(exit, r);
            Assert.True(B(r["used_exact_resolve"]));
            Assert.False(B(r["used_solidify"]));
            Assert.Equal("self-intersections", S(r["fallback_reason"]));
            Assert.True(B(r["mesh"]["closed"]));
            Assert.InRange(D(r["mesh"]["volume"]), 11.5, 12.5);

            // without the exact stage the solidify fallback runs
            (exit, r) = Run("repair", m.Overlapping, m.Path_("repaired_overlap2.obj"), "--solidify-resolution", "64", "--no-exact-resolve");
            AssertOk(exit, r);
            Assert.False(B(r["used_exact_resolve"]));
            Assert.True(B(r["used_solidify"]));
            Assert.Equal("self-intersections", S(r["fallback_reason"]));
            Assert.True(B(r["mesh"]["closed"]));
            Assert.InRange(D(r["mesh"]["volume"]), 11.5, 12.5);
        }


        [Fact]
        public void Repair_RobustWarnsOnAGenusChange()
        {
            // a bar bent around a square whose end runs back into its start: genus 0, its union a ring (genus 1);
            // see MeshRobustRepairTests.BentBarOverlappingItself
            var c = new[] { new Vector2d(0, -2), new Vector2d(2, -2), new Vector2d(2, 2), new Vector2d(-2, 2), new Vector2d(-2, -2), new Vector2d(1, -1.9) };
            double h = 0.5;
            var l = new[] { new Vector2d(0, h), new Vector2d(-h, h), new Vector2d(-h, -h), new Vector2d(h, -h), new Vector2d(h, h), new Vector2d(0.0316, h) };
            var bar = new DMesh3();
            var ids = new int[c.Length, 4];
            for (int i = 0; i < c.Length; ++i) {
                Vector2d a = c[i] - l[i], b = c[i] + l[i];
                ids[i, 0] = bar.AppendVertex(new Vector3d(a.x, a.y, 0)); ids[i, 1] = bar.AppendVertex(new Vector3d(b.x, b.y, 0));
                ids[i, 2] = bar.AppendVertex(new Vector3d(b.x, b.y, 1)); ids[i, 3] = bar.AppendVertex(new Vector3d(a.x, a.y, 1));
            }
            Action<int, int, int, int> quad = (p0, p1, p2, p3) => { bar.AppendTriangle(p0, p1, p2); bar.AppendTriangle(p0, p2, p3); };
            for (int i = 0; i + 1 < c.Length; ++i)
                for (int k = 0; k < 4; ++k)
                    quad(ids[i, k], ids[i + 1, k], ids[i + 1, (k + 1) % 4], ids[i, (k + 1) % 4]);
            int e = c.Length - 1;
            quad(ids[0, 0], ids[0, 3], ids[0, 2], ids[0, 1]);
            quad(ids[e, 0], ids[e, 1], ids[e, 2], ids[e, 3]);
            if (MeshMeasurements.VolumeArea(bar, bar.TriangleIndices(), bar.GetVertex).x < 0)
                bar.ReverseOrientation(false);
            string input = m.Path_("bent_bar.obj");
            StandardMeshWriter.WriteMesh(input, bar, WriteOptions.Defaults);
            var (exit, r) = Run("repair", input, m.Path_("bent_bar_repaired.obj"), "--solidify-resolution", "64");
            AssertOk(exit, r);
            Assert.True(B(r["used_exact_resolve"]));
            Assert.Equal(0, D(r["genus_before"]));
            Assert.Equal(1, D(r["genus_after"]));
            Assert.Contains(r["warnings"].AsArray(), w => w.ToString().Contains("genus from 0 to 1"));
            // no warning where the resolve keeps the genus
            (exit, r) = Run("repair", m.Overlapping, m.Path_("repaired_overlap3.obj"), "--solidify-resolution", "64");
            AssertOk(exit, r);
            Assert.True(r.ContainsKey("genus_before"));
            Assert.Equal(0, D(r["genus_before"]));      // two overlapping spheres: genus 0, kept
            Assert.Equal(0, D(r["genus_after"]));
            Assert.DoesNotContain(r["warnings"].AsArray(), w => w.ToString().Contains("genus"));
        }


        // ---- boolean, resolve ----

        [Theory]
        [InlineData("union", 12.0)]
        [InlineData("intersection", 4.0)]
        [InlineData("difference", 4.0)]
        public void Boolean_Cubes(string op, double volume)
        {
            string output = m.Path_("bool_" + op + ".obj");
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, output, "--op", op);
            AssertOk(exit, r);
            Assert.True(B(r["exact_winding_a"]));
            Assert.True(I(r["boolean"]["intersecting_pairs"]) > 0);
            // the result is repaired after the rounding (ExactMeshBoolean.SafeRounding, the default) and verified clean
            Assert.True(B(r["boolean"]["safe_rounding"]));
            Assert.True(B(r["boolean"]["rounding_clean"]));
            AssertCleanCube(r["mesh"], volume);

            (exit, r) = Run("measure", output);
            AssertOk(exit, r);
            AssertCleanCube(r["mesh"], volume);
        }

        [Theory]
        [InlineData("union", 20.0, 2)]
        [InlineData("difference", 4.0, 1)]
        [InlineData("at_least", 4.0, 1)]
        public void Boolean_MoreThanTwoInputs(string op, double volume, int components)
        {
            // cube, shifted cube (overlap 4) and a disjoint cube in one operation
            string output = m.Path_("nary_" + op + ".obj");
            var args = new List<string>() { "boolean", m.Cube, m.Shifted, output, "--op", op, "--more", m.Far };
            if (op == "at_least")
                args.AddRange(new[] { "--k", "2" });
            var (exit, r) = Run(args.ToArray());
            AssertOk(exit, r);
            Assert.Equal(3, r["inputs"].AsArray().Count);
            Assert.Equal(new[] { true, true, true }, r["exact_winding"].AsArray().Select(B).ToArray());
            Assert.Equal(components, I(r["mesh"]["components"]));
            AssertCleanCube(r["mesh"], volume);
        }

        [Fact]
        public void Boolean_MoreThanTwoInputs_IntersectionAndErrors()
        {
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("i3.obj"), "--op", "intersection", "--more", m.Far + ";" + m.Cube);
            AssertOk(exit, r);
            Assert.Equal(4, r["inputs"].AsArray().Count);
            Assert.True(B(r["empty_result"]));
            // k: needed for at_least, at least 1, not with other operations
            (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("x.obj"), "--op", "at_least");
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("x.obj"), "--op", "at_least", "--k", "0");
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("x.obj"), "--op", "union", "--k", "2");
            AssertError(exit, r, "invalid_arguments", 2);
            // k beyond the number of inputs: an empty result, with a warning
            (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("k3.obj"), "--op", "at_least", "--k", "3");
            AssertOk(exit, r);
            Assert.True(B(r["empty_result"]));
            Assert.Contains(r["warnings"].AsArray(), w => S(w).Contains("more than the 2 inputs"));
            // an open third input, rejected on request: the status is in the message
            (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("x.obj"), "--op", "union", "--more", m.Open, "--allow-open=false");
            AssertError(exit, r, "operation_failed", 1);
            Assert.Contains("OpenInput", S(r["message"]));
            (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("x.obj"), "--op", "union", "--more", m.Garbage);
            AssertError(exit, r, "read_error", 3);
            Assert.False(File.Exists(m.Path_("x.obj")));
        }

        [Fact]
        public void Boolean_OpenInput_RefusedByDefault_AcceptedWithAllowOpen()
        {
            // the default follows ExactMeshBoolean.AllowOpenMeshes (false since 2026-11-23, #1211): the error names the open input
            string output = m.Path_("open_default.obj");
            var (exit, r) = Run("boolean", m.Open, m.Shifted, output, "--op", "union");
            AssertError(exit, r, "operation_failed", 1);
            Assert.Contains("OpenInput", S(r["message"]));
            Assert.Contains("input mesh 0 is not closed", S(r["message"]));
            Assert.False(File.Exists(output));
            // as the second input, and in an n-ary boolean
            (exit, r) = Run("boolean", m.Shifted, m.Open, output, "--op", "difference");
            AssertError(exit, r, "operation_failed", 1);
            Assert.Contains("input mesh 1 is not closed", S(r["message"]));
            (exit, r) = Run("boolean", m.Cube, m.Shifted, output, "--op", "union", "--more", m.Open);
            AssertError(exit, r, "operation_failed", 1);
            Assert.Contains("input mesh 2 is not closed", S(r["message"]));
            Assert.False(File.Exists(output));
            // stated: the open input is classified by the generalized winding number, and the result is written
            (exit, r) = Run("boolean", m.Open, m.Shifted, output, "--op", "union", "--allow-open");
            AssertOk(exit, r);
            Assert.False(B(r["exact_winding_a"]));
            Assert.True(File.Exists(output));
            (exit, r) = Run("boolean", m.Open, m.Shifted, m.Path_("open_true.obj"), "--op", "union", "--allow-open=true");
            AssertOk(exit, r);
            // resolve repairs one mesh: an open input is taken as before
            (exit, r) = Run("resolve", m.Open, m.Path_("open_resolved.obj"));
            AssertOk(exit, r);
            // the schema states the default
            Assert.False(B(Commands.Find("boolean").InputSchema()["properties"]["allow_open"]["default"]));
        }

        [Fact]
        public void Boolean_OpenInputRejectedOnRequest()
        {
            var (exit, r) = Run("boolean", "--a", m.Open, "--b", m.Shifted, "--output", m.Path_("x.obj"), "--op", "union", "--allow-open=false");
            AssertError(exit, r, "operation_failed", 1);
            Assert.Contains("closed", S(r["message"]));
            Assert.False(File.Exists(m.Path_("x.obj")));
        }

        [Fact]
        public void Boolean_DisjointIntersectionIsEmpty()
        {
            var (exit, r) = Run("boolean", m.Cube, m.Far, m.Path_("empty_int.obj"), "--op", "intersection");
            AssertOk(exit, r);
            Assert.True(B(r["empty_result"]));
            Assert.Equal(0, I(r["mesh"]["triangles"]));

            (exit, r) = Run("boolean", m.Cube, m.Far, m.Path_("disjoint_union.obj"), "--op", "union");
            AssertOk(exit, r);
            Assert.Equal(2, I(r["mesh"]["components"]));
            AssertCleanCube(r["mesh"], 16);
        }

        [Fact]
        public void Resolve_OverlappingCubes()
        {
            string output = m.Path_("resolved.ply");
            var (exit, r) = Run("resolve", m.Overlapping, output);
            AssertOk(exit, r);
            Assert.True(I(r["input_mesh"]["self_intersections"]) > 0);
            Assert.Equal(1, I(r["mesh"]["components"]));
            AssertCleanCube(r["mesh"], 12);
        }


        // ---- remesh, simplify ----

        [Fact]
        public void Remesh_Sphere()
        {
            string output = m.Path_("remeshed.obj");
            var (exit, r) = Run("remesh", m.Sphere, output, "--edge-length", "0.1", "--iterations", "10", "--deviation");
            AssertOk(exit, r);
            JsonNode mesh = r["mesh"];
            Assert.True(B(mesh["closed"]));
            Assert.True(I(mesh["triangles"]) > I(r["input_mesh"]["triangles"]), "edge length 0.1 should refine");
            Assert.InRange(D(mesh["area"]), D(r["input_mesh"]["area"]) * 0.98, D(r["input_mesh"]["area"]) * 1.02);
            Assert.InRange(D(r["hausdorff"]["distance"]), 0, 0.02);
        }

        [Fact]
        public void Remesh_MinQuality()
        {
            var (exit, r) = Run("remesh", m.Cube, m.Path_("remeshed_cube_q.stl"), "--edge-length", "0.4", "--min-quality", "0.2");
            AssertOk(exit, r);
            Assert.Equal(0.2, D(r["min_quality"]));
            AssertCleanCube(r["mesh"], 8);
            (exit, r) = Run("remesh", m.Cube, m.Path_("remeshed_cube_q0.stl"), "--edge-length", "0.4", "--min-quality", "0");
            AssertOk(exit, r);
            Assert.Equal(0, D(r["min_quality"]));
            (exit, r) = Run("remesh", m.Cube, m.Path_("remeshed_cube_qd.stl"), "--edge-length", "0.4");
            AssertOk(exit, r);
            Assert.Equal(0.2, D(r["min_quality"]));       // the default (benchmarks/RemeshQualityBenchmark)
            (exit, r) = Run("remesh", m.Cube, m.Path_("remeshed_cube_q2.stl"), "--min-quality", "1.5");
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("remesh", m.Cube, m.Path_("remeshed_cube_q3.stl"), "--min-quality", "-0.1");
            AssertError(exit, r, "invalid_arguments", 2);
        }

        // closed thin-walled tube (outer radius 1, wall 0.05, 16 slices, 4 rings, height 3): at edge length 0.8 the walls are folded through each other
        static string WriteTube(TestMeshes m)
        {
            var tube = new g3.DMesh3();
            int slices = 16, rings = 4;
            int[,] o = new int[rings + 1, slices], q = new int[rings + 1, slices];
            for (int r = 0; r <= rings; ++r)
                for (int s = 0; s < slices; ++s) {
                    double a = 2 * Math.PI * s / slices, z = 3.0 * r / rings;
                    o[r, s] = tube.AppendVertex(new g3.Vector3d(Math.Cos(a), Math.Sin(a), z));
                    q[r, s] = tube.AppendVertex(new g3.Vector3d(0.95 * Math.Cos(a), 0.95 * Math.Sin(a), z));
                }
            for (int s = 0; s < slices; ++s) {
                int s1 = (s + 1) % slices;
                for (int r = 0; r < rings; ++r) {
                    tube.AppendTriangle(o[r, s], o[r, s1], o[r + 1, s1]); tube.AppendTriangle(o[r, s], o[r + 1, s1], o[r + 1, s]);
                    tube.AppendTriangle(q[r, s], q[r + 1, s1], q[r, s1]); tube.AppendTriangle(q[r, s], q[r + 1, s], q[r + 1, s1]);
                }
                tube.AppendTriangle(o[rings, s], o[rings, s1], q[rings, s1]); tube.AppendTriangle(o[rings, s], q[rings, s1], q[rings, s]);
                tube.AppendTriangle(o[0, s], q[0, s1], o[0, s1]); tube.AppendTriangle(o[0, s], q[0, s], q[0, s1]);
            }
            string path = m.Path_("tube.stl");
            g3.StandardMeshWriter.WriteMesh(path, tube, g3.WriteOptions.Defaults);
            return path;
        }

        [Fact]
        public void Remesh_Safe_BlocksTheFoldsOfThinWalls_DefaultStaysOff()
        {
            string input = WriteTube(m);
            var (exit, r) = Run("remesh", input, m.Path_("tube_default.stl"), "--edge-length", "0.8");
            AssertOk(exit, r);
            Assert.False(B(r["safe"]));                                   // the default stays off
            Assert.True(I(r["mesh"]["self_intersections"]) > 0, "without --safe the folded walls intersect");
            Assert.Equal(0, I(r["self_intersections_rejected"]));
            (exit, r) = Run("remesh", input, m.Path_("tube_safe.stl"), "--edge-length", "0.8", "--safe");
            AssertOk(exit, r);
            Assert.True(B(r["safe"]));
            Assert.Equal(0.2, D(r["min_quality"]));
            Assert.Equal(0, I(r["mesh"]["self_intersections"]));
            Assert.True(B(r["mesh"]["closed"]));
            Assert.True(I(r["self_intersections_rejected"]) > 0);
            (exit, r) = Run("remesh", input, m.Path_("tube_safe_q.stl"), "--edge-length", "0.8", "--safe", "--min-quality", "0.2");
            AssertOk(exit, r);
            (exit, r) = Run("remesh", input, m.Path_("tube_safe_q5.stl"), "--safe", "--min-quality", "0.5");
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("remesh", input, m.Path_("tube_safe_q0.stl"), "--safe", "--min-quality", "0");
            AssertError(exit, r, "invalid_arguments", 2);
        }

        // an extruded gear with 3 points per flank and fan caps (RemeshQualityBenchmark gear12_3): at its mean edge length
        // the unguarded remesher leaves flat triangles and self-intersections, the default (min_quality 0.2) a clean mesh
        static string WriteGear(TestMeshes m)
        {
            var poly = new List<g3.Vector2d>();
            int teeth = 12;
            for (int k = 0; k < teeth; ++k) {
                double a0 = 2 * Math.PI * k / teeth, da = 2 * Math.PI / teeth;
                foreach (var (f, rr) in new[] { (0.0, 0.8), (0.2, 1.0), (0.5, 1.0), (0.7, 0.8) })
                    poly.Add(rr * new g3.Vector2d(Math.Cos(a0 + f * da), Math.Sin(a0 + f * da)));
            }
            var outline = new List<g3.Vector2d>();
            for (int i = 0; i < poly.Count; ++i)
                for (int k = 0; k < 3; ++k)
                    outline.Add(g3.Vector2d.Lerp(poly[i], poly[(i + 1) % poly.Count], k / 3.0));
            var gear = new g3.DMesh3();
            int n = outline.Count;
            int cb = gear.AppendVertex(new g3.Vector3d(0, 0, 0)), ct = gear.AppendVertex(new g3.Vector3d(0, 0, 0.3));
            int[] b = outline.Select(p => gear.AppendVertex(new g3.Vector3d(p.x, p.y, 0))).ToArray();
            int[] t = outline.Select(p => gear.AppendVertex(new g3.Vector3d(p.x, p.y, 0.3))).ToArray();
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                gear.AppendTriangle(cb, b[j], b[i]); gear.AppendTriangle(ct, t[i], t[j]);
                gear.AppendTriangle(b[i], b[j], t[j]); gear.AppendTriangle(b[i], t[j], t[i]);
            }
            string path = m.Path_("gear.stl");
            g3.StandardMeshWriter.WriteMesh(path, gear, g3.WriteOptions.Defaults);
            return path;
        }

        [Fact]
        public void Remesh_Gear_DefaultIsClean()
        {
            string input = WriteGear(m);
            var (exit, r) = Run("remesh", input, m.Path_("gear_remeshed.stl"));
            AssertOk(exit, r);
            Assert.Equal(0.2, D(r["min_quality"]));
            Assert.True(B(r["mesh"]["closed"]), r.ToJsonString());
            Assert.True(B(r["mesh"]["clean"]), r.ToJsonString());
            Assert.Equal(0, I(r["mesh"]["self_intersections"]));
            // without the guard: not clean (the reason the default is on)
            (exit, r) = Run("remesh", input, m.Path_("gear_remeshed_q0.stl"), "--min-quality", "0");
            AssertOk(exit, r);
            Assert.False(B(r["mesh"]["clean"]), r.ToJsonString());
            Assert.True(I(r["mesh"]["self_intersections"]) > 0);
        }

        [Fact]
        public void Remesh_SharpVertexAngle_KeepsTheConeApex()
        {
            // a cone with 24 slices: its side edges are no creases, so without the option the apex is rounded off
            var cone = new g3.ConeGenerator() { BaseRadius = 1f, Height = 2f, Slices = 24, NoSharedVertices = false }.Generate().MakeDMesh();
            string input = m.Path_("cone24.stl");
            g3.StandardMeshWriter.WriteMesh(input, cone, g3.WriteOptions.Defaults);
            // the default: on (75 degrees)
            var (exit, r) = Run("remesh", input, m.Path_("cone24_pinned.stl"), "--edge-length", "0.15", "--deviation");
            AssertOk(exit, r);
            Assert.Equal(1, I(r["sharp_vertices_pinned"]));
            Assert.True(B(r["mesh"]["closed"]), r.ToJsonString());
            double pinned = D(r["hausdorff"]["distance"]);
            (exit, r) = Run("remesh", input, m.Path_("cone24_default.stl"), "--edge-length", "0.15", "--sharp-vertex-angle", "0", "--deviation");
            AssertOk(exit, r);
            Assert.Equal(0, I(r["sharp_vertices_pinned"]));
            double rounded = D(r["hausdorff"]["distance"]);
            Assert.True(pinned < 0.1 && rounded > 0.2, $"hausdorff {pinned} with, {rounded} without the option");
            (exit, r) = Run("remesh", input, m.Path_("cone24_bad.stl"), "--sharp-vertex-angle", "-1");
            AssertError(exit, r, "invalid_arguments", 2);
        }

        [Fact]
        public void Remesh_BoxKeepsCorners()
        {
            var (exit, r) = Run("remesh", m.Cube, m.Path_("remeshed_cube.stl"), "--edge-length", "0.4", "--deviation");
            AssertOk(exit, r);
            AssertCleanCube(r["mesh"], 8);
            // "distance" is the certified upper bound, within the default tolerance (1e-4 of the diagonal)
            Assert.InRange(D(r["hausdorff"]["lower_bound"]), 0, 1e-6);
            Assert.InRange(D(r["hausdorff"]["distance"]), 0, 1e-3);
        }

        // the tube of Thingi10K 135363 (radius 6.9, walls 0.75, height 33): at its mean edge length 11.6 the walls fold
        // through each other and the remesher turns it inside out unless the passes that do so are rolled back
        static string WriteThinTube(TestMeshes m)
        {
            var tube = new g3.DMesh3();
            int n = 48;
            for (int s = 0; s < n; ++s)
                foreach (double z in new[] { 0.0, 33.0 })
                    foreach (double r in new[] { 6.9, 6.15 }) {
                        double a = 2 * Math.PI * s / n;
                        tube.AppendVertex(new g3.Vector3d(r * Math.Cos(a), r * Math.Sin(a), z));
                    }
            // vertex 4 s + 2 z + wall (wall 0 outer, 1 inner)
            for (int s = 0; s < n; ++s) {
                int o0 = 4 * s, o1 = 4 * ((s + 1) % n);
                tube.AppendTriangle(o0, o1, o1 + 2); tube.AppendTriangle(o0, o1 + 2, o0 + 2);                 // outer wall
                tube.AppendTriangle(o0 + 1, o1 + 3, o1 + 1); tube.AppendTriangle(o0 + 1, o0 + 3, o1 + 3);     // inner wall
                tube.AppendTriangle(o0 + 2, o1 + 2, o1 + 3); tube.AppendTriangle(o0 + 2, o1 + 3, o0 + 3);     // top rim
                tube.AppendTriangle(o0, o1 + 1, o1); tube.AppendTriangle(o0, o0 + 1, o1 + 1);                 // bottom rim
            }
            string path = m.Path_("thin_tube.stl");
            // binary STL (float coordinates): the input these tests were tuned on. Until #1803 the ascii file was read as float
            // too; read as double the tube at 11.6 folds without turning inside out, and no pass is rolled back
            var options = g3.WriteOptions.Defaults;
            options.bWriteBinary = true;
            g3.StandardMeshWriter.WriteMesh(path, tube, options);
            return path;
        }

        [Fact]
        public void Remesh_ThinWalls_WarnsAndKeepsTheOrientation()
        {
            string input = WriteThinTube(m);
            var (exit, r) = Run("measure", input);
            AssertOk(exit, r);
            Assert.True(B(r["mesh"]["closed"]));
            Assert.Equal(0, I(r["mesh"]["inverted_components"]));
            Assert.True(D(r["mesh"]["volume"]) > 0);

            (exit, r) = Run("remesh", input, m.Path_("thin_tube_remeshed.stl"), "--edge-length", "11.6");
            AssertOk(exit, r);
            Assert.True(I(r["rejected_passes"]) > 0, r.ToJsonString());
            Assert.Equal(0, I(r["mesh"]["inverted_components"]));
            Assert.True(D(r["mesh"]["volume"]) > 0);
            var warnings = r["warnings"].AsArray().Select(w => S(w)).ToList();
            Assert.Contains(warnings, w => w.Contains("wall thickness"));
            Assert.Contains(warnings, w => w.Contains("rolled back"));

            // an edge length below the wall thickness: no warning
            (exit, r) = Run("remesh", input, m.Path_("thin_tube_fine.stl"), "--edge-length", "0.5", "--iterations", "2");
            AssertOk(exit, r);
            Assert.Equal(0, I(r["rejected_passes"]));
            Assert.Empty(r["warnings"].AsArray());
        }

        [Fact]
        public void Remesh_ThicknessSizing_KeepsTheThinWalls()
        {
            // the tube of 135363 at its mean edge length 11.6 (walls 0.75): with the edges kept at the wall thickness the
            // walls are refined instead of folded, the volume stays, and there is no thickness warning
            string input = WriteThinTube(m);
            var (exit, r) = Run("measure", input);
            AssertOk(exit, r);
            double v0 = D(r["mesh"]["volume"]);
            (exit, r) = Run("remesh", input, m.Path_("thin_tube_sized.stl"), "--edge-length", "11.6", "--thickness-sizing", "1", "--iterations", "10");
            AssertOk(exit, r);
            Assert.Equal(1.0, D(r["thickness_sizing"]));
            Assert.Equal(0, I(r["rejected_passes"]));
            Assert.True(B(r["mesh"]["closed"]), r.ToJsonString());
            Assert.Equal(0, I(r["mesh"]["inverted_components"]));
            Assert.InRange(D(r["mesh"]["volume"]) / v0, 0.97, 1.03);
            Assert.DoesNotContain(r["warnings"].AsArray().Select(w => S(w)), w => w.Contains("wall thickness"));
            // a large fraction leaves the edges far above the wall: the warning stays
            (exit, r) = Run("remesh", input, m.Path_("thin_tube_sized_8.stl"), "--edge-length", "11.6", "--thickness-sizing", "8", "--iterations", "2");
            AssertOk(exit, r);
            Assert.Contains(r["warnings"].AsArray().Select(w => S(w)), w => w.Contains("wall thickness"));
            (exit, r) = Run("remesh", input, m.Path_("thin_tube_sized_bad.stl"), "--thickness-sizing", "-1");
            AssertError(exit, r, "invalid_arguments", 2);
        }

        [Fact]
        public void Simplify_Sphere()
        {
            var (exit, r) = Run("simplify", m.Sphere, m.Path_("simplified.obj"), "--ratio", "0.25", "--deviation");
            AssertOk(exit, r);
            int input = I(r["input_mesh"]["triangles"]);
            Assert.InRange(I(r["mesh"]["triangles"]), 1, input / 4 + 2);
            Assert.True(B(r["mesh"]["closed"]));
            Assert.InRange(D(r["hausdorff"]["distance"]), 0, 0.1);

            (exit, r) = Run("simplify", m.Sphere, m.Path_("simplified100.stl"), "--triangles", "100");
            AssertOk(exit, r);
            Assert.InRange(I(r["mesh"]["triangles"]), 1, 100);
        }

        [Fact]
        public void Simplify_NeedsExactlyOneTarget()
        {
            var (exit, r) = Run("simplify", m.Sphere, m.Path_("s.obj"));
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("simplify", m.Sphere, m.Path_("s.obj"), "--ratio", "0.5", "--triangles", "10");
            AssertError(exit, r, "invalid_arguments", 2);
            (exit, r) = Run("simplify", m.Sphere, m.Path_("s.obj"), "--ratio", "1.5");
            AssertError(exit, r, "invalid_arguments", 2);
            Assert.False(File.Exists(m.Path_("s.obj")));
        }


        // ---- errors ----

        [Fact]
        public void Errors_Files()
        {
            var (exit, r) = Run("measure", m.Path_("missing.stl"));
            AssertError(exit, r, "read_error", 3);

            (exit, r) = Run("measure", m.Path_("mesh.xyz"));
            AssertError(exit, r, "unknown_format", 3);

            (exit, r) = Run("measure", m.Garbage);
            AssertError(exit, r, "read_error", 3);

            (exit, r) = Run("measure", m.Empty);
            AssertError(exit, r, "empty_mesh", 1);

            (exit, r) = Run("convert", m.Cube, m.Path_("out.xyz"));
            AssertError(exit, r, "unknown_format", 3);

            (exit, r) = Run("convert", m.Cube, Path.Combine(m.Dir, "no", "such", "dir", "out.stl"));
            AssertError(exit, r, "write_error", 4);
        }

        [Fact]
        public void Errors_Arguments()
        {
            var (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("b.obj"));
            AssertError(exit, r, "invalid_arguments", 2);
            Assert.Contains("op", S(r["message"]));

            (exit, r) = Run("boolean", m.Cube, m.Shifted, m.Path_("b.obj"), "--op", "nand");
            AssertError(exit, r, "invalid_arguments", 2);

            (exit, r) = Run("measure", m.Cube, "--bogus", "1");
            AssertError(exit, r, "invalid_arguments", 2);

            (exit, r) = Run("remesh", m.Cube, m.Path_("r.obj"), "--iterations", "many");
            AssertError(exit, r, "invalid_arguments", 2);

            (exit, r) = Run("remesh", m.Cube, m.Path_("r.obj"), "--edge-length", "-1");
            AssertError(exit, r, "invalid_arguments", 2);

            (exit, r) = Run("measure", m.Cube, m.Shifted);
            AssertError(exit, r, "invalid_arguments", 2);

            // the solidify grid of the robust repair grows with the resolution, so it is bounded
            (exit, r) = Run("repair", m.Cube, m.Path_("r.obj"), "--solidify-resolution", "100000");
            AssertError(exit, r, "invalid_arguments", 2);
            Assert.Contains("solidify_resolution", S(r["message"]));

            (exit, r) = Run("frobnicate");
            AssertError(exit, r, "unknown_command", 2);
        }

        [Fact]
        public void Help_ListsCommands()
        {
            var (exit, r) = Run();
            AssertOk(exit, r);
            var names = r["commands"].AsArray().Select(c => S(c["name"])).ToArray();
            Assert.Equal(new[] { "measure", "repair", "boolean", "resolve", "remesh", "simplify", "uv", "convert", "mesh2d", "query2d", "slope", "dgm", "dgm_tin", "cell_volumes", "fidelity", "quality", "deviation", "thickness", "fit", "wrap", "geodesic", "query3d", "polygon2d", "polygon_solids", "curvature", "offset", "hull2d", "tpms", "tetmesh", "quad", "solid_boolean", "solid_boolean_diagnose", "sheet_extend", "sheet_extend_diagnose", "passage_wrap", "mcp" }, names);
            Assert.Equal(3, I(r["result_codes"]["read_error"]));

            (exit, r) = Run("help", "boolean");
            AssertOk(exit, r);
            Assert.True(B(r["arguments"]["op"]["required"]));

            (exit, r) = Run("repair", "--help");
            AssertOk(exit, r);
            Assert.Equal("robust", S(r["arguments"]["method"]["default"]));

            var sw = new StringWriter();
            Assert.Equal(0, Cli.Run(new[] { "version", "--compact" }, sw));
            Assert.Single(sw.ToString().Trim().Split('\n'));
        }
    }
}
