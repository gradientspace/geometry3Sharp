// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using g3;
using gs;

namespace g3cli
{
    /// <summary>
    /// solid_boolean, solid_boolean_diagnose (SolidBooleanPipeline + typed remediations + strict_agent policy)
    /// and sheet_extend, sheet_extend_diagnose (MeshSheetExtension).
    /// </summary>
    public static partial class Commands
    {
        const string SheetFrameLimitNote =
            "Note (#1704): MeshSheetExtension measures the depth limit against the sheet's bounding-box diagonal and " +
            "subdivides outer edges in the input coordinate frame, so boundary cases near the depth limit or an exit-wall " +
            "obstacle (DepthAboveLimit, OuterEdgeInside, InvertedQuad) can depend on orientation; no accepted cut is wrong.";

        // ---- solid_boolean & solid_boolean_diagnose ----

        static void AddSolidBooleanSharedParams(Command c, bool includeExecutionParams)
        {
            c.Params.Add(Input("a", "first input mesh file"));
            c.Params.Add(Input("b", "second input mesh file"));
            if (includeExecutionParams) {
                c.Params.Add(new Param("output", ParamType.String,
                    "output mesh file, the format follows the extension (" + string.Join(", ", MeshFiles.WriteFormats) + "); required unless diagnose_only is true") {
                    Required = false, Positional = true
                });
            }
            c.Params.Add(new Param("op", ParamType.String, "boolean operation: union, intersection, or difference (a minus all others)") {
                Required = true, Enum = new[] { "union", "intersection", "difference" }
            });
            c.Params.Add(new Param("more", ParamType.String, "further input mesh files, separated by ';' (in the order a, b, these)"));
            c.Params.Add(new Param("input_roles", ParamType.String,
                "optional per-input roles separated by ',' or ';' ('solid' or 'sheet', e.g. 'solid,sheet'), in input order; no empty entries. " +
                "Only trailing entries can be omitted: inputs after the last entry stay unstated, so a Difference auto-routes open tools there"));
            c.Params.Add(new Param("uncut_side", ParamType.String,
                "for Difference with sheets: side of components of 'a' untouched by any sheet (SolidBooleanPipeline.UncutSide)") {
                Default = "refuse", Enum = new[] { "refuse", "outside", "inside" }
            });
            c.Params.Add(new Param("input_repair", ParamType.String,
                "how to handle open inputs (SolidBooleanPipeline.InputRepair; default refuse)") {
                Default = "refuse", Enum = new[] { "refuse", "auto_repair", "auto_repair_then_robust", "thicken_open_sheet" }
            });
            c.Params.Add(new Param("open_sheet_half_thickness", ParamType.Number,
                "half-thickness for input_repair=thicken_open_sheet (0 = use relative_open_sheet_half_thickness * diagonal)") { Default = 0.0 });
            c.Params.Add(new Param("relative_open_sheet_half_thickness", ParamType.Number,
                "relative half-thickness fraction for input_repair=thicken_open_sheet when open_sheet_half_thickness == 0") { Default = 0.01 });
            c.Params.Add(new Param("open_sheet_miter_limit", ParamType.Number,
                "miter limit in [1, 1e4] for input_repair=thicken_open_sheet") { Default = 4.0 });
            c.Params.Add(new Param("orientation", ParamType.String,
                "how to handle closed inputs with inconsistent face orientation (SolidBooleanPipeline.Orientation)") {
                Default = "refuse", Enum = new[] { "refuse", "area_majority", "by_nesting" }
            });
            c.Params.Add(new Param("allow_inside_out_inputs", ParamType.Boolean,
                "allow closed inside-out input shells instead of refusing with InsideOutInput (SolidBooleanPipeline.AllowInsideOutInputs)") { Default = false });
            c.Params.Add(new Param("input_grid", ParamType.Number,
                "explicit power-of-two snap grid applied to all inputs before checking (0 = off; SolidBooleanPipeline.InputGrid)") { Default = 0.0 });
            c.Params.Add(new Param("automatic_steps", ParamType.String,
                "comma-separated AutomaticStepModes flags: none, grid, grid_before_fallback, grid_after_rounding_not_clean") {
                Default = "grid_before_fallback,grid_after_rounding_not_clean"
            });
            c.Params.Add(new Param("sheet_extension", ParamType.String,
                "extend short cutting sheet rims up to 5% of diagonal when refused with RimInsideWorkpiece (SolidBooleanPipeline.SheetExtension)") {
                Default = "off", Enum = new[] { "off", "stated_sheets", "also_auto_routed_tools" }
            });
            c.Params.Add(new Param("min_thickness", ParamType.Number,
                "remove output solids thinner than 2*V/A < min_thickness and flag thin inputs (0 = off; SolidBooleanPipeline.MinThickness)") { Default = 0.0 });
            c.Params.Add(new Param("thin_inputs", ParamType.String,
                "handling of inputs thinner than min_thickness (SolidBooleanPipeline.ThinInputs)") {
                Default = "keep", Enum = new[] { "keep", "treat_as_empty", "refuse" }
            });
            if (includeExecutionParams) {
                c.Params.Add(new Param("policy", ParamType.String,
                    "acceptance policy: 'strict_agent' (default on MCP) fails closed with code='policy_refused' and structured remediations[] on empty_after_rounding, solid_not_clean, thin_components_kept > 0, or inputs_with_winding_outside_zero_one; 'default' (default on CLI) returns library Status.Success results as-is") {
                    Enum = new[] { "default", "strict_agent" }
                });
                c.Params.Add(new Param("verification", ParamType.String,
                    "comma-separated VerificationModes flags: none, no_invented_surface, rounding_volume, exact_quantities, topology_preservation, input_intent_guard, standard") {
                    Default = "none"
                });
                c.Params.Add(new Param("max_invented_surface_share", ParamType.Number,
                    "NoInventedSurface maximum allowed invented area share (>= 0; SolidBooleanPipeline.MaxInventedSurfaceShare)") { Default = 0.0 });
                c.Params.Add(new Param("max_rounding_volume_change", ParamType.Number,
                    "RoundingVolume / ExactQuantities maximum allowed relative rounding volume change (>= 0; SolidBooleanPipeline.MaxRoundingVolumeChange)") { Default = 1e-3 });
                c.Params.Add(new Param("batch_union", ParamType.String,
                    "Morton-ordered batched union mode for dense multi-input unions (SolidBooleanPipeline.BatchUnion)") {
                    Default = "off", Enum = new[] { "off", "auto", "force_batched" }
                });
                c.Params.Add(new Param("target_triangle_count", ParamType.Integer,
                    "optional post-boolean reduction criterion: target triangle count (0 = off)") { Default = 0 });
                c.Params.Add(new Param("target_fraction", ParamType.Number,
                    "optional post-boolean reduction criterion: fraction of boolean triangles in (0, 1) (0 = off)") { Default = 0.0 });
                c.Params.Add(new Param("min_edge_length", ParamType.Number,
                    "optional post-boolean reduction criterion: collapse edges shorter than this (0 = off)") { Default = 0.0 });
                c.Params.Add(new Param("max_quadric_error", ParamType.Number,
                    "optional post-boolean reduction criterion: maximum quadric error budget (0 = off)") { Default = 0.0 });
                c.Params.Add(new Param("max_deviation", ParamType.Number,
                    "certified maximum geometric deviation bound for reduction (0 = none)") { Default = 0.0 });
                c.Params.Add(new Param("max_deviation_two_sided", ParamType.Boolean,
                    "enforce two-sided max_deviation during reduction") { Default = false });
                c.Params.Add(new Param("prevent_self_intersections", ParamType.Boolean,
                    "check every collapse against all other triangles during reduction (default true)") { Default = true });
                c.Params.Add(new Param("min_triangle_quality", ParamType.Number,
                    "minimum triangle quality during reduction (0 = off; default 0.02)") { Default = 0.02 });
                c.Params.Add(new Param("pair_contacts", ParamType.Boolean,
                    "collapse touching contact edges with their twin edges during reduction") { Default = false });
                c.Params.Add(new Param("pair_contacts_mode", ParamType.String,
                    "paired contact collapse mode during reduction (SolidBooleanPipeline.PairContactsMode)") {
                    Default = "off", Enum = new[] { "off", "on", "auto" }
                });
                c.Params.Add(new Param("separate_self_contacts", ParamType.Number,
                    "bounded vertex separation distance for touching self-contacts (0 = off; SolidBooleanPipeline.SeparateSelfContacts)") { Default = 0.0 });
                c.Params.Add(new Param("preserve_triangle_groups", ParamType.Boolean,
                    "preserve per-triangle face groups across boolean and reduction") { Default = false });
                c.Params.Add(new Param("max_pieces", ParamType.Integer,
                    "optional ExactMeshBoolean.MaxPieces piece budget override (0 = library default)") { Default = 0 });
                c.Params.Add(new Param("diagnose_only", ParamType.Boolean,
                    "run fast O(V+T) SolidBooleanPipeline.Diagnose() only without running the boolean or writing output; " +
                    "'output' and 'policy' are refused with it (invalid_arguments)") { Default = false });
                c.Params.Add(SelfIntersections());
                c.Params.Add(Binary());
            }
            c.Params.Add(new Param("timeout_ms", ParamType.Integer,
                "optional cooperative cancellation timeout in milliseconds (0 = no extra limit); over MCP the server's --timeout-ms still applies, the shorter one wins"));
        }

        static Command SolidBoolean()
        {
            var c = new Command() {
                Name = "solid_boolean",
                ReadOnly = false,
                Description = "Run SolidBooleanPipeline on two or more meshes with exact classification, SafeRounding, optional verification, " +
                    "optional reduction, and strongly-typed remediations[] on every refusal or actionable warning. " +
                    "Defaults to policy='strict_agent' over MCP (failing closed with code='policy_refused' on empty_after_rounding, " +
                    "solid_not_clean, thin_components_kept > 0, or inputs_with_winding_outside_zero_one) and policy='default' on CLI. " +
                    "Use solid_boolean_diagnose (or --diagnose-only) for fast read-only O(V+T) pre-flight checks.",
            };
            AddSolidBooleanSharedParams(c, includeExecutionParams: true);
            c.Run = args => RunSolidBooleanCore(args, forceDiagnoseOnly: false);
            return c;
        }

        static Command SolidBooleanDiagnose()
        {
            var c = new Command() {
                Name = "solid_boolean_diagnose",
                ReadOnly = true,
                Description = "Read-only O(V+T) pre-flight diagnosis of SolidBooleanPipeline inputs (SolidBooleanPipeline.Diagnose()): " +
                    "reports per-input closedness, boundary edges/loops, orientation flips, inside-out status, coordinate range, " +
                    "3D witnesses, and typed remediations[] without running the boolean or writing files.",
            };
            AddSolidBooleanSharedParams(c, includeExecutionParams: false);
            c.Run = args => RunSolidBooleanCore(args, forceDiagnoseOnly: true);
            return c;
        }

        /// <summary>
        /// Test seam: called on the calling thread with the configured pipeline right before Diagnose() or Compute()
        /// (after the file reads and their cancellation checks), so a test can cancel the token while the pipeline runs.
        /// Thread-static, so parallel tests do not see each other's hooks; null in production.
        /// </summary>
        [ThreadStatic]
        internal static Action<SolidBooleanPipeline> SolidBooleanBeforeRunHook;

        static JsonObject RunSolidBooleanCore(Args args, bool forceDiagnoseOnly)
        {
            bool diagnoseOnly = forceDiagnoseOnly || (args.Has("diagnose_only") && args.Bool("diagnose_only"));
            if (diagnoseOnly && !forceDiagnoseOnly) {
                // diagnose_only writes nothing and applies no acceptance policy: refuse the parameters it would ignore
                if (args.Has("output"))
                    throw new CommandException(ResultCodes.InvalidArguments, "'output' cannot be combined with 'diagnose_only' (diagnose_only writes no file)");
                if (args.Has("policy"))
                    throw new CommandException(ResultCodes.InvalidArguments, "'policy' cannot be combined with 'diagnose_only' (diagnose_only applies no acceptance policy)");
            }
            string outputPath = (!diagnoseOnly && args.Has("output")) ? args.String("output") : null;
            if (!diagnoseOnly) {
                if (string.IsNullOrWhiteSpace(outputPath))
                    throw new CommandException(ResultCodes.InvalidArguments, "'output' is required unless 'diagnose_only' is true");
                MeshFiles.CheckWritable(outputPath);
            }

            string opName = args.String("op");
            ExactMeshBoolean.Operations op = opName == "union" ? ExactMeshBoolean.Operations.Union
                : opName == "intersection" ? ExactMeshBoolean.Operations.Intersection
                : ExactMeshBoolean.Operations.Difference;

            var files = new List<string>() { args.String("a"), args.String("b") };
            if (args.Has("more"))
                files.AddRange(args.String("more").Split(';').Select(f => f.Trim()).Where(f => f.Length > 0));

            List<ExactMeshBoolean.InputRole> roles = null;
            if (args.Has("input_roles") && !string.IsNullOrWhiteSpace(args.String("input_roles"))) {
                roles = ParseInputRoles(args.String("input_roles"), files.Count, "input_roles");
            }

            SolidBooleanPipeline.AutomaticStepModes autoSteps = ParseAutomaticSteps(args.String("automatic_steps"));
            SolidBooleanPipeline.VerificationModes verification = forceDiagnoseOnly
                ? SolidBooleanPipeline.VerificationModes.None
                : ParseVerificationModes(args.String("verification"));

            double openSheetHalfThickness = args.Number("open_sheet_half_thickness");
            if (!(openSheetHalfThickness >= 0))
                throw new CommandException(ResultCodes.InvalidArguments, "'open_sheet_half_thickness' must be >= 0");
            double relOpenSheetHalfThickness = args.Number("relative_open_sheet_half_thickness");
            if (!(relOpenSheetHalfThickness > 0))
                throw new CommandException(ResultCodes.InvalidArguments, "'relative_open_sheet_half_thickness' must be > 0");
            double openSheetMiterLimit = args.Number("open_sheet_miter_limit");
            if (!(openSheetMiterLimit >= 1.0 && openSheetMiterLimit <= 1e4))
                throw new CommandException(ResultCodes.InvalidArguments, "'open_sheet_miter_limit' must be in [1, 1e4]");
            double inputGrid = args.Number("input_grid");
            if (!(inputGrid >= 0) || (inputGrid > 0 && !IsExactPowerOfTwo(inputGrid)))
                throw new CommandException(ResultCodes.InvalidArguments, "'input_grid' must be 0 or a positive power of two");
            double minThickness = args.Number("min_thickness");
            if (!(minThickness >= 0))
                throw new CommandException(ResultCodes.InvalidArguments, "'min_thickness' must be >= 0");

            int maxPieces = 0;
            double maxInventedShare = 0, maxRoundingVolChange = 1e-3, targetFraction = 0, minEdgeLength = 0, maxQuadricError = 0, maxDeviation = 0, minTriQuality = 0.02, separateSelfContacts = 0;
            int targetTriCount = 0;
            if (!forceDiagnoseOnly) {
                maxPieces = args.Has("max_pieces") ? args.Integer("max_pieces") : 0;
                if (maxPieces < 0)
                    throw new CommandException(ResultCodes.InvalidArguments, "'max_pieces' must be >= 0");
                maxInventedShare = args.Number("max_invented_surface_share");
                if (!(maxInventedShare >= 0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'max_invented_surface_share' must be >= 0");
                maxRoundingVolChange = args.Number("max_rounding_volume_change");
                if (!(maxRoundingVolChange >= 0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'max_rounding_volume_change' must be >= 0");
                targetTriCount = args.Integer("target_triangle_count");
                if (targetTriCount < 0)
                    throw new CommandException(ResultCodes.InvalidArguments, "'target_triangle_count' must be >= 0");
                targetFraction = args.Number("target_fraction");
                if (!(targetFraction >= 0 && targetFraction < 1.0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'target_fraction' must be in [0, 1)");
                minEdgeLength = args.Number("min_edge_length");
                if (!(minEdgeLength >= 0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'min_edge_length' must be >= 0");
                maxQuadricError = args.Number("max_quadric_error");
                if (!(maxQuadricError >= 0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'max_quadric_error' must be >= 0");
                maxDeviation = args.Number("max_deviation");
                if (!(maxDeviation >= 0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'max_deviation' must be >= 0");
                minTriQuality = args.Number("min_triangle_quality");
                if (!(minTriQuality >= 0 && minTriQuality <= 1.0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'min_triangle_quality' must be in [0, 1]");
                separateSelfContacts = args.Number("separate_self_contacts");
                if (!(separateSelfContacts >= 0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'separate_self_contacts' must be >= 0");
            }

            string policy = forceDiagnoseOnly
                ? "default"
                : (args.Has("policy") ? args.String("policy") : (args.IsMcp ? "strict_agent" : "default"));

            args.Cancellation.ThrowIfCancellationRequested();
            var warnings = new List<string>();
            var meshes = new List<DMesh3>(files.Count);
            foreach (string f in files) {
                args.Cancellation.ThrowIfCancellationRequested();
                meshes.Add(MeshFiles.Read(f, warnings));
            }
            args.Cancellation.ThrowIfCancellationRequested();

            var pipe = new SolidBooleanPipeline(meshes, op) {
                InputRoles = roles,
                UncutSide = ParseEnumSnake<ExactMeshBoolean.SheetUncutSides>(args.String("uncut_side"), "uncut_side"),
                InputRepair = ParseEnumSnake<SolidBooleanPipeline.InputRepairModes>(args.String("input_repair"), "input_repair"),
                OpenSheetHalfThickness = openSheetHalfThickness,
                RelativeOpenSheetHalfThickness = relOpenSheetHalfThickness,
                OpenSheetMiterLimit = openSheetMiterLimit,
                Orientation = ParseEnumSnake<ExactMeshBoolean.OrientationModes>(args.String("orientation"), "orientation"),
                AllowInsideOutInputs = args.Bool("allow_inside_out_inputs"),
                InputGrid = inputGrid,
                AutomaticSteps = autoSteps,
                SheetExtension = ParseEnumSnake<SolidBooleanPipeline.SheetExtensionModes>(args.String("sheet_extension"), "sheet_extension"),
                MinThickness = minThickness,
                ThinInputs = ParseEnumSnake<SolidBooleanPipeline.ThinInputModes>(args.String("thin_inputs"), "thin_inputs"),
                Cancellation = args.Cancellation,
            };

            if (!forceDiagnoseOnly) {
                pipe.Verification = verification;
                pipe.MaxInventedSurfaceShare = maxInventedShare;
                pipe.MaxRoundingVolumeChange = maxRoundingVolChange;
                pipe.BatchUnion = ParseEnumSnake<SolidBooleanPipeline.BatchUnionModes>(args.String("batch_union"), "batch_union");
                pipe.TargetTriangleCount = targetTriCount;
                pipe.TargetFraction = targetFraction;
                pipe.MinEdgeLength = minEdgeLength;
                pipe.MaxQuadricError = maxQuadricError;
                pipe.MaxDeviation = maxDeviation;
                pipe.MaxDeviationTwoSided = args.Bool("max_deviation_two_sided");
                pipe.PreventSelfIntersections = args.Bool("prevent_self_intersections");
                pipe.MinTriangleQuality = minTriQuality;
                pipe.PairContacts = args.Bool("pair_contacts");
                pipe.PairContactsMode = ParseEnumSnake<SolidBooleanPipeline.PairContactsModes>(args.String("pair_contacts_mode"), "pair_contacts_mode");
                pipe.SeparateSelfContacts = separateSelfContacts;
                pipe.PreserveTriangleGroups = args.Bool("preserve_triangle_groups");
                if (maxPieces > 0)
                    pipe.ConfigureBoolean = b => b.MaxPieces = maxPieces;
            }

            SolidBooleanBeforeRunHook?.Invoke(pipe);
            if (diagnoseOnly) {
                bool wouldSucceed = pipe.Diagnose();
                var diagOut = new JsonObject() {
                    ["a"] = args.String("a"),
                    ["b"] = args.String("b"),
                    ["inputs"] = new JsonArray(files.Select(f => (JsonNode)f).ToArray()),
                    ["op"] = opName,
                    ["diagnosed"] = true,
                    ["would_succeed"] = wouldSucceed,
                    ["pipeline_status"] = ToSnake(pipe.Status.ToString()),
                    ["error"] = pipe.Error,
                    ["input_diagnostics"] = SerializeInputDiagnostics(pipe.Report.InputDiagnostics),
                    ["remediations"] = SerializeRemediations(pipe.Report.Remediations, files.Count, maxPieces, roles, autoSteps),
                    ["warnings"] = Warnings(warnings),
                };
                if (pipe.Status == SolidBooleanPipeline.PipelineStatus.Cancelled) {
                    throw new CommandException(ResultCodes.Cancelled,
                        pipe.Error ?? "solid_boolean_diagnose cancelled", diagOut);
                }
                return diagOut;
            }

            bool ok = pipe.Compute();
            if (!ok) {
                string failCode = pipe.Status == SolidBooleanPipeline.PipelineStatus.Cancelled
                    ? ResultCodes.Cancelled
                    : ResultCodes.OperationFailed;
                var failData = new JsonObject() {
                    ["a"] = args.String("a"),
                    ["b"] = args.String("b"),
                    ["inputs"] = new JsonArray(files.Select(f => (JsonNode)f).ToArray()),
                    ["op"] = opName,
                    ["policy"] = policy,
                    ["pipeline_status"] = ToSnake(pipe.Status.ToString()),
                    ["boolean_status"] = ToSnake(pipe.BooleanStatus.ToString()),
                    ["sheet_reason"] = ToSnake(pipe.SheetReason.ToString()),
                    ["result_kind"] = ToSnake(pipe.Report.ResultKind.ToString()),
                    ["report"] = SerializeSolidBooleanReport(pipe.Report),
                    ["input_diagnostics"] = SerializeInputDiagnostics(pipe.Report.InputDiagnostics),
                    ["remediations"] = SerializeRemediations(pipe.Report.Remediations, files.Count, maxPieces, roles, autoSteps),
                    ["warnings"] = Warnings(warnings),
                };
                throw new CommandException(failCode,
                    $"solid_boolean failed ({ToSnake(pipe.Status.ToString())}): {pipe.Error}", failData);
            }

            // strict_agent policy gate (fail closed BEFORE writing output)
            if (policy == "strict_agent") {
                var reasons = StrictAgentRefusalReasons(pipe.Report);
                if (reasons.Count > 0) {
                    var policyData = new JsonObject() {
                        ["a"] = args.String("a"),
                        ["b"] = args.String("b"),
                        ["inputs"] = new JsonArray(files.Select(f => (JsonNode)f).ToArray()),
                        ["op"] = opName,
                        ["policy"] = policy,
                        ["policy_reasons"] = new JsonArray(reasons.Select(r => (JsonNode)r).ToArray()),
                        ["pipeline_status"] = ToSnake(pipe.Status.ToString()),
                        ["result_kind"] = ToSnake(pipe.Report.ResultKind.ToString()),
                        ["report"] = SerializeSolidBooleanReport(pipe.Report),
                        ["input_diagnostics"] = SerializeInputDiagnostics(pipe.Report.InputDiagnostics),
                        ["remediations"] = SerializeRemediations(pipe.Report.Remediations, files.Count, maxPieces, roles, autoSteps),
                        ["warnings"] = Warnings(warnings),
                    };
                    throw new CommandException(ResultCodes.PolicyRefused,
                        "strict_agent policy refused result: " + string.Join("; ", reasons), policyData);
                }
            }

            args.Cancellation.ThrowIfCancellationRequested();
            MeshFiles.Write(outputPath, pipe.Result, args.Bool("binary"), groups: pipe.PreserveTriangleGroups, warnings: warnings);
            var o = new JsonObject() {
                ["a"] = args.String("a"),
                ["b"] = args.String("b"),
                ["output"] = outputPath,
                ["inputs"] = new JsonArray(files.Select(f => (JsonNode)f).ToArray()),
                ["op"] = opName,
                ["policy"] = policy,
                ["pipeline_status"] = ToSnake(pipe.Status.ToString()),
                ["result_kind"] = ToSnake(pipe.Report.ResultKind.ToString()),
                ["empty_result"] = pipe.Result.TriangleCount == 0,
                ["report"] = SerializeSolidBooleanReport(pipe.Report),
                ["input_diagnostics"] = SerializeInputDiagnostics(pipe.Report.InputDiagnostics),
                ["remediations"] = SerializeRemediations(pipe.Report.Remediations, files.Count, maxPieces, roles, autoSteps),
                ["mesh"] = MeshReport.Metrics(pipe.Result, args.Bool("self_intersections")),
                ["warnings"] = Warnings(warnings),
            };
            return o;
        }

        static List<string> StrictAgentRefusalReasons(SolidBooleanReport rep)
        {
            var reasons = new List<string>();
            if (rep.ResultKind == SolidBooleanResultKind.EmptyAfterRounding)
                reasons.Add("result_kind is empty_after_rounding");
            if (rep.ResultKind == SolidBooleanResultKind.SolidNotClean)
                reasons.Add($"result_kind is solid_not_clean ({rep.NotCleanReason})");
            if (rep.ThinComponentsKept > 0)
                reasons.Add($"thin_components_kept is {rep.ThinComponentsKept}");
            if (rep.InputsWithWindingOutsideZeroOne.Count > 0)
                reasons.Add("inputs_with_winding_outside_zero_one: [" + string.Join(", ", rep.InputsWithWindingOutsideZeroOne) + "]");
            return reasons;
        }

        // ---- sheet_extend & sheet_extend_diagnose ----

        static void AddSheetExtendSharedParams(Command c, bool includeExecutionParams)
        {
            c.Params.Add(Input("sheet", "open cutting sheet mesh file"));
            c.Params.Add(Input("workpiece", "closed workpiece mesh file"));
            if (includeExecutionParams) {
                c.Params.Add(new Param("output", ParamType.String,
                    "output extended sheet mesh file (" + string.Join(", ", MeshFiles.WriteFormats) + "); required unless diagnose_only is true") {
                    Required = false, Positional = true
                });
            }
            c.Params.Add(new Param("other_tools", ParamType.String, "optional other tool mesh files separated by ';' (the strip may meet none of them)"));
            c.Params.Add(new Param("other_roles", ParamType.String, "optional roles for other_tools separated by ',' or ';' ('solid' or 'sheet')"));
            c.Params.Add(new Param("max_extension", ParamType.Number, "maximum rim depth as a share of sheet diagonal (default 0.05; MeshSheetExtension.MaxExtension)") { Default = 0.05 });
            c.Params.Add(new Param("max_overshoot", ParamType.Number, "overshoot cap beyond the exit as a share of sheet diagonal (default 0.01)") { Default = 0.01 });
            c.Params.Add(new Param("min_overshoot_units", ParamType.Number, "minimum overshoot in ulps of largest coordinate (default 1024)") { Default = 1024.0 });
            c.Params.Add(new Param("delta_min", ParamType.Number, "minimum tilt delta in radians (default 0.05)") { Default = 0.05 });
            c.Params.Add(new Param("angle_margin", ParamType.Number, "exit angle margin in radians above delta (default 0.05)") { Default = 0.05 });
            c.Params.Add(new Param("max_u_over_smaller_part", ParamType.Number, "optional finite upper bound (>= 0) on U relative to smaller cut part (omitted = unlimited)"));
            c.Params.Add(new Param("max_subdivision_depth", ParamType.Integer, "maximum subdivision depth of outer strip edges (default 14)") { Default = 14 });
            c.Params.Add(new Param("diagnosis_samples", ParamType.Integer, "sampled points per inside rim edge stretch (default 8)") { Default = 8 });
            c.Params.Add(new Param("uncut_side", ParamType.String, "uncut component side passed to sheet-role verification cut") {
                Default = "refuse", Enum = new[] { "refuse", "outside", "inside" }
            });
            c.Params.Add(new Param("verify_with_sheet_role", ParamType.Boolean, "run final sheet-role Difference verification cut (default true)") { Default = true });
            if (includeExecutionParams) {
                c.Params.Add(new Param("diagnose_only", ParamType.Boolean, "run MeshSheetExtension.Diagnose() only without building a strip or writing output") { Default = false });
                c.Params.Add(SelfIntersections());
                c.Params.Add(Binary());
            }
            c.Params.Add(new Param("timeout_ms", ParamType.Integer,
                "optional timeout in milliseconds (0 = no extra limit), checked between steps only (file reads, before and after the extension, " +
                "before the write): it does not stop a running extension (MeshSheetExtension takes no cancellation token)"));
        }

        static Command SheetExtend()
        {
            var c = new Command() {
                Name = "sheet_extend",
                ReadOnly = false,
                Description = "Continue the free rim of an open cutting sheet that stops just short of a closed workpiece's surface " +
                    "up to that surface (MeshSheetExtension.Compute()). Returns runs[], u_relative_to_workpiece, max_depth_relative, " +
                    "witness_point, and extension_status. " + SheetFrameLimitNote,
            };
            AddSheetExtendSharedParams(c, includeExecutionParams: true);
            c.Run = args => RunSheetExtendCore(args, forceDiagnoseOnly: false);
            return c;
        }

        static Command SheetExtendDiagnose()
        {
            var c = new Command() {
                Name = "sheet_extend_diagnose",
                ReadOnly = true,
                Description = "Read-only diagnosis of an open cutting sheet's rim inside a closed workpiece (MeshSheetExtension.Diagnose()): " +
                    "reports runs[], max_depth_relative, u_relative_to_workpiece, and 3D witnesses without building a strip or writing files. " + SheetFrameLimitNote,
            };
            AddSheetExtendSharedParams(c, includeExecutionParams: false);
            c.Run = args => RunSheetExtendCore(args, forceDiagnoseOnly: true);
            return c;
        }

        static JsonObject RunSheetExtendCore(Args args, bool forceDiagnoseOnly)
        {
            bool diagnoseOnly = forceDiagnoseOnly || (args.Has("diagnose_only") && args.Bool("diagnose_only"));
            string outputPath = (!diagnoseOnly && args.Has("output")) ? args.String("output") : null;
            if (!diagnoseOnly) {
                if (string.IsNullOrWhiteSpace(outputPath))
                    throw new CommandException(ResultCodes.InvalidArguments, "'output' is required unless 'diagnose_only' is true");
                MeshFiles.CheckWritable(outputPath);
            }

            double maxExtension = args.Number("max_extension");
            if (!(maxExtension > 0))
                throw new CommandException(ResultCodes.InvalidArguments, "'max_extension' must be > 0");
            double maxOvershoot = args.Number("max_overshoot");
            if (!(maxOvershoot >= 0))
                throw new CommandException(ResultCodes.InvalidArguments, "'max_overshoot' must be >= 0");
            double minOvershootUnits = args.Number("min_overshoot_units");
            if (!(minOvershootUnits >= 0))
                throw new CommandException(ResultCodes.InvalidArguments, "'min_overshoot_units' must be >= 0");
            double deltaMin = args.Number("delta_min");
            if (!(deltaMin >= 0 && deltaMin < Math.PI / 2))
                throw new CommandException(ResultCodes.InvalidArguments, "'delta_min' must be in [0, pi/2)");
            double angleMargin = args.Number("angle_margin");
            if (!(angleMargin >= 0 && deltaMin + angleMargin < Math.PI / 2))
                throw new CommandException(ResultCodes.InvalidArguments, "'angle_margin' must be >= 0 and delta_min + angle_margin < pi/2");
            int maxSubdivisionDepth = args.Integer("max_subdivision_depth");
            if (maxSubdivisionDepth < 0 || maxSubdivisionDepth > 24)
                throw new CommandException(ResultCodes.InvalidArguments, "'max_subdivision_depth' must be in 0..24");
            int diagnosisSamples = args.Integer("diagnosis_samples");
            if (diagnosisSamples < 1 || diagnosisSamples > 1024)
                throw new CommandException(ResultCodes.InvalidArguments, "'diagnosis_samples' must be in 1..1024");
            bool verifyWithSheetRole = args.Bool("verify_with_sheet_role");
            double maxU = double.PositiveInfinity;
            if (args.Has("max_u_over_smaller_part")) {
                maxU = args.Number("max_u_over_smaller_part");
                if (!(maxU >= 0))
                    throw new CommandException(ResultCodes.InvalidArguments, "'max_u_over_smaller_part' must be >= 0");
                if (!verifyWithSheetRole)
                    throw new CommandException(ResultCodes.InvalidArguments, "'max_u_over_smaller_part' requires verify_with_sheet_role = true");
            }
            var uncutSide = ParseEnumSnake<ExactMeshBoolean.SheetUncutSides>(args.String("uncut_side"), "uncut_side");

            List<string> toolFiles = null;
            List<ExactMeshBoolean.InputRole> otherRoles = null;
            bool hasOtherTools = args.Has("other_tools") && !string.IsNullOrWhiteSpace(args.String("other_tools"));
            bool hasOtherRoles = args.Has("other_roles") && !string.IsNullOrWhiteSpace(args.String("other_roles"));
            if (hasOtherTools) {
                toolFiles = args.String("other_tools").Split(';').Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
                if (toolFiles.Count == 0)
                    throw new CommandException(ResultCodes.InvalidArguments, "'other_tools' contains no mesh paths");
                if (hasOtherRoles)
                    otherRoles = ParseInputRoles(args.String("other_roles"), toolFiles.Count, "other_roles");
            } else if (hasOtherRoles) {
                throw new CommandException(ResultCodes.InvalidArguments, "'other_roles' requires 'other_tools'");
            }

            args.Cancellation.ThrowIfCancellationRequested();
            var warnings = new List<string>();
            DMesh3 sheet = MeshFiles.Read(args.String("sheet"), warnings);
            args.Cancellation.ThrowIfCancellationRequested();
            DMesh3 workpiece = MeshFiles.Read(args.String("workpiece"), warnings);

            List<DMesh3> otherTools = null;
            if (toolFiles != null) {
                otherTools = new List<DMesh3>(toolFiles.Count);
                foreach (string tf in toolFiles) {
                    args.Cancellation.ThrowIfCancellationRequested();
                    otherTools.Add(MeshFiles.Read(tf, warnings));
                }
            }

            var ext = new MeshSheetExtension() {
                Sheet = sheet,
                Workpiece = workpiece,
                OtherTools = otherTools,
                OtherRoles = otherRoles,
                MaxExtension = maxExtension,
                MaxOvershoot = maxOvershoot,
                MinOvershootUnits = minOvershootUnits,
                DeltaMin = deltaMin,
                AngleMargin = angleMargin,
                MaxUOverSmallerPart = maxU,
                MaxSubdivisionDepth = maxSubdivisionDepth,
                DiagnosisSamples = diagnosisSamples,
                UncutSide = uncutSide,
                VerifyWithSheetRole = verifyWithSheetRole,
            };

            args.Cancellation.ThrowIfCancellationRequested();
            bool ok = diagnoseOnly ? ext.Diagnose() : ext.Compute();
            args.Cancellation.ThrowIfCancellationRequested();

            JsonObject reportObj = SerializeSheetExtensionReport(ext.Report);
            if (!ok) {
                string statusSnake = ToSnake(ext.Status.ToString());
                string msg = $"sheet_extend{(diagnoseOnly ? "_diagnose" : "")} failed ({statusSnake}): {ext.Error}";
                if (ext.Status == MeshSheetExtension.ExtensionStatus.DepthAboveLimit
                    || ext.Status == MeshSheetExtension.ExtensionStatus.OuterEdgeInside
                    || ext.Status == MeshSheetExtension.ExtensionStatus.InvertedQuad) {
                    msg += " — " + SheetFrameLimitNote;
                }
                var failData = new JsonObject() {
                    ["sheet"] = args.String("sheet"),
                    ["workpiece"] = args.String("workpiece"),
                    ["extension_status"] = statusSnake,
                    ["diagnosed"] = ext.Report.Diagnosed,
                    ["extended"] = ext.Report.Extended,
                    ["max_depth_relative"] = MeshReport.Num(ext.Report.MaxDepthRelative),
                    ["u_relative_to_workpiece"] = MeshReport.Num(ext.Report.URelativeToWorkpiece),
                    ["witness_point"] = ext.Report.HasWitnessPoint ? MeshReport.Vec(ext.Report.WitnessPoint) : null,
                    ["runs"] = reportObj["runs"]?.DeepClone(),
                    ["report"] = reportObj,
                    ["frame_limit_note"] = SheetFrameLimitNote,
                    ["warnings"] = Warnings(warnings),
                };
                throw new CommandException(ResultCodes.OperationFailed, msg, failData);
            }

            var o = new JsonObject() {
                ["sheet"] = args.String("sheet"),
                ["workpiece"] = args.String("workpiece"),
                ["extension_status"] = ToSnake(ext.Status.ToString()),
                ["diagnosed"] = ext.Report.Diagnosed,
                ["extended"] = ext.Report.Extended,
                ["max_depth_relative"] = MeshReport.Num(ext.Report.MaxDepthRelative),
                ["u_relative_to_workpiece"] = MeshReport.Num(ext.Report.URelativeToWorkpiece),
                ["witness_point"] = ext.Report.HasWitnessPoint ? MeshReport.Vec(ext.Report.WitnessPoint) : null,
                ["runs"] = reportObj["runs"]?.DeepClone(),
                ["report"] = reportObj,
                ["frame_limit_note"] = SheetFrameLimitNote,
            };
            if (!diagnoseOnly) {
                args.Cancellation.ThrowIfCancellationRequested();
                MeshFiles.Write(outputPath, ext.Result, args.Bool("binary"), warnings: warnings);
                o["output"] = outputPath;
                o["mesh"] = MeshReport.Metrics(ext.Result, args.Bool("self_intersections"));
            }
            o["warnings"] = Warnings(warnings);
            return o;
        }

        // ---- parsing helpers ----

        static bool IsExactPowerOfTwo(double x)
        {
            if (!(x > 0) || !double.IsFinite(x))
                return false;
            long bits = BitConverter.DoubleToInt64Bits(x);
            long mantissa = bits & 0x000FFFFFFFFFFFFFL;
            long exp = (bits >> 52) & 0x7FFL;
            if (exp == 0)
                return mantissa != 0 && (mantissa & (mantissa - 1)) == 0;
            return mantissa == 0;
        }

        static T ParseEnumSnake<T>(string snake, string paramName) where T : struct
        {
            foreach (T val in Enum.GetValues(typeof(T))) {
                if (ToSnake(val.ToString()) == snake)
                    return val;
            }
            string allowed = string.Join(", ", Enum.GetNames(typeof(T)).Select(ToSnake));
            throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}' must be one of {allowed}, got '{snake}'");
        }

        static List<ExactMeshBoolean.InputRole> ParseInputRoles(string text, int maxCount, string paramName)
        {
            string[] parts = text.Split(new[] { ',', ';' });
            if (parts.All(p => p.Trim().Length == 0))
                throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}' contains no roles (expected 'solid' or 'sheet')");
            for (int i = 0; i < parts.Length; ++i) {
                if (parts[i].Trim().Length == 0)
                    throw new CommandException(ResultCodes.InvalidArguments,
                        $"'{paramName}': entry {i} is empty (every entry must be 'solid' or 'sheet'; only trailing entries can be omitted)");
            }
            if (parts.Length > maxCount)
                throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}' has {parts.Length} entries, at most {maxCount}");
            var roles = new List<ExactMeshBoolean.InputRole>(parts.Length);
            foreach (string raw in parts) {
                string t = raw.Trim();
                if (t == "solid") roles.Add(ExactMeshBoolean.InputRole.Solid);
                else if (t == "sheet") roles.Add(ExactMeshBoolean.InputRole.Sheet);
                else throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}': role must be 'solid' or 'sheet', got '{t}'");
            }
            return roles;
        }

        static SolidBooleanPipeline.AutomaticStepModes ParseAutomaticSteps(string text)
        {
            string[] parts = (text ?? "").Split(new[] { ',', '|', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                throw new CommandException(ResultCodes.InvalidArguments, "'automatic_steps' cannot be empty (use 'none' to disable)");
            var mode = SolidBooleanPipeline.AutomaticStepModes.None;
            bool sawNone = false;
            foreach (string raw in parts) {
                string t = raw.Trim();
                switch (t) {
                    case "none": sawNone = true; break;
                    case "grid": mode |= SolidBooleanPipeline.AutomaticStepModes.Grid; break;
                    case "grid_before_fallback": mode |= SolidBooleanPipeline.AutomaticStepModes.GridBeforeFallback; break;
                    case "grid_after_rounding_not_clean": mode |= SolidBooleanPipeline.AutomaticStepModes.GridAfterRoundingNotClean; break;
                    default:
                        throw new CommandException(ResultCodes.InvalidArguments,
                            $"'automatic_steps': unknown flag '{t}' (allowed: none, grid, grid_before_fallback, grid_after_rounding_not_clean)");
                }
            }
            if (sawNone && mode != SolidBooleanPipeline.AutomaticStepModes.None)
                throw new CommandException(ResultCodes.InvalidArguments, "'automatic_steps': 'none' cannot be combined with other flags");
            return mode;
        }

        static SolidBooleanPipeline.VerificationModes ParseVerificationModes(string text)
        {
            string[] parts = (text ?? "").Split(new[] { ',', '|', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                throw new CommandException(ResultCodes.InvalidArguments, "'verification' cannot be empty (use 'none' to disable)");
            var mode = SolidBooleanPipeline.VerificationModes.None;
            bool sawNone = false;
            foreach (string raw in parts) {
                string t = raw.Trim();
                switch (t) {
                    case "none": sawNone = true; break;
                    case "no_invented_surface": mode |= SolidBooleanPipeline.VerificationModes.NoInventedSurface; break;
                    case "rounding_volume": mode |= SolidBooleanPipeline.VerificationModes.RoundingVolume; break;
                    case "exact_quantities": mode |= SolidBooleanPipeline.VerificationModes.ExactQuantities; break;
                    case "topology_preservation": mode |= SolidBooleanPipeline.VerificationModes.TopologyPreservation; break;
                    case "input_intent_guard": mode |= SolidBooleanPipeline.VerificationModes.InputIntentGuard; break;
                    case "standard": mode |= SolidBooleanPipeline.VerificationModes.Standard; break;
                    default:
                        throw new CommandException(ResultCodes.InvalidArguments,
                            $"'verification': unknown flag '{t}' (allowed: none, no_invented_surface, rounding_volume, exact_quantities, topology_preservation, input_intent_guard, standard)");
                }
            }
            if (sawNone && mode != SolidBooleanPipeline.VerificationModes.None)
                throw new CommandException(ResultCodes.InvalidArguments, "'verification': 'none' cannot be combined with other flags");
            return mode;
        }

        // ---- serialization helpers ----

        static JsonArray SerializeInputDiagnostics(List<SolidBooleanInputDiagnosis> diags)
        {
            var arr = new JsonArray();
            if (diags == null) return arr;
            foreach (SolidBooleanInputDiagnosis d in diags) {
                arr.Add(new JsonObject() {
                    ["index"] = d.Index,
                    ["is_null"] = d.IsNull,
                    ["vertex_count"] = d.VertexCount,
                    ["triangle_count"] = d.TriangleCount,
                    ["finite"] = d.Finite,
                    ["non_finite_vertex_id"] = d.NonFiniteVertexId,
                    ["has_subnormal_coordinates"] = d.HasSubnormalCoordinates,
                    ["outside_rounding_range"] = d.OutsideRoundingRange,
                    ["max_abs_coordinate"] = MeshReport.Num(d.MaxAbsCoordinate),
                    ["min_positive_coordinate"] = MeshReport.Num(d.MinPositiveCoordinate),
                    ["closed"] = d.Closed,
                    ["closed_ignoring_orientation"] = d.ClosedIgnoringOrientation,
                    ["boundary_edge_count"] = d.BoundaryEdgeCount,
                    ["boundary_loop_count"] = d.BoundaryLoopCount,
                    ["boundary_length"] = MeshReport.Num(d.BoundaryLength),
                    ["surface_area"] = MeshReport.Num(d.SurfaceArea),
                    ["boundary_length_ratio"] = MeshReport.Num(d.BoundaryLengthRatio),
                    ["inconsistent_orientation_flip_count"] = d.InconsistentOrientationFlipCount,
                    ["has_inconsistent_orientation"] = d.HasInconsistentOrientation,
                    ["signed_volume"] = MeshReport.Num(d.SignedVolume),
                    ["is_inside_out"] = d.IsInsideOut,
                    ["bounding_extent"] = MeshReport.Num(d.BoundingExtent),
                    ["estimated_thickness"] = MeshReport.Num(d.EstimatedThickness),
                    ["witness_point"] = d.HasWitnessPoint ? MeshReport.Vec(d.WitnessPoint) : null,
                });
            }
            return arr;
        }

        /// <summary>
        /// Maps a SolidBooleanRemediation's ParameterDelta (C# member names) to solid_boolean CLI/MCP parameter names and typed JSON values.
        /// Only parameters of the solid_boolean inputSchema are emitted; a key without one (none today) is left out and, if
        /// <paramref name="unmapped"/> is given, recorded there under its C# name. The values are the full new parameter values for
        /// the current call: AutomaticSteps flags are OR-ed into <paramref name="currentAutomaticSteps"/> (null: the delta's flags alone),
        /// ConfigureBoolean=MaxPieces doubles <paramref name="currentMaxPieces"/>, and InputRoles keeps <paramref name="currentRoles"/>.
        /// InputRoles is not 1-to-1 with 3+ inputs: input_roles is a list in input order with no "unstated" entry, so to state the
        /// role of input k every input before k must be stated too; positions before k that the current call left unstated are
        /// filled with "solid" (what an unstated closed input is). An open tool that a Difference auto-routed there loses its
        /// auto-routing; the caller restates it as "sheet" if that is what it is (docs/mesh-commands.md).
        /// </summary>
        internal static JsonObject MapRemediationParameterDelta(
            SolidBooleanRemediation r,
            int inputCount,
            int currentMaxPieces = 0,
            IReadOnlyList<ExactMeshBoolean.InputRole> currentRoles = null,
            SolidBooleanPipeline.AutomaticStepModes? currentAutomaticSteps = null,
            JsonObject unmapped = null)
        {
            var delta = new JsonObject();
            if (r?.ParameterDelta == null)
                return delta;

            static JsonNode ParseIntNode(string s) =>
                int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? (JsonNode)v : (s ?? "");
            static JsonNode ParseDoubleNode(string s) =>
                double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? (JsonNode)v : (s ?? "");
            static JsonNode ParseBoolNode(string s) =>
                bool.TryParse(s, out bool v) ? (JsonNode)v : (s ?? "");
            static string SafeSnake(string s) =>
                string.IsNullOrEmpty(s) ? "" : ToSnake(s);
            static string AutomaticStepsValue(string s, SolidBooleanPipeline.AutomaticStepModes? current)
            {
                // the call's flags OR the delta's flags, in enum order; a name that is no flag is kept at the end (ParseAutomaticSteps rejects it)
                var mode = current ?? SolidBooleanPipeline.AutomaticStepModes.None;
                var unknown = new List<string>();
                foreach (string p in (s ?? "").Split(new[] { ',', '|', ';' }, StringSplitOptions.RemoveEmptyEntries)) {
                    string t = p.Trim();
                    if (Enum.TryParse(t, false, out SolidBooleanPipeline.AutomaticStepModes f) && Enum.IsDefined(typeof(SolidBooleanPipeline.AutomaticStepModes), f))
                        mode |= f;
                    else if (t.Length > 0 && !unknown.Contains(ToSnake(t)))
                        unknown.Add(ToSnake(t));
                }
                var flags = new List<string>();
                foreach (SolidBooleanPipeline.AutomaticStepModes f in Enum.GetValues(typeof(SolidBooleanPipeline.AutomaticStepModes)))
                    if (f != SolidBooleanPipeline.AutomaticStepModes.None && (mode & f) == f)
                        flags.Add(ToSnake(f.ToString()));
                flags.AddRange(unknown);
                return flags.Count == 0 ? "none" : string.Join(",", flags);
            }

            foreach (var kv in r.ParameterDelta.OrderBy(k => k.Key, StringComparer.Ordinal)) {
                string key = kv.Key ?? "";
                string val = kv.Value ?? "";
                switch (key) {
                    case "TargetTriangleCount":
                        delta["target_triangle_count"] = ParseIntNode(val);
                        break;
                    case "TargetFraction":
                        delta["target_fraction"] = ParseDoubleNode(val);
                        break;
                    case "MinEdgeLength":
                        delta["min_edge_length"] = ParseDoubleNode(val);
                        break;
                    case "MaxQuadricError":
                        delta["max_quadric_error"] = ParseDoubleNode(val);
                        break;
                    case "MaxDeviation":
                        delta["max_deviation"] = ParseDoubleNode(val);
                        break;
                    case "MaxDeviationTwoSided":
                        delta["max_deviation_two_sided"] = ParseBoolNode(val);
                        break;
                    case "MinTriangleQuality":
                        delta["min_triangle_quality"] = ParseDoubleNode(val);
                        break;
                    case "PairContacts":
                        delta["pair_contacts"] = ParseBoolNode(val);
                        break;
                    case "PairContactsMode":
                        delta["pair_contacts_mode"] = SafeSnake(val);
                        break;
                    case "InputRoles": {
                        string roleSnake = SafeSnake(val);
                        if (r.TargetInput >= 0 && r.TargetInput < inputCount) {
                            int len = Math.Max(r.TargetInput + 1, currentRoles?.Count ?? 0);
                            if (len > inputCount) len = inputCount;
                            var list = new string[len];
                            for (int i = 0; i < len; ++i) {
                                if (i == r.TargetInput)
                                    list[i] = roleSnake;
                                else if (currentRoles != null && i < currentRoles.Count)
                                    list[i] = ToSnake(currentRoles[i].ToString());
                                else
                                    list[i] = "solid";
                            }
                            delta["input_roles"] = string.Join(",", list);
                        } else {
                            delta["input_roles"] = roleSnake;
                        }
                        break;
                    }
                    case "InputRepair":
                        delta["input_repair"] = SafeSnake(val);
                        break;
                    case "Orientation":
                        delta["orientation"] = SafeSnake(val);
                        break;
                    case "AllowInsideOutInputs":
                        delta["allow_inside_out_inputs"] = ParseBoolNode(val);
                        break;
                    case "ThinInputs":
                        delta["thin_inputs"] = SafeSnake(val);
                        break;
                    case "MinThickness":
                        delta["min_thickness"] = ParseDoubleNode(val);
                        break;
                    case "AutomaticSteps":
                        delta["automatic_steps"] = AutomaticStepsValue(val, currentAutomaticSteps);
                        break;
                    case "InputGrid":
                        delta["input_grid"] = ParseDoubleNode(val);
                        break;
                    case "ConfigureBoolean":
                        if (val == "MaxPieces") {
                            long doubled = currentMaxPieces > 0
                                ? Math.Min((long)int.MaxValue, (long)currentMaxPieces * 2L)
                                : 2000000L;
                            delta["max_pieces"] = (int)Math.Max(2000000L, doubled);
                        } else if (unmapped != null) {
                            unmapped[key] = val;
                        }
                        break;
                    case "SheetExtension":
                        delta["sheet_extension"] = SafeSnake(val);
                        break;
                    case "UncutSide":
                        delta["uncut_side"] = SafeSnake(val);
                        break;
                    case "SeparateSelfContacts":
                        delta["separate_self_contacts"] = ParseDoubleNode(val);
                        break;
                    default:
                        // not a solid_boolean parameter: never emit a key outside the inputSchema
                        if (unmapped != null && key.Length > 0)
                            unmapped[key] = val;
                        break;
                }
            }
            return delta;
        }

        static JsonArray SerializeRemediations(
            List<SolidBooleanRemediation> remediations,
            int inputCount,
            int currentMaxPieces,
            IReadOnlyList<ExactMeshBoolean.InputRole> currentRoles,
            SolidBooleanPipeline.AutomaticStepModes currentAutomaticSteps)
        {
            var arr = new JsonArray();
            if (remediations == null) return arr;
            foreach (SolidBooleanRemediation r in remediations) {
                var metrics = new JsonObject();
                if (r.Metrics != null)
                    foreach (var kv in r.Metrics.OrderBy(k => k.Key, StringComparer.Ordinal))
                        metrics[kv.Key] = MeshReport.Num(kv.Value);
                var unmapped = new JsonObject();
                JsonObject delta = MapRemediationParameterDelta(r, inputCount, currentMaxPieces, currentRoles, currentAutomaticSteps, unmapped);
                var item = new JsonObject() {
                    ["action_id"] = r.ActionId,
                    ["risk"] = ToSnake(r.Risk.ToString()),
                    ["requires_intent_confirmation"] = r.RequiresIntentConfirmation,
                    ["target_input"] = r.TargetInput,
                    ["parameter_delta"] = delta,
                    ["assumption"] = r.Assumption,
                    ["metrics"] = metrics,
                    ["witness_point"] = r.HasWitnessPoint ? MeshReport.Vec(r.WitnessPoint) : null,
                };
                if (unmapped.Count > 0)
                    item["unmapped_parameter_delta"] = unmapped;
                arr.Add(item);
            }
            return arr;
        }

        static JsonObject SerializeSolidBooleanReport(SolidBooleanReport rep)
        {
            var route = new JsonArray();
            if (rep.Route != null) {
                foreach (SolidBooleanRouteStep s in rep.Route) {
                    route.Add(new JsonObject() {
                        ["name"] = s.Name,
                        ["input"] = s.Input,
                        ["reason"] = s.Reason,
                        ["change"] = s.Change,
                        ["sheet_reason"] = ToSnake(s.SheetReason.ToString()),
                        ["grid"] = MeshReport.Num(s.Grid),
                    });
                }
            }
            var sheetExts = new JsonArray();
            if (rep.SheetExtensions != null) {
                foreach (SolidBooleanSheetExtension e in rep.SheetExtensions) {
                    sheetExts.Add(new JsonObject() {
                        ["input"] = e.Input,
                        ["stated"] = e.Stated,
                        ["status"] = ToSnake(e.Status.ToString()),
                        ["reason"] = e.Reason,
                        ["applied"] = e.Applied,
                        ["in_result"] = e.InResult,
                        ["diagonal"] = MeshReport.Num(e.Diagonal),
                        ["depth"] = MeshReport.Num(e.Depth),
                        ["depth_relative"] = MeshReport.Num(e.DepthRelative),
                        ["added_triangles"] = e.AddedTriangles,
                        ["added_area"] = MeshReport.Num(e.AddedArea),
                    });
                }
            }
            var repaired = new JsonArray();
            if (rep.RepairedInputs != null) {
                foreach (SolidBooleanInputRepair r in rep.RepairedInputs) {
                    repaired.Add(new JsonObject() {
                        ["index"] = r.Index,
                        ["method"] = r.Method,
                        ["triangles_before"] = r.TrianglesBefore,
                        ["triangles_after"] = r.TrianglesAfter,
                        ["milliseconds"] = r.Milliseconds,
                    });
                }
            }
            return new JsonObject() {
                ["result_kind"] = ToSnake(rep.ResultKind.ToString()),
                ["clean"] = rep.Clean,
                ["not_clean_reason"] = rep.NotCleanReason,
                ["only_contacts"] = rep.OnlyContacts,
                ["contacts_boolean"] = rep.ContactsBoolean,
                ["contacts_result"] = rep.ContactsResult,
                ["self_intersecting_triangles"] = rep.SelfIntersectingTriangles,
                ["inside_out_cells"] = rep.InsideOutCells,
                ["thin_components_kept"] = rep.ThinComponentsKept,
                ["rounding_removed_count"] = rep.RoundingRemoved?.Count ?? 0,
                ["removed_thin_solids_count"] = rep.RemovedThinSolids?.Count ?? 0,
                ["inputs_with_winding_outside_zero_one"] = new JsonArray((rep.InputsWithWindingOutsideZeroOne ?? new List<int>()).Select(i => (JsonNode)i).ToArray()),
                ["input_snapped_vertices"] = rep.InputSnappedVertices,
                ["boolean_triangles"] = rep.BooleanTriangles,
                ["result_triangles"] = rep.ResultTriangles,
                ["stop_reason"] = ToSnake(rep.StopReason.ToString()),
                ["stop_detail"] = rep.StopDetail,
                ["rounding_volume_before"] = MeshReport.Num(rep.RoundingVolumeBefore),
                ["rounding_volume_after"] = MeshReport.Num(rep.RoundingVolumeAfter),
                ["rounding_volume_change"] = MeshReport.Num(rep.RoundingVolumeChange),
                ["invented_surface_share"] = MeshReport.Num(rep.InventedSurfaceShare),
                ["invented_triangles"] = rep.InventedTriangles,
                ["exact_volume_min"] = MeshReport.Num(rep.ExactVolumeMin),
                ["exact_volume_max"] = MeshReport.Num(rep.ExactVolumeMax),
                ["exact_area_min"] = MeshReport.Num(rep.ExactAreaMin),
                ["exact_area_max"] = MeshReport.Num(rep.ExactAreaMax),
                ["exact_components"] = rep.ExactComponents,
                ["exact_euler_characteristic"] = rep.ExactEulerCharacteristic,
                ["rounded_components"] = rep.RoundedComponents,
                ["rounded_euler_characteristic"] = rep.RoundedEulerCharacteristic,
                ["reduced_components"] = rep.ReducedComponents,
                ["reduced_euler_characteristic"] = rep.ReducedEulerCharacteristic,
                ["repaired_inputs"] = repaired,
                ["route"] = route,
                ["sheet_extensions"] = sheetExts,
                ["total_milliseconds"] = rep.TotalMilliseconds,
            };
        }

        static JsonObject SerializeSheetExtensionReport(SheetExtensionReport rep)
        {
            var runs = new JsonArray();
            if (rep.Runs != null) {
                foreach (SheetExtensionRun r in rep.Runs) {
                    runs.Add(new JsonObject() {
                        ["id"] = r.Id,
                        ["edges"] = r.Edges,
                        ["length"] = MeshReport.Num(r.Length),
                        ["inside_length"] = MeshReport.Num(r.InsideLength),
                        ["inside_length_relative"] = MeshReport.Num(r.InsideLengthRelative),
                        ["max_depth"] = MeshReport.Num(r.MaxDepth),
                        ["max_depth_relative"] = MeshReport.Num(r.MaxDepthRelative),
                        ["mean_depth"] = MeshReport.Num(r.MeanDepth),
                        ["mean_depth_relative"] = MeshReport.Num(r.MeanDepthRelative),
                        ["no_exit"] = r.NoExit,
                        ["no_exit_within_limit"] = r.NoExitWithinLimit,
                        ["depth_above_limit"] = r.DepthAboveLimit,
                        ["grazing_exit"] = r.GrazingExit,
                        ["strip_area_inside"] = MeshReport.Num(r.StripAreaInside),
                        ["min_alpha"] = MeshReport.Num(r.MinAlpha),
                        ["max_delta"] = MeshReport.Num(r.MaxDelta),
                        ["u"] = MeshReport.Num(r.U),
                        ["u_relative_to_workpiece"] = MeshReport.Num(r.URelativeToWorkpiece),
                        ["u_relative"] = MeshReport.Num(r.URelative),
                        ["curve_components"] = r.CurveComponents,
                        ["curve_ids"] = r.CurveIds,
                        ["refusal"] = ToSnake(r.Refusal.ToString()),
                        ["witness"] = r.Witness,
                    });
                }
            }
            return new JsonObject() {
                ["diagnosed"] = rep.Diagnosed,
                ["extended"] = rep.Extended,
                ["status"] = ToSnake(rep.Status.ToString()),
                ["diagonal"] = MeshReport.Num(rep.Diagonal),
                ["rim_length"] = MeshReport.Num(rep.RimLength),
                ["chosen_edges"] = rep.ChosenEdges,
                ["inside_length"] = MeshReport.Num(rep.InsideLength),
                ["inside_length_relative"] = MeshReport.Num(rep.InsideLengthRelative),
                ["inside_length_share_of_rim"] = MeshReport.Num(rep.InsideLengthShareOfRim),
                ["new_vertices"] = rep.NewVertices,
                ["new_triangles"] = rep.NewTriangles,
                ["subdivision_points"] = rep.SubdivisionPoints,
                ["max_depth"] = MeshReport.Num(rep.MaxDepth),
                ["max_depth_relative"] = MeshReport.Num(rep.MaxDepthRelative),
                ["u"] = MeshReport.Num(rep.U),
                ["u_relative_to_workpiece"] = MeshReport.Num(rep.URelativeToWorkpiece),
                ["smaller_part"] = MeshReport.Num(rep.SmallerPart),
                ["u_relative"] = MeshReport.Num(rep.URelative),
                ["curve_count"] = rep.CurveCount,
                ["curve_id_count"] = rep.CurveIdCount,
                ["sheet_reason"] = ToSnake(rep.SheetReason.ToString()),
                ["cut_status"] = rep.CutStatus,
                ["witness"] = rep.Witness,
                ["witness_point"] = rep.HasWitnessPoint ? MeshReport.Vec(rep.WitnessPoint) : null,
                ["witness_edge"] = rep.WitnessEdge,
                ["witness_vertex"] = rep.WitnessVertex,
                ["runs"] = runs,
                ["construct_ms"] = MeshReport.Num(rep.ConstructMs),
                ["verify_ms"] = MeshReport.Num(rep.VerifyMs),
                ["imprint_ms"] = MeshReport.Num(rep.ImprintMs),
                ["cut_ms"] = MeshReport.Num(rep.CutMs),
                ["diagnose_ms"] = MeshReport.Num(rep.DiagnoseMs),
            };
        }
    }
}
