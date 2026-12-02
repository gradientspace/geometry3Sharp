// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using g3;
using gs;

namespace g3cli
{
    public static partial class Commands
    {
        // ---- wrap ----

        static double Positive(Args args, string name)
        {
            double v = args.Number(name);
            if (!(v > 0) || double.IsInfinity(v))
                throw new CommandException(ResultCodes.InvalidArguments, $"'{name}' must be a finite number > 0");
            return v;
        }

        static double AtMost(double v, double max, string name)
        {
            if (v > max)
                throw new CommandException(ResultCodes.InvalidArguments, $"'{name}' must be <= {max}");
            return v;
        }

        static Command Wrap()
        {
            var c = new Command() {
                Name = "wrap",
                Description = "Alpha wrap (MeshAlphaWrap, Portaneri et al. 2022): a closed, 2-manifold surface that encloses the input " +
                    "(any mesh: a soup, open, self-intersecting, non-manifold) at a distance of about 'offset', following its detail down " +
                    "to about 'alpha' (the radius of the carving ball). Without alpha / offset the library defaults apply (bounding box diagonal / 20 " +
                    "and / 600). Opt-in options: snap_to_input (moves vertices onto the input triangles under exact validity checks, returning snap_report " +
                    "with a certified two-sided Hausdorff interval), pull_pinch_points (resolves pinch points within 2*offset), max_estimated_triangles " +
                    "(raw-size budget coarsening alpha and offset together) and max_alpha_coarsening (cap on that coarsening). Result: wrap_status " +
                    "(success, or point_limit_reached: a valid wrap with less detail than requested, with a warning), used_alpha, used_offset, " +
                    "estimated_triangles, alpha_coarsening, optional snap_report, Steiner counts and mesh metrics. " +
                    "Other statuses fail with operation_failed and wrap_status; nothing is written then.",
            };
            c.Params.Add(Input());
            c.Params.Add(Output());
            c.Params.Add(new Param("alpha", ParamType.Number, "ball radius in mesh units (detail; smaller = more detail and triangles). Default: bounding box diagonal / relative_alpha"));
            c.Params.Add(new Param("relative_alpha", ParamType.Number, "bounding box diagonal divided by this gives alpha (library default 20)"));
            c.Params.Add(new Param("offset", ParamType.Number, "distance of the wrap from the input in mesh units. Default: bounding box diagonal / relative_offset"));
            c.Params.Add(new Param("relative_offset", ParamType.Number, "bounding box diagonal divided by this gives the offset (library default 600)"));
            c.Params.Add(new Param("max_steiner_points", ParamType.Integer, "stop refining after this many Steiner points (status point_limit_reached; library default 2000000)"));
            c.Params.Add(new Param("refine_non_manifold", ParamType.Boolean, "refine at the non-manifold spots before the manifold step (library default true)"));
            c.Params.Add(new Param("refine_min_angle", ParamType.Number, "refine result facets with a smaller minimum angle (degrees, 0 = off; library default 15)"));
            c.Params.Add(new Param("snap_to_input", ParamType.Boolean, "move wrap vertices onto the nearest input triangles under exact validity checks, replacing enclosure with a certified two-sided Hausdorff report (MeshAlphaWrap.SnapToInput; library default false)"));
            c.Params.Add(new Param("pull_pinch_points", ParamType.Boolean, "pull projected circumcenters back to separation depth (at most 2*offset) at pinch points (MeshAlphaWrap.PullPinchPoints; library default false)"));
            c.Params.Add(new Param("max_estimated_triangles", ParamType.Integer, "raw-size triangle budget: coarsen alpha and offset together when the pre-carving estimate exceeds this (0 = off; MeshAlphaWrap.MaxEstimatedTriangles; library default 0)"));
            c.Params.Add(new Param("max_alpha_coarsening", ParamType.Number, "upper limit on the coarsening factor applied by max_estimated_triangles (0 = no cap, or >= 1; requires max_estimated_triangles > 0; MeshAlphaWrap.MaxAlphaCoarsening; library default 0)"));
            c.Params.Add(Deviation());
            c.Params.Add(SelfIntersections());
            c.Params.Add(Binary());
            c.Params.Add(new Param("timeout_ms", ParamType.Integer,
                "optional cooperative cancellation timeout in milliseconds (0 = no extra limit); over MCP the server's --timeout-ms still applies, the shorter one wins"));
            c.Run = args => {
                MeshFiles.CheckWritable(args.String("output"));
                if (args.Has("alpha") && args.Has("relative_alpha"))
                    throw new CommandException(ResultCodes.InvalidArguments, "give alpha or relative_alpha, not both");
                if (args.Has("offset") && args.Has("relative_offset"))
                    throw new CommandException(ResultCodes.InvalidArguments, "give offset or relative_offset, not both");
                var warnings = new List<string>();
                var wrapper = new MeshAlphaWrap((DMesh3)null) {
                    CancelF = () => args.Cancellation.IsCancellationRequested
                };
                if (args.Has("alpha")) wrapper.Alpha = Positive(args, "alpha");
                if (args.Has("relative_alpha")) wrapper.RelativeAlpha = AtMost(Positive(args, "relative_alpha"), 1000, "relative_alpha");
                if (args.Has("offset")) wrapper.Offset = Positive(args, "offset");
                if (args.Has("relative_offset")) wrapper.RelativeOffset = AtMost(Positive(args, "relative_offset"), 100000, "relative_offset");
                if (args.Has("max_steiner_points")) {
                    int n = args.Integer("max_steiner_points");
                    if (n < 1 || n > 2000000)
                        throw new CommandException(ResultCodes.InvalidArguments, "'max_steiner_points' must be in 1..2000000 (the library default)");
                    wrapper.MaxSteinerPoints = n;
                }
                if (args.Has("refine_non_manifold")) wrapper.RefineNonManifold = args.Bool("refine_non_manifold");
                if (args.Has("refine_min_angle")) {
                    double a = args.Number("refine_min_angle");
                    if (!(a >= 0 && a < 60))
                        throw new CommandException(ResultCodes.InvalidArguments, "'refine_min_angle' must be in [0, 60) degrees");
                    wrapper.RefineMinAngleDegrees = a;
                }
                if (args.Has("snap_to_input")) wrapper.SnapToInput = args.Bool("snap_to_input");
                if (args.Has("pull_pinch_points")) wrapper.PullPinchPoints = args.Bool("pull_pinch_points");
                if (args.Has("max_estimated_triangles")) {
                    int budget = args.Integer("max_estimated_triangles");
                    if (budget < 0)
                        throw new CommandException(ResultCodes.InvalidArguments, "'max_estimated_triangles' must be >= 0");
                    wrapper.MaxEstimatedTriangles = budget;
                }
                if (args.Has("max_alpha_coarsening")) {
                    double cap = NonNegative(args, "max_alpha_coarsening");
                    if (cap > 0 && cap < 1)
                        throw new CommandException(ResultCodes.InvalidArguments, "'max_alpha_coarsening' must be 0 (no cap) or >= 1");
                    if (cap > 0 && wrapper.MaxEstimatedTriangles <= 0)
                        throw new CommandException(ResultCodes.InvalidArguments, "'max_alpha_coarsening' requires 'max_estimated_triangles' > 0");
                    wrapper.MaxAlphaCoarsening = cap;
                }
                args.Cancellation.ThrowIfCancellationRequested();
                DMesh3 input = MeshFiles.Read(args.String("input"), warnings);
                args.Cancellation.ThrowIfCancellationRequested();
                wrapper.Mesh = input;
                // the cost grows with 1 / alpha^2: absolute values are bounded relative to the input's size, as the relative ones are
                double diagonal = input.GetBounds().DiagonalLength;
                if (args.Has("alpha") && diagonal / wrapper.Alpha > 1000)
                    throw new CommandException(ResultCodes.InvalidArguments, "'alpha' must be at least 1/1000 of the bounding box diagonal (" + diagonal / 1000 + ")");
                if (args.Has("offset") && diagonal / wrapper.Offset > 100000)
                    throw new CommandException(ResultCodes.InvalidArguments, "'offset' must be at least 1/100000 of the bounding box diagonal (" + diagonal / 100000 + ")");
                wrapper.Compute();
                string status = ToSnake(wrapper.Status.ToString());
                if (wrapper.Status == MeshAlphaWrap.WrapStatus.Cancelled)
                    throw new CommandException(ResultCodes.Cancelled, "alpha wrap cancelled",
                        new JsonObject() { ["wrap_status"] = status });
                if (wrapper.Status == MeshAlphaWrap.WrapStatus.InvalidParameters)
                    throw new CommandException(ResultCodes.InvalidArguments, "alpha wrap: invalid parameters" + (wrapper.Error != null ? ": " + wrapper.Error : ""),
                        new JsonObject() { ["wrap_status"] = status });
                bool usable = wrapper.Status == MeshAlphaWrap.WrapStatus.Success || wrapper.Status == MeshAlphaWrap.WrapStatus.PointLimitReached;
                if (usable == false || wrapper.Result == null || wrapper.Result.TriangleCount == 0)
                    throw new CommandException(ResultCodes.OperationFailed, "alpha wrap failed: " + status + (wrapper.Error != null ? ": " + wrapper.Error : ""),
                        new JsonObject() { ["wrap_status"] = status });
                args.Cancellation.ThrowIfCancellationRequested();
                if (wrapper.Status == MeshAlphaWrap.WrapStatus.PointLimitReached) {
                    warnings.Add("max_steiner_points reached: the wrap is closed, manifold and encloses the input, but has less detail than requested");
                    if (wrapper.SnapToInput && wrapper.SnapReport == null)
                        warnings.Add("snap_to_input did not run because max_steiner_points was reached; the returned wrap is unsnapped");
                }
                MeshFiles.Write(args.String("output"), wrapper.Result, args.Bool("binary"), warnings: warnings);

                var o = new JsonObject() { ["input"] = args.String("input"), ["output"] = args.String("output") };
                o["wrap_status"] = status;
                o["used_alpha"] = Val(wrapper.UsedAlpha);
                o["used_offset"] = Val(wrapper.UsedOffset);
                o["estimated_triangles"] = Val(wrapper.EstimatedTriangles);
                o["alpha_coarsening"] = Val(wrapper.AlphaCoarsening);
                if (wrapper.SnapReport != null) {
                    MeshAlphaWrap.SnapToInputReport sr = wrapper.SnapReport;
                    o["snap_report"] = new JsonObject() {
                        ["vertices"] = sr.Vertices,
                        ["moved_fully"] = sr.MovedFully,
                        ["moved_partly"] = sr.MovedPartly,
                        ["not_moved"] = sr.NotMoved,
                        ["moved_fully_share"] = Val(sr.MovedFullyShare),
                        ["refused_degenerate"] = sr.RefusedDegenerate,
                        ["refused_flip"] = sr.RefusedFlip,
                        ["refused_intersection"] = sr.RefusedIntersection,
                        ["hausdorff_lower"] = Val(sr.HausdorffLower),
                        ["hausdorff_upper"] = Val(sr.HausdorffUpper),
                        ["hausdorff_tolerance"] = Val(sr.HausdorffTolerance),
                        ["hausdorff_converged"] = sr.HausdorffConverged,
                        ["min_angle_degrees"] = Val(sr.MinAngleDegrees),
                        ["max_angle_degrees"] = Val(sr.MaxAngleDegrees),
                        ["share_below_5_degrees"] = Val(sr.ShareBelow5Degrees),
                        ["share_above_170_degrees"] = Val(sr.ShareAbove170Degrees),
                    };
                }
                var counts = new JsonObject();
                foreach (var kv in wrapper.Counts.OrderBy(k => k.Key, StringComparer.Ordinal)) counts[kv.Key] = kv.Value;
                o["counts"] = counts;
                var phases = new JsonObject();
                foreach (var kv in wrapper.PhaseMilliseconds.OrderBy(k => k.Key, StringComparer.Ordinal)) phases[kv.Key] = kv.Value;
                o["phase_ms"] = phases;
                o["input_mesh"] = MeshReport.Metrics(input, false);
                o["mesh"] = MeshReport.Metrics(wrapper.Result, args.Bool("self_intersections"));
                if (args.Bool("deviation"))
                    o["hausdorff"] = Hausdorff(input, wrapper.Result);
                o["warnings"] = Warnings(warnings);
                return o;
            };
            return c;
        }

        // ---- passage_wrap ----

        const int MaxPassagePins = 1024;
        const int MaxPinAxisPoints = 10000;
        const int MaxTotalPinAxisPoints = 50000;
        const int MaxPinsBytes = 4 * 1024 * 1024;
        const double MaxPinCoord = 1e100;

        static bool IsUnsafeDevicePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            if (path.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/proc/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/sys/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(@"\\.\", StringComparison.Ordinal)
                || path.StartsWith(@"\\?\", StringComparison.Ordinal))
                return true;
            string leaf = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrEmpty(leaf)) {
                string upper = leaf.ToUpperInvariant();
                if (upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL") return true;
                if (upper.Length == 4 && (upper.StartsWith("COM") || upper.StartsWith("LPT")) && upper[3] >= '1' && upper[3] <= '9') return true;
            }
            return false;
        }

        static string ResolveWithAncestors(string full)
        {
            string cur = full;
            var tail = new Stack<string>();
            while (!string.IsNullOrEmpty(cur)) {
                string parent = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent) || parent == cur) break;
                FileSystemInfo target = Directory.Exists(cur)
                    ? Directory.ResolveLinkTarget(cur, returnFinalTarget: true)
                    : (File.Exists(cur) ? File.ResolveLinkTarget(cur, returnFinalTarget: true) : null);
                if (target != null) {
                    string resolved = target.FullName;
                    while (tail.Count > 0) resolved = Path.Combine(resolved, tail.Pop());
                    return Path.GetFullPath(resolved);
                }
                tail.Push(Path.GetFileName(cur));
                cur = parent;
            }
            return full;
        }

        static string ReadBoundedRegularFile(string file, string paramName, int maxBytes)
        {
            string full;
            try { full = Path.GetFullPath(file); }
            catch (Exception e) { throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}': cannot use '{file}': {e.Message}"); }
            if (IsUnsafeDevicePath(full) || File.Exists(full) == false)
                throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}': file not found: {file}");
            string resolved;
            try { resolved = ResolveWithAncestors(full); }
            catch (Exception e) { throw new CommandException(ResultCodes.ReadError, $"'{paramName}': cannot resolve '{file}': {e.Message}"); }
            if (IsUnsafeDevicePath(resolved) || File.Exists(resolved) == false)
                throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}': file not found: {file}");
            try {
                var fi = new FileInfo(resolved);
                if ((fi.Attributes & (FileAttributes.Device | FileAttributes.Directory)) != 0)
                    throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}': '{file}' is not a regular file");
                // Regular JSON pin files have positive byte length; FIFOs, sockets, and character devices report Length == 0
                // and would block indefinitely on open() without O_NONBLOCK.
                if (fi.Length == 0)
                    throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}': '{file}' is empty or not a regular file");
                if (fi.Length > maxBytes)
                    throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}': the file is larger than {maxBytes / (1024 * 1024)} MB");
                using (var fs = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var ms = new MemoryStream()) {
                    var buf = new byte[1 << 14];
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0) {
                        ms.Write(buf, 0, n);
                        if (ms.Length > maxBytes)
                            throw new CommandException(ResultCodes.InvalidArguments, $"'{paramName}': the file is larger than {maxBytes / (1024 * 1024)} MB");
                    }
                    byte[] raw = ms.GetBuffer();
                    int len = (int)ms.Length;
                    int offset = len >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF ? 3 : 0;
                    return new System.Text.UTF8Encoding(false, false).GetString(raw, offset, len - offset);
                }
            } catch (CommandException) {
                throw;
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                throw new CommandException(ResultCodes.ReadError, $"'{paramName}': cannot read '{file}': {e.Message}");
            }
        }

        static List<PassagePin> ParsePassagePins(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec))
                throw new CommandException(ResultCodes.InvalidArguments, "'pins' must not be empty");
            string text = spec.StartsWith("@")
                ? ReadBoundedRegularFile(spec.Substring(1), "pins", MaxPinsBytes)
                : spec;
            if (text.Length > MaxPinsBytes)
                throw new CommandException(ResultCodes.InvalidArguments, $"'pins': longer than {MaxPinsBytes} characters");

            JsonDocument doc;
            try { doc = JsonDocument.Parse(text, new JsonDocumentOptions() { MaxDepth = 16 }); }
            catch (JsonException e) { throw new CommandException(ResultCodes.InvalidArguments, $"'pins': not valid JSON: {e.Message}"); }

            using (doc) {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Array)
                    throw new CommandException(ResultCodes.InvalidArguments, "'pins' must be a JSON array of {\"axis\": [[x,y,z], ...], \"radius\": r} objects");
                int count = root.GetArrayLength();
                if (count == 0)
                    throw new CommandException(ResultCodes.InvalidArguments, "'pins' must contain at least one pin");
                if (count > MaxPassagePins)
                    throw new CommandException(ResultCodes.InvalidArguments, $"'pins' may contain at most {MaxPassagePins} pins");

                var pins = new List<PassagePin>(count);
                int idx = 0, totalPoints = 0;
                foreach (JsonElement el in root.EnumerateArray()) {
                    if (el.ValueKind != JsonValueKind.Object)
                        throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}]' must be a JSON object");
                    bool hasRadius = false, hasAxis = false;
                    double radius = 0;
                    JsonElement axisEl = default;
                    foreach (JsonProperty prop in el.EnumerateObject()) {
                        if (prop.Name == "radius") {
                            if (hasRadius)
                                throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}]': duplicate property 'radius'");
                            hasRadius = true;
                            if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetDouble(out radius) || !(radius > 0) || double.IsInfinity(radius) || radius > MaxPinCoord)
                                throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}].radius' must be a finite number in (0, {MaxPinCoord}]");
                        } else if (prop.Name == "axis") {
                            if (hasAxis)
                                throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}]': duplicate property 'axis'");
                            hasAxis = true;
                            if (prop.Value.ValueKind != JsonValueKind.Array)
                                throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}].axis' must be a JSON array of [x, y, z] points");
                            axisEl = prop.Value;
                        } else {
                            throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}]': unknown property '{prop.Name}'");
                        }
                    }
                    if (!hasRadius)
                        throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}]': missing required property 'radius'");
                    if (!hasAxis)
                        throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}]': missing required property 'axis'");
                    int ptCount = axisEl.GetArrayLength();
                    if (ptCount == 0)
                        throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}].axis' must have at least one point");
                    if (ptCount > MaxPinAxisPoints)
                        throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}].axis' may have at most {MaxPinAxisPoints} points");
                    totalPoints += ptCount;
                    if (totalPoints > MaxTotalPinAxisPoints)
                        throw new CommandException(ResultCodes.InvalidArguments, $"'pins' may contain at most {MaxTotalPinAxisPoints} axis points in total");

                    var axis = new List<Vector3d>(ptCount);
                    int pIdx = 0;
                    foreach (JsonElement ptEl in axisEl.EnumerateArray()) {
                        if (ptEl.ValueKind != JsonValueKind.Array || ptEl.GetArrayLength() != 3)
                            throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}].axis[{pIdx}]' must be [x, y, z]");
                        double[] coords = new double[3];
                        int cIdx = 0;
                        foreach (JsonElement coord in ptEl.EnumerateArray()) {
                            if (coord.ValueKind != JsonValueKind.Number || !coord.TryGetDouble(out double cv) || double.IsNaN(cv) || double.IsInfinity(cv) || Math.Abs(cv) > MaxPinCoord)
                                throw new CommandException(ResultCodes.InvalidArguments, $"'pins[{idx}].axis[{pIdx}][{cIdx}]' must be a finite number in [-{MaxPinCoord}, {MaxPinCoord}]");
                            coords[cIdx++] = cv;
                        }
                        axis.Add(new Vector3d(coords[0], coords[1], coords[2]));
                        pIdx++;
                    }
                    pins.Add(new PassagePin(axis, radius));
                    idx++;
                }
                return pins;
            }
        }

        const int MaxPrecheckSplits = 2048;
        const double PassageBoundSafety = 0.999;    // matches PassageWrap.BoundSafety

        static JsonArray FormatPinResults(PassagePinResult[] results)
        {
            var arr = new JsonArray();
            if (results == null) return arr;
            foreach (PassagePinResult pr in results) {
                if (pr == null) continue;
                arr.Add(new JsonObject() {
                    ["input_clearance"] = Val(pr.InputClearance),
                    ["clearance_low"] = Val(pr.ClearanceLow),
                    ["clearance_high"] = Val(pr.ClearanceHigh),
                    ["axis_outside"] = pr.AxisOutside,
                    ["passed"] = pr.Passed,
                });
            }
            return arr;
        }

        static Command PassageWrapCommand()
        {
            var c = new Command() {
                Name = "passage_wrap",
                Description = "Clearance-certified alpha wrap (PassageWrap, docs/design/PASSAGE_WRAP.md): chooses the coarsest alpha " +
                    "that keeps every test pin (polyline axis and radius) open outside the wrap, wraps once, optionally simplifies, " +
                    "and certifies every pin a posteriori (certified clearance interval and outside winding number). Fails without writing " +
                    "output on pin_blocked_by_input, budget_exceeded, wrap_failed, or passage_not_kept (never claims an uncertified pass).",
            };
            c.Params.Add(Input());
            c.Params.Add(Output());
            c.Params.Add(new Param("pins", ParamType.String, "JSON array of pins [{\"axis\": [[x,y,z], ...], \"radius\": r}, ...] or '@file.json' reading that JSON from a file") { Required = true });
            c.Params.Add(new Param("offset_ratio", ParamType.Number, "alpha / offset ratio in [3, 100000] (library default 30)"));
            c.Params.Add(new Param("max_triangles", ParamType.Integer, "triangle budget at the pin-required alpha: fails with budget_exceeded without wrapping if exceeded (never coarsens past the pins; 0 = none, library default 0)"));
            c.Params.Add(new Param("max_alpha_limit", ParamType.Number, "upper limit on alpha for a finer wrap than the pins alone require (0 = none, library default 0)"));
            c.Params.Add(new Param("simplify", ParamType.Boolean, "simplify the wrap within half an offset and keep it only if every pin still passes (library default true)"));
            c.Params.Add(new Param("fallback_factor", ParamType.Number, "factor in [0.5, 1) to lower alpha if the a posteriori check fails (library default 0.8)"));
            c.Params.Add(new Param("max_fallback_steps", ParamType.Integer, "maximum fallback retries with smaller alpha, 0..10 (library default 3)"));
            c.Params.Add(new Param("pull_pinch_points", ParamType.Boolean, "MeshAlphaWrap.PullPinchPoints: uses 2*offset in the clearance bound (library default false)"));
            c.Params.Add(Deviation());
            c.Params.Add(SelfIntersections());
            c.Params.Add(Binary());
            c.Params.Add(new Param("timeout_ms", ParamType.Integer,
                "optional cooperative cancellation timeout in milliseconds (0 = no extra limit); over MCP the server's --timeout-ms still applies, the shorter one wins"));
            c.Run = args => {
                string outputPath = args.String("output");
                MeshFiles.CheckWritable(outputPath);
                string pinsSpec = args.String("pins");
                if (pinsSpec.StartsWith("@") && SamePath(pinsSpec.Substring(1), outputPath))
                    throw new CommandException(ResultCodes.InvalidArguments, "'pins' file and 'output' must not be the same path");
                List<PassagePin> pins = ParsePassagePins(pinsSpec);
                var pw = new PassageWrap((DMesh3)null) {
                    CancelF = () => args.Cancellation.IsCancellationRequested
                };
                pw.Pins.AddRange(pins);
                if (args.Has("offset_ratio")) {
                    double r = Positive(args, "offset_ratio");
                    if (r < 3 || r > 100000)
                        throw new CommandException(ResultCodes.InvalidArguments, "'offset_ratio' must be in [3, 100000]");
                    pw.OffsetRatio = r;
                }
                if (args.Has("max_triangles")) {
                    int budget = args.Integer("max_triangles");
                    if (budget < 0)
                        throw new CommandException(ResultCodes.InvalidArguments, "'max_triangles' must be >= 0");
                    pw.MaxTriangles = budget;
                }
                if (args.Has("max_alpha_limit"))
                    pw.MaxAlphaLimit = NonNegative(args, "max_alpha_limit");
                if (args.Has("simplify"))
                    pw.Simplify = args.Bool("simplify");
                if (args.Has("fallback_factor")) {
                    double f = args.Number("fallback_factor");
                    if (!(f >= 0.5 && f < 1))
                        throw new CommandException(ResultCodes.InvalidArguments, "'fallback_factor' must be in [0.5, 1)");
                    pw.FallbackFactor = f;
                }
                if (args.Has("max_fallback_steps")) {
                    int steps = args.Integer("max_fallback_steps");
                    if (steps < 0 || steps > 10)
                        throw new CommandException(ResultCodes.InvalidArguments, "'max_fallback_steps' must be in 0..10");
                    pw.MaxFallbackSteps = steps;
                }
                if (args.Has("pull_pinch_points"))
                    pw.PullPinchPoints = args.Bool("pull_pinch_points");

                args.Cancellation.ThrowIfCancellationRequested();
                var warnings = new List<string>();
                DMesh3 input = MeshFiles.Read(args.String("input"), warnings);
                args.Cancellation.ThrowIfCancellationRequested();
                double diagonal = input.GetBounds().DiagonalLength;
                if (!(diagonal > 0) || double.IsInfinity(diagonal))
                    throw new CommandException(ResultCodes.OperationFailed, "passage wrap failed: invalid_input: input has zero or non-finite extent",
                        new JsonObject() { ["passage_status"] = "invalid_input" });
                double worstFallback = Math.Pow(pw.FallbackFactor, pw.MaxFallbackSteps);
                double minAllowedAlpha = Math.Max((diagonal / 1000.0) / worstFallback, (diagonal / 100000.0) * pw.OffsetRatio / worstFallback);
                if (pw.MaxAlphaLimit > 0 && pw.MaxAlphaLimit < minAllowedAlpha)
                    throw new CommandException(ResultCodes.InvalidArguments,
                        "'max_alpha_limit' with 'offset_ratio' and fallback steps falls below the CLI safety floor (alpha >= diag/1000, offset >= diag/100000)");
                // Pre-check untrusted pins unconditionally (best-first PriorityQueue over triangles and a PointAABBTree3
                // over isolated vertices): reject pins proved unblocked yet requiring alpha/offset below the CLI safety
                // floor (matching PassageWrap.BoundSafety = 0.999), and refuse fail-closed if the split budget runs out
                // without certifying clearance above the floor or proving the pin blocked.
                {
                    DMeshAABBTree3 preTree = input.TriangleCount > 0 ? new DMeshAABBTree3(input, true) : null;
                    var isolatedMesh = new DMesh3();
                    foreach (int v in input.VertexIndices())
                        if (input.GetVtxEdgeCount(v) == 0) isolatedMesh.AppendVertex(input.GetVertex(v));
                    PointAABBTree3 isolatedTree = isolatedMesh.VertexCount > 0 ? new PointAABBTree3(isolatedMesh, true) : null;
                    Func<Vector3d, double> distToInput = p => {
                        double d = double.MaxValue;
                        if (preTree != null) {
                            preTree.FindNearestTriangle(p, out double d2);
                            d = Math.Sqrt(d2);
                        }
                        if (isolatedTree != null) {
                            int vid = isolatedTree.FindNearestPoint(p, d);
                            if (vid != DMesh3.InvalidID)
                                d = Math.Min(d, isolatedMesh.GetVertex(vid).Distance(p));
                        }
                        return d;
                    };
                    foreach (PassagePin pin in pins) {
                        double best = double.MaxValue;
                        var vals = new double[pin.Axis.Count];
                        for (int i = 0; i < pin.Axis.Count; ++i) {
                            if ((i & 63) == 0) args.Cancellation.ThrowIfCancellationRequested();
                            vals[i] = distToInput(pin.Axis[i]);
                            if (vals[i] < best) best = vals[i];
                        }
                        var pq = new PriorityQueue<(Vector3d a, Vector3d b, double fa, double fb), double>();
                        for (int i = 0; i + 1 < pin.Axis.Count; ++i) {
                            double lb = 0.5 * (vals[i] + vals[i + 1] - pin.Axis[i].Distance(pin.Axis[i + 1]));
                            pq.Enqueue((pin.Axis[i], pin.Axis[i + 1], vals[i], vals[i + 1]), lb);
                        }
                        double minRemainingLb = best;
                        int splits = 0;
                        bool budgetExhausted = false;
                        while (pq.TryDequeue(out var seg, out double lb) && best > pin.Radius) {
                            if ((splits & 63) == 0) args.Cancellation.ThrowIfCancellationRequested();
                            if (lb >= best) { minRemainingLb = Math.Min(minRemainingLb, best); break; }
                            if (lb > pin.Radius && PassageBoundSafety * PassageWrap.MaxAlpha(lb, pin.Radius, pw.OffsetRatio, pw.PullPinchPoints) >= minAllowedAlpha) {
                                minRemainingLb = Math.Min(minRemainingLb, Math.Min(best, lb));
                                break;
                            }
                            if (splits >= MaxPrecheckSplits) {
                                budgetExhausted = true;
                                minRemainingLb = Math.Min(minRemainingLb, lb);
                                break;
                            }
                            double len = seg.a.Distance(seg.b);
                            Vector3d mid = 0.5 * seg.a + 0.5 * seg.b;
                            if (mid == seg.a || mid == seg.b || len <= 1e-7 * diagonal) {
                                minRemainingLb = Math.Min(minRemainingLb, lb);
                                continue;
                            }
                            double fm = distToInput(mid);
                            if (fm < best) best = fm;
                            splits++;
                            double lb1 = 0.5 * (seg.fa + fm - seg.a.Distance(mid));
                            double lb2 = 0.5 * (fm + seg.fb - mid.Distance(seg.b));
                            pq.Enqueue((seg.a, mid, seg.fa, fm), lb1);
                            pq.Enqueue((mid, seg.b, fm, seg.fb), lb2);
                        }
                        if (pq.TryPeek(out _, out double peekLb))
                            minRemainingLb = Math.Min(minRemainingLb, peekLb);
                        if (best > pin.Radius && budgetExhausted)
                            throw new CommandException(ResultCodes.InvalidArguments,
                                "cannot certify the pin clearance within the pre-check budget (simplify the pin axis or pass a smaller pin radius)");
                        double upperAlpha = PassageBoundSafety * PassageWrap.MaxAlpha(best, pin.Radius, pw.OffsetRatio, pw.PullPinchPoints);
                        if (upperAlpha > 0 && upperAlpha < minAllowedAlpha && minRemainingLb > pin.Radius)
                            throw new CommandException(ResultCodes.InvalidArguments, "pin clearance requires alpha/offset below the CLI safety floor (pass a smaller pin radius or smaller offset_ratio)");
                    }
                }
                pw.Mesh = input;

                bool ok = pw.Compute();
                string status = ToSnake(pw.Status.ToString());
                bool wrapRan = pw.WrapCounts.Count > 0 || pw.Status == PassageWrap.PassageStatus.WrapFailed || pw.Status == PassageWrap.PassageStatus.PassageNotKept;
                string wrapStatus = wrapRan ? ToSnake(pw.WrapStatus.ToString()) : null;
                if (pw.Status == PassageWrap.PassageStatus.InvalidPins)
                    throw new CommandException(ResultCodes.InvalidArguments, "passage wrap: " + status + (pw.Error != null ? ": " + pw.Error : ""),
                        new JsonObject() { ["passage_status"] = status });
                if (pw.Status == PassageWrap.PassageStatus.Cancelled)
                    throw new CommandException(ResultCodes.Cancelled, "passage wrap cancelled",
                        new JsonObject() { ["passage_status"] = status });
                if (!ok || pw.Status != PassageWrap.PassageStatus.Success || pw.Result == null || pw.Result.TriangleCount == 0 || !pw.AllPassed) {
                    var errData = new JsonObject() {
                        ["passage_status"] = status,
                        ["wrap_status"] = wrapStatus,
                        ["bound_alpha"] = Val(pw.BoundAlpha),
                        ["estimated_triangles"] = Val(pw.EstimatedTriangles),
                        ["fallback_steps"] = pw.FallbackSteps,
                        ["bound_premises_held"] = pw.BoundPremisesHeld,
                        ["pin_results"] = FormatPinResults(pw.PinResults),
                    };
                    throw new CommandException(ResultCodes.OperationFailed, "passage wrap failed: " + status + (pw.Error != null ? ": " + pw.Error : ""), errData);
                }

                args.Cancellation.ThrowIfCancellationRequested();
                MeshFiles.Write(outputPath, pw.Result, args.Bool("binary"), warnings: warnings);

                var o = new JsonObject() { ["input"] = args.String("input"), ["output"] = args.String("output") };
                o["passage_status"] = status;
                o["wrap_status"] = wrapStatus;
                o["alpha"] = Val(pw.Alpha);
                o["offset"] = Val(pw.Offset);
                o["bound_alpha"] = Val(pw.BoundAlpha);
                o["estimated_triangles"] = Val(pw.EstimatedTriangles);
                o["fallback_steps"] = pw.FallbackSteps;
                o["simplified"] = pw.Simplified;
                o["bound_premises_held"] = pw.BoundPremisesHeld;
                o["first_attempt_failed_check"] = pw.FirstAttemptFailedCheck;
                o["all_passed"] = pw.AllPassed;
                o["pin_results"] = FormatPinResults(pw.PinResults);
                var counts = new JsonObject();
                foreach (var kv in pw.WrapCounts.OrderBy(k => k.Key, StringComparer.Ordinal)) counts[kv.Key] = kv.Value;
                o["counts"] = counts;
                o["input_mesh"] = MeshReport.Metrics(input, false);
                o["mesh"] = MeshReport.Metrics(pw.Result, args.Bool("self_intersections"));
                if (args.Bool("deviation"))
                    o["hausdorff"] = Hausdorff(input, pw.Result);
                o["warnings"] = Warnings(warnings);
                return o;
            };
            return c;
        }
    }
}
