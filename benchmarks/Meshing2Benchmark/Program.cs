using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Meshing2Acceptance
{
    /// <summary>
    /// The acceptance gates of the 2D mesher. Every command runs the oracle's self-check first and stops if it fails. See README.md.
    /// Exit codes: 0 passed, 1 a gate failed, 2 wrong usage, 3 the oracle's self-check failed.
    /// </summary>
    internal static class Program
    {
        const string Usage = @"Meshing2Benchmark <command>
  selfcheck                         the oracle rejects broken results (runs before every command)
  ci                                selfcheck, differential of the CI subset, golden check: what CI runs
  (any command) --oracle reference  every oracle check exact, without the floating-point filters and indexes (audits; slow)
  differential [--larger]           M1 against NetTopologySuite; --larger adds the bigger cases
  golden check [--milestone M1] [--mode constrained]     recompute the golden rows and compare
  golden update --milestone M1 [--mode constrained] --reasons <file>
                                    rewrite the rows; <file> has one line per changed case: <case><TAB><reason>
  golden verify-changes --base <old.json> [--current <new.json>] [--milestone M1] [--mode constrained]
                                    every changed row states a new reason (the gate on a pull request); without --current,
                                    the golden file of --milestone/--mode is compared
  oracle --milestone M1|M2|M3 --input <in.txt> --output <out.txt> [--tube 0|auto|<value>] [--stated-area <a> [--stated-area-tolerance <t>]] [--case <id>] [--row <file>] [--snapped-area]
                                    judge any triangulation in the plain text format; a standalone check
  case --case <id> --output <file>  write one case in the plain text input format
  mesh --case <id> --output <file>  our mesher on one case (the candidate of the golden rows), written in the plain text output
                                    format, or Triangle .node/.ele/.poly files if <file> ends so; prints the row's fingerprints and
                                    whether they equal the golden row
  mesh --input <in.txt|in.poly|in.node> --output <file> [--milestone M1|M2|M3] [--min-angle d] [--max-area a] [--steiner-limit n]
                                    the same for an input file (the text input format or Triangle's); an input equal to a case is
                                    that case; otherwise the milestone is inferred from its options and default expectations judge it
  cases                             list the cases with their generators and input hashes
  compare [--rows <file>]           our rows against rows of another producer, read from <file> or G3_MESH2_REFERENCE_ROWS;
                                    skipped with a message if there are none; not part of CI
  catalogue                         print the failure catalogue table (the table only: paste it below the legend of docs/design/MESHING2D_CATALOGUE.md, do not redirect over the file)
  format-tables                     print the generated parts of docs/design/MESHING2D_GOLDEN_FORMAT.md
  perf [--sizes 1000,4096,...] [--kinds uniform,grid,utm,clustered] [--repeats 5]
                                    time and allocation of the M1 kernel alone (spec 3.1)
  snapcost [--filter water] [--grid 12,16,20]   (prototype SR + SRR restore on the corpus, extent / 2^k pixels; timing only)
  planarmap [--kinds soup,bundle,...] [--sizes small,large|<n>] [--tolerances 0,9.5367431640625e-07] [--repeats 3] [--judge [--judge-limit 40000]]
                                    the constrained mesher as an exact planar map on near-degenerate segment sets, with two yardsticks
                                    (docs/research/ROBUST_PLANAR_MAPS_2026-11.md); a measurement, not a gate
  rows [--milestone M3] [--filter F-4] [--seconds 60] [--fast] [--pending] [--mode constrained] [--snapped-area]   (--fast skips the slow rows; --pending also runs pending rows; --snapped-area reports mesh - snapped area, slow)
  corpus [--dir <d>] [--angles 0,20,25,30] [--filter water] [--seconds 120] [--judge-limit 60000] [--mode constrained] [--snapped-area]
                                    public inputs fetched by corpus/fetch.py, meshed and judged; statistics only
                                    run the covered catalogue rows one at a time: verdict, time; a row past the limit is reported and skipped
  perf --m2 [--sizes ...] [--kinds coastline,parcels,crossings] [--repeats 3]
                                    the same for the constrained mesher
  angles [--cases f-11/a,...|all] [--angles case,20,30,33] [--repeats 3] [--no-oracle] [--mode constrained]
                                    quality statistics per case and minimum angle: counts, angles, histogram, time, verdict, against
                                    the reference rows of the design notes (MESHING2D_GRADING.md section 5)
  perf --quality [--sizes 30,60,120] [--repeats 1] [--angle 30]
                                    the quality mesher on jittered parcels (side x side rings), with a snap pixel of 1/64 cell and without
";

        static int Main(string[] args)
        {
            if (args.Length == 0) { Console.Error.WriteLine(Usage); return 2; }
            try { Oracle.ValidateSourceIndexSettings(); }
            catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); return 2; }
            // --oracle reference: every check (the self-check too) on the exact reference path, for audits
            string oracleMode = Arg(args, "--oracle");
            if (oracleMode != null && oracleMode != "reference" && oracleMode != "fast") { Console.Error.WriteLine("--oracle takes reference or fast"); return 2; }
            Oracle.ForceReference = oracleMode == "reference";
            // the oracle's index variables (G3_ORACLE_POINT_INDEX, G3_ORACLE_EDGE_INDEX): a wrong value stops here, before any work
            try { Oracle.IndexSettings(); }
            catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); return 2; }
            // mesh --no-oracle times the mesher alone: nothing is judged, so the self-check is not needed either
            if (args[0] == "mesh" && Has(args, "--no-oracle")) return Mesh(args);
            // the lfs yardstick judges nothing either (docs/research/GEOGRAM_MEASUREMENTS_2026-11.md, item 2)
            if (args[0] == "lfs") return LfsYardstick.Run(args, Arg);
            // the quality statistics judge with the oracle unless --no-oracle; no self-check needed for the statistics alone
            if (args[0] == "angles" && Has(args, "--no-oracle")) return AngleStats.Run(args, Arg);
            var items = SelfCheck.Run();
            var failed = items.Where(i => !i.Passed).ToList();
            foreach (var item in failed) Console.Error.WriteLine("SELF-CHECK FAILED: " + item.Name + ": " + item.Detail);
            if (failed.Count > 0) return 3;
            // (the commands that print a generated document part keep stdout for that part: a redirect must not capture this line)
            (args[0] == "catalogue" || args[0] == "format-tables" ? Console.Error : Console.Out).WriteLine("oracle self-check: " + items.Count + " checks passed");
            try {
                switch (args[0]) {
                    case "selfcheck": return 0;
                    case "ci": {
                        // every milestone with a candidate: M2 and M3 rows are checked as soon as they exist (second review, finding 11)
                        int a = RunDifferential(false), b = GoldenCheck(Milestone.M1), c = GoldenCheck(Milestone.M2), d = GoldenCheck(Milestone.M3), e = GoldenCheck(Milestone.M3, true);
                        return a != 0 || b != 0 || c != 0 || d != 0 || e != 0 ? 1 : 0;
                    }
                    case "differential": return RunDifferential(Has(args, "--larger"));
                    case "golden": return Golden(args);
                    case "oracle": return OracleCommand(args);
                    case "case": return WriteCase(args);
                    case "mesh": return Mesh(args);
                    case "cases": return ListCases();
                    case "compare": return Compare(args);
                    case "catalogue": Console.Write(Catalogue.Markdown()); return 0;
                    case "format-tables": PrintFormatTables(); return 0;
                    case "perf": return Perf.Run(args, Arg);
                    case "rows": return RunRows(args);
                    case "corpus": return Corpus.Run(args, Arg);
                    case "snapcost": return SnapCost.Run(args, Arg);
                    case "planarmap": return PlanarMapStress.Run(args, Arg);
                    case "gridcounts": return GridCounts.Run(args, Arg);
                    case "angles": return AngleStats.Run(args, Arg);
                    default: Console.Error.WriteLine(Usage); return 2;
                }
            } catch (FormatException e) {
                Console.Error.WriteLine("bad input: " + e.Message);
                return 2;
            }
        }

        static int RunRows(string[] args)
        {
            var m = MilestoneArg(args, Milestone.M3);
            string filter = Arg(args, "--filter");
            int seconds = int.Parse(Arg(args, "--seconds") ?? "60", System.Globalization.CultureInfo.InvariantCulture);
            // --mode constrained: the M3 rows in the constrained quality mode (lenses, judged as constrained Delaunay), for measurements
            string modeArg = Arg(args, "--mode");
            if (modeArg != null && modeArg != "constrained") { Console.Error.WriteLine("--mode: only \"constrained\" is known"); return 2; }
            var candidate = CandidateRegistry.For(m);
            if (candidate == null) { Console.WriteLine("no candidate for " + m); return 1; }
            int bad = 0;
            foreach (var row in Catalogue.Rows()) {
                if (row.Case == null || row.Case.Milestone != m || (row.State != CaseState.Covered && !Has(args, "--pending"))) continue;
                if (filter != null && !row.Id.StartsWith(filter, StringComparison.OrdinalIgnoreCase)) continue;
                if (Has(args, "--fast") && row.Slow) continue;
                // the catalogue's input objects are shared: the mode is set for this row's run and judgement only
                bool wasConstrained = row.Case.Input.ConstrainedQuality;
                row.Case.Input.ConstrainedQuality = wasConstrained || (modeArg != null && !row.Case.Input.Conforming);
                try {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Mesh2Output output = null; Exception error = null;
                    var thread = new System.Threading.Thread(() => { try { MeshCommand.ApplyRefinementVariant(); output = candidate.Run(row.Case.Input); } catch (Exception e) { error = e; } }, 256 << 20);
                    thread.IsBackground = true;
                    thread.Start();
                    if (!thread.Join(seconds * 1000)) { Console.WriteLine(row.Id + ": TIMEOUT after " + seconds + " s"); ++bad; continue; }
                    double meshMs = sw.Elapsed.TotalMilliseconds;
                    if (error != null) { Console.WriteLine(row.Id + ": THREW " + error.GetType().Name + ": " + error.Message); ++bad; continue; }
                    var report = Oracle.Check(row.Case.Input, output, Has(args, "--snapped-area") ? row.Case.Expect.WithSnappedArea() : row.Case.Expect);
                    string text = report.ToString();
                    Console.WriteLine(row.Id + ": " + (report.Ok ? "ok" : "FAIL " + (text.Length > 400 ? text.Substring(0, 400) : text)) + " | " + output.Triangles.Length + " triangles, " + output.VX.Length + " vertices, "
                        + (report.ExcusedSummary() != "" ? report.ExcusedSummary() + ", " : "") + "mesh " + meshMs.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms, total " + sw.Elapsed.TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms");
                    if (!report.Ok) ++bad;
                } finally { row.Case.Input.ConstrainedQuality = wasConstrained; }
            }
            return bad == 0 ? 0 : 1;
        }

        static bool Has(string[] args, string name) => args.Contains(name);
        static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        static Milestone MilestoneArg(string[] args, Milestone fallback)
        {
            string text = Arg(args, "--milestone");
            return text == null ? fallback : (Milestone)Enum.Parse(typeof(Milestone), text);
        }

        static string RepositoryFile(string relative)
        {
            for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "geometry3Sharp_netstandard.csproj"))) return Path.Combine(dir.FullName, relative);
            throw new InvalidOperationException("run this inside the repository");
        }

        static string GoldenPath(Milestone m, bool constrained = false) => RepositoryFile(Path.Combine("benchmarks", "Meshing2Benchmark", "golden", m.ToString().ToLowerInvariant() + (constrained ? "-constrained" : "") + ".json"));

        static GoldenFile LoadGolden(Milestone m, bool constrained = false)
        {
            string path = GoldenPath(m, constrained);
            return File.Exists(path) ? GoldenFile.Parse(File.ReadAllText(path)) : new GoldenFile();
        }

        static IEnumerable<Mesh2Case> GoldenCases(Milestone m, bool constrained = false) => constrained ? ConstrainedGoldenCases.Ci() : m == Milestone.M1 ? M1Cases.Ci() : Catalogue.Rows().Where(r => r.Case != null && r.Case.Milestone == m && r.State == CaseState.Covered && !r.Slow).Select(r => r.Case);

        static int RunDifferential(bool larger)
        {
            var cases = M1Cases.Ci().Concat(larger ? M1Cases.Larger() : new Mesh2Case[0]);
            var candidate = CandidateRegistry.For(Milestone.M1);
            var reference = new NtsReference();
            var tally = new Dictionary<DiffOutcome, int>();
            int problems = 0;
            foreach (var c in cases) {
                var result = Differential.Compare(c, candidate, reference);
                tally.TryGetValue(result.Outcome, out int n); tally[result.Outcome] = n + 1;
                if (result.Outcome != DiffOutcome.SameTriangles && result.Outcome != DiffOutcome.BothValid) Console.WriteLine(result);
                if (result.IsFailure) ++problems;
            }
            Console.WriteLine("differential " + candidate.Name + " against " + reference.Name + ": " +
                string.Join(", ", tally.OrderBy(p => p.Key).Select(p => p.Key + " " + p.Value)));
            return problems == 0 ? 0 : 1;
        }

        static int GoldenCheck(Milestone m, bool constrained = false)
        {
            var candidate = CandidateRegistry.For(m);
            if (candidate == null) { Console.WriteLine("golden " + m + ": no candidate yet, nothing to compare"); return 0; }
            var file = LoadGolden(m, constrained);
            var problems = GoldenProcess.Check(file, GoldenCases(m, constrained), candidate);
            foreach (var p in problems) Console.WriteLine("GOLDEN " + p);
            Console.WriteLine("golden " + m + (constrained ? " constrained" : "") + ": " + file.Rows.Count + " rows, " + problems.Count + " differences");
            return problems.Count == 0 ? 0 : 1;
        }

        static int Golden(string[] args)
        {
            string verb = args.Length > 1 ? args[1] : "check";
            string mode = Arg(args, "--mode");
            if (Has(args, "--mode") && mode == null) { Console.Error.WriteLine("--mode requires a value"); return 2; }
            if (mode != null && mode != "constrained") { Console.Error.WriteLine("--mode: only constrained is known"); return 2; }
            bool constrained = mode == "constrained";
            if (constrained && MilestoneArg(args, Milestone.M1) != Milestone.M3) {
                Console.Error.WriteLine("--mode constrained requires --milestone M3"); return 2;
            }
            if (verb == "check") return GoldenCheck(MilestoneArg(args, Milestone.M1), constrained);
            if (verb == "verify-changes") {
                var before = GoldenFile.Parse(File.ReadAllText(Arg(args, "--base")));
                string current = Arg(args, "--current") ?? GoldenPath(MilestoneArg(args, Milestone.M1), constrained);
                var problems = GoldenProcess.VerifyChanges(before, GoldenFile.Parse(File.ReadAllText(current)));
                foreach (var p in problems) Console.WriteLine("GOLDEN " + p);
                Console.WriteLine("golden changes: " + problems.Count + " without a reason");
                return problems.Count == 0 ? 0 : 1;
            }
            if (verb == "update") {
                var m = MilestoneArg(args, Milestone.M1);
                var candidate = CandidateRegistry.For(m);
                if (candidate == null) { Console.Error.WriteLine("no candidate registered for " + m + ": nothing can be recorded"); return 1; }
                string reasonsPath = Arg(args, "--reasons");
                var reasons = new Dictionary<string, string>();
                if (reasonsPath != null)
                    foreach (var line in File.ReadAllLines(reasonsPath)) {
                        int tab = line.IndexOf('\t');
                        if (tab > 0) reasons[line.Substring(0, tab)] = line.Substring(tab + 1).Trim();
                    }
                var reference = new NtsReference();
                Func<Mesh2Case, Mesh2Output, OracleReport, string> differential = null;
                if (m == Milestone.M1)
                    differential = (c, o, r) => {
                        var result = Differential.Compare(c, candidate, reference);
                        return result.IsFailure ? result.ToString() : null;
                    };
                var file = LoadGolden(m, constrained);
                var problems = GoldenProcess.Update(file, GoldenCases(m, constrained), candidate, differential, reasons);
                foreach (var p in problems) Console.WriteLine("REFUSED " + p);
                if (problems.Count > 0) { Console.WriteLine("nothing written: " + problems.Count + " problems"); return 1; }
                Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath(m, constrained)));
                File.WriteAllText(GoldenPath(m, constrained), file.Write());
                Console.WriteLine("wrote " + GoldenPath(m, constrained) + ": " + file.Rows.Count + " rows");
                return 0;
            }
            Console.Error.WriteLine(Usage);
            return 2;
        }

        static int OracleCommand(string[] args)
        {
            string inputPath = Arg(args, "--input"), outputPath = Arg(args, "--output");
            if (inputPath == null || outputPath == null) { Console.Error.WriteLine(Usage); return 2; }
            var input = TextFormat.ReadInput(File.ReadAllText(inputPath));
            var output = TextFormat.ReadOutput(File.ReadAllText(outputPath), out string producer);
            var e = MeshCommand.OracleExpectation(MilestoneArg(args, Milestone.M1), Arg(args, "--tube"), Arg(args, "--stated-area"), Arg(args, "--stated-area-tolerance"));
            e.ReportSnappedArea = Has(args, "--snapped-area");
            if (Environment.GetEnvironmentVariable("G3_ORACLE_TIMING") != null) Console.Error.WriteLine("ORACLE-JUDGE-BEGIN");
            var report = Oracle.Check(input, output, e);
            foreach (var v in report.Violations) Console.WriteLine("VIOLATION " + v);
            Console.WriteLine((report.Ok ? "VALID" : "INVALID") + " " + producer + ": " + output.Triangles.Length + " triangles, unique " + report.Unique.ToString().ToLowerInvariant()
                + ", twice the area " + report.Area2 + ", min_angle_sin2 " + (report.MinSin2?.ToDecimal(GoldenRow.MinAngleDigits) ?? "-"));
            if (report.ExcusedSummary() != "") Console.WriteLine("SUMMARY " + report.ExcusedSummary());
            string rowPath = Arg(args, "--row");
            if (rowPath != null) {
                var c = new Mesh2Case { Id = Arg(args, "--case") ?? Path.GetFileNameWithoutExtension(inputPath), Milestone = e.Milestone, Input = input, Generator = Arg(args, "--generator") ?? "text:" + Path.GetFileName(inputPath), Expect = e };
                File.WriteAllText(rowPath, MiniJson.Write(GoldenRow.From(c, producer, output, report, report.Ok ? "" : report.ToString()).ToJson()));
            }
            return report.Ok ? 0 : 1;
        }

        static IEnumerable<Mesh2Case> AllCases() => M1Cases.Ci().Concat(M1Cases.Larger()).Concat(Catalogue.Rows().Where(r => r.Case != null).Select(r => r.Case)).GroupBy(c => c.Id).Select(g => g.First());

        static int WriteCase(string[] args)
        {
            string id = Arg(args, "--case"), path = Arg(args, "--output");
            var c = AllCases().FirstOrDefault(x => x.Id == id);
            if (c == null || path == null) { Console.Error.WriteLine("unknown case or no --output: " + id); return 2; }
            File.WriteAllText(path, TextFormat.WriteInput(c.Input));
            return 0;
        }

        static int Mesh(string[] args) =>
            // outside the repository there are no golden rows (--input still works)
            MeshCommand.Execute(args.Skip(1).ToList(), Console.Out, Console.Error, AllCases().ToList(), GoldenDirOrNull());

        static string GoldenDirOrNull()
        {
            try { return Path.GetDirectoryName(GoldenPath(Milestone.M1)); } catch (InvalidOperationException) { return null; }
        }

        static int ListCases()
        {
            foreach (var c in AllCases()) Console.WriteLine(c.Id + "\t" + c.Milestone + "\t" + TextFormat.InputSha256(c.Input) + "\t" + c.Generator);
            return 0;
        }

        static void PrintFormatTables()
        {
            Console.WriteLine("@@input");
            var example = Generators.Literal(0, 0, 1, 0, 0, 1);
            Console.Write(TextFormat.WriteInput(example));
            Console.WriteLine("@@inputhash");
            Console.WriteLine(TextFormat.InputSha256(example));
            Console.WriteLine("@@square1");
            var a = new Mesh2Output { VX = new double[] { 0, 1, 1, 0 }, VY = new double[] { 0, 0, 1, 1 }, Triangles = new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 3 } }, Subsegments = new List<SubsegmentOutput> { new SubsegmentOutput(0, 1), new SubsegmentOutput(1, 2) } };
            Console.Write(Fingerprint.TriangleLines(a));
            Console.WriteLine("@@square1hash");
            Console.WriteLine(Fingerprint.Triangles(a));
            Console.WriteLine("@@square2");
            var b = new Mesh2Output { VX = a.VX, VY = a.VY, Triangles = new[] { new[] { 0, 1, 3 }, new[] { 1, 2, 3 } } };
            Console.Write(Fingerprint.TriangleLines(b));
            Console.WriteLine("@@square2hash");
            Console.WriteLine(Fingerprint.Triangles(b));
            Console.WriteLine("@@segments");
            Console.Write(Fingerprint.SubsegmentLines(a));
            Console.WriteLine("@@segmentshash");
            Console.WriteLine(Fingerprint.Subsegments(a));
            Console.WriteLine("@@vertices");
            Console.Write(Fingerprint.VertexLines(a));
            Console.WriteLine("@@verticeshash");
            Console.WriteLine(Fingerprint.Vertices(a));
            Console.WriteLine("@@random");
            var r = new SplitMix64(1);
            Console.WriteLine(r.Next().ToString("x16") + " " + r.Next().ToString("x16"));
            Console.WriteLine("@@cases");
            foreach (var c in Catalogue.ReferenceCases())
                Console.WriteLine("| `" + c.Id + "` | " + c.Milestone + " | `" + c.Generator.Replace("|", "\\|") + "` | `" + TextFormat.InputSha256(c.Input) + "` |");
        }

        /// <summary>Not a gate: rows of another producer live outside the repository until the owner decides on publishing them.</summary>
        static int Compare(string[] args)
        {
            string path = Arg(args, "--rows") ?? Environment.GetEnvironmentVariable("G3_MESH2_REFERENCE_ROWS");
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) {
                Console.WriteLine("SKIPPED: no reference rows (--rows <file> or G3_MESH2_REFERENCE_ROWS). Comparison with another producer is optional and not part of CI.");
                return 0;
            }
            var theirs = GoldenFile.Parse(File.ReadAllText(path));
            var ours = Enum.GetValues(typeof(Milestone)).Cast<Milestone>().SelectMany(m => LoadGolden(m).Rows).ToDictionary(r => r.Case);
            string reasonsPath = Arg(args, "--reasons");
            var reasons = new Dictionary<string, string>();
            if (reasonsPath != null)
                foreach (var line in File.ReadAllLines(reasonsPath)) {
                    int tab = line.IndexOf('\t');
                    if (tab > 0) reasons[line.Substring(0, tab)] = line.Substring(tab + 1).Trim();
                }
            int same = 0, explained = 0, open = 0, notOurs = 0;
            foreach (var row in theirs.Rows) {
                if (!ours.TryGetValue(row.Case, out var mine)) { ++notOurs; Console.WriteLine("NO ROW OF OURS " + row.Case); continue; }
                var differences = RowComparison.Compare(mine, row);
                if (differences.Count == 0) { ++same; continue; }
                if (reasons.TryGetValue(row.Case, out string reason)) { ++explained; Console.WriteLine("EXPLAINED " + row.Case + ": " + reason); continue; }
                ++open;
                Console.WriteLine("DIFFERS " + row.Case + " (" + mine.Producer + " and " + row.Producer + "): " + string.Join("; ", differences));
            }
            Console.WriteLine("compared with " + path + ": " + same + " agree, " + explained + " differ with a reason, " + open + " differ without a reason, " + notOurs + " have no row of ours");
            Console.WriteLine("A reference is not truth. A difference needs a reason, and either side may be at fault: run the oracle on both outputs.");
            return open == 0 ? 0 : 1;
        }
    }
}
