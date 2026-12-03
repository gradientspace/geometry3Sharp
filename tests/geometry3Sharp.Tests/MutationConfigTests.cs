using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The shards of tests/mutation/stryker-mesh-*.json split files at character offsets (File.cs{a..b}): each split
    /// must be at the start of its method (tests/mutation/README.md), and the shards of a file must meet there.
    /// </summary>
    public class MutationConfigTests
    {
        // the methods the splits of a file are at, in order
        static readonly Dictionary<string, string[]> SplitMethod = new Dictionary<string, string[]>() {
            ["mesh_ops/ExactMeshArrangement.cs"] = new[] { "void build_triangles(", "int candidates(", "void triangulate_touched(" },
            ["mesh_ops/ExactMeshBoolean.cs"] = new[] { "public static EdgeTable Build(", "internal static double far_term(", "void verify_traced(",
                "static double[] corner_box(", "internal static int plane_side_abs(", "internal static double snap_half(", "internal static bool tree_decides(", "internal static int orient3d_filtered(" },
            ["mesh_ops/MeshRoundingRepair.cs"] = new[] { "public bool Apply(", "Vector3d pos(", "void position_add(", "void rebuild_tree(", "List<int> degenerate_triangles(", "void ghost_add(", "static double segments_distance(", "bool try_zip(", "List<int> strip_around(", "static double ulp(", "void set_vertex(", "int position_search(", "internal void forget_failed_pairs(", "void fix_intersection(" },
            ["mesh_ops/SolidBooleanPipeline.cs"] = new[] { "bool compute(", "internal static void SeparateSelfContactsChecked(", "static bool closed_and_consistent(", "static bool IsFinite(" },
            ["mesh_ops/MeshMiteredOffset.cs"] = new[] { "bool compute_in_work_frame(", "static void extract_welded_work_mesh(", "static void link_umbrella_tris(", "static void collect_violated_endpoint_planes(", "static bool try_strict_cone_axis(" },
            ["mesh_ops/ExactMeshPartition.cs"] = new[] { "static int find_mask_id(", "bool run_rounding_pipeline(", "static bool tri_runs(",
                "static void pair_nonmanifold_shell_edge(", "bool try_coupled_edge_collapse(", "int pick_absorption_target(" },
            ["mesh_ops/PolyhedralEnvelope.cs"] = new[] { "void add(", "static long bit_length(", "public bool ContainsTriangle(" },
            ["mesh_ops/ExactMeshGeodesicDistance.cs"] = new[] { "void Add(" },
            ["mesh_ops/PolyhedralGeodesicDistance.cs"] = new[] { "double Len(", "int PopMin(", "void MakeChild(", "internal static double OpeningCharge(" },
            ["math/ExactPredicates.cs"] = new[] { "static void negate128(" },
            // (generated: a regeneration that moves the split fails here, then move the span of bisector-1 / -2)
            ["math/Generated/BisectorPredicates.cs"] = new[] { "internal static int DetSitesNormal(ref FixedPoint3 o," },
        };

        // files mutated in narrow spans (not split from start to end): per file, each span's first line and the line after its last
        // (trimmed starts), in order; a source edit that moves them fails here, then recompute the spans of the configs
        static readonly Dictionary<string, (string first, string after)[]> NarrowSpans = new Dictionary<string, (string, string)[]>() {
            ["comp_geom/QualityMesh2.cs"] = new[] {
                ("if (hasMax && !maxPhase) {", "// On the grid a refusal is not final"),
                ("if (options.CoarseningRounds > 0 && options.SizeFunction == null", "if (options.SmoothingPasses > 0) SmoothSteiner();"),
                ("internal static bool IdleRound(", "bool LockedSeg("),
                ("byte[] coarseDirty;", "/// Post-refinement Steiner-point reduction (spec O14)"),
                ("void RelocateForMaxAngle()", "/// One optimal-Delaunay-triangulation smoothing pass"),
                ("int OdtSmooth()", "bool FreeSteiner(int v)"),
                ("bool BadByMaxAngle(int t)", "/// <summary> t is bad by either angle bound"),
                ("if (!chosen && tryOffCentre && hasMax", "else if (chosen) c = picked;"),
                ("bool MaxAngleCandidate(", "/// <summary> visibility walk from t"),
            },
        };

        // (the repair of a failed check: resplit.py reads the anchors of NarrowSpans and rewrites the spans of the configs)
        const string Fix = " (run: python3 tests/mutation/resplit.py apply)";

        [Fact]
        public void NarrowSpans_StartAndEndAtTheirLines()
        {
            string root = RepoRoot();
            Assert.NotNull(root);
            var spans = new Dictionary<string, List<(int a, int b)>>();
            foreach (string cfg in Directory.GetFiles(Path.Combine(root, "tests", "mutation"), "stryker-mesh-*.json"))
                foreach (Match m in Regex.Matches(File.ReadAllText(cfg), @"""\*\*/([^""{}]+)\{(\d+)\.\.(\d+)\}"""))
                    if (NarrowSpans.ContainsKey(m.Groups[1].Value))
                        (spans.TryGetValue(m.Groups[1].Value, out var l) ? l : (spans[m.Groups[1].Value] = new List<(int, int)>()))
                            .Add((int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)));
            Assert.Equal(NarrowSpans.Keys.OrderBy(k => k), spans.Keys.OrderBy(k => k));
            foreach (var kv in spans) {
                string text = File.ReadAllText(Path.Combine(root, kv.Key)).Replace("\r\n", "\n");
                var s = kv.Value.OrderBy(x => x.a).ToList();
                var want = NarrowSpans[kv.Key];
                Assert.True(want.Length == s.Count, kv.Key + ": " + s.Count + " spans in the configs, " + want.Length + " in NarrowSpans" + Fix);
                string LineAt(int off)
                {
                    Assert.True(off > 0 && off < text.Length && text[off - 1] == '\n', kv.Key + ": " + off + " is not at a line start" + Fix);
                    int end = text.IndexOf('\n', off);
                    return text.Substring(off, end - off).Trim();
                }
                for (int i = 0; i < s.Count; ++i) {
                    Assert.True(i == 0 || s[i - 1].b <= s[i].a, kv.Key + ": spans overlap" + Fix);
                    Assert.True(LineAt(s[i].a).StartsWith(want[i].first), kv.Key + ": span " + i + " starts at \"" + LineAt(s[i].a) + "\", not at " + want[i].first + Fix);
                    Assert.True(LineAt(s[i].b).StartsWith(want[i].after), kv.Key + ": span " + i + " ends before \"" + LineAt(s[i].b) + "\", not before " + want[i].after + Fix);
                }
            }
        }

        static string RepoRoot()
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, "tests", "mutation")) && File.Exists(Path.Combine(d.FullName, "CLAUDE.md")))
                    return d.FullName;
            return null;
        }

        [Fact]
        public void ShardSplits_AreAtTheStartOfTheirMethod()
        {
            string root = RepoRoot();
            Assert.NotNull(root);
            var spans = new Dictionary<string, List<(long a, long b)>>();
            foreach (string cfg in Directory.GetFiles(Path.Combine(root, "tests", "mutation"), "stryker-mesh-*.json"))
                foreach (Match m in Regex.Matches(File.ReadAllText(cfg), @"""\*\*/([^""{}]+)\{(\d+)\.\.(\d+)\}"""))
                    if (!NarrowSpans.ContainsKey(m.Groups[1].Value)) {
                        (spans.TryGetValue(m.Groups[1].Value, out var l) ? l : (spans[m.Groups[1].Value] = new List<(long, long)>()))
                            .Add((long.Parse(m.Groups[2].Value), long.Parse(m.Groups[3].Value)));
                    }
            Assert.Equal(SplitMethod.Keys.OrderBy(k => k), spans.Keys.OrderBy(k => k));
            foreach (var kv in spans) {
                // (as Stryker reads it in the mutation workflow, on Linux: the text without a byte order mark, with the
                // line endings of the repository, LF; a checkout on Windows may have converted them to CRLF)
                string text = File.ReadAllText(Path.Combine(root, kv.Key)).Replace("\r\n", "\n");
                var s = kv.Value.OrderBy(x => x.a).ToList();
                Assert.Equal(0, s[0].a);
                Assert.Equal(SplitMethod[kv.Key].Length, s.Count - 1);
                Assert.True(s[s.Count - 1].b >= text.Length, kv.Key + ": the last shard does not reach the end");
                for (int i = 1; i < s.Count; ++i) {
                    Assert.True(s[i - 1].b == s[i].a, kv.Key + ": shards do not meet");
                    int off = (int)s[i].a;
                    Assert.True(off < text.Length && text[off - 1] == '\n', kv.Key + ": split " + off + " is not at a line start");
                    // the method's first line, after its attributes (and comments between them)
                    var lines = text.Substring(off).Split('\n').Select(x => x.Trim()).ToList();
                    int k = 0;
                    while (lines[k].StartsWith("[") || lines[k].StartsWith("//"))
                        ++k;
                    string method = SplitMethod[kv.Key][i - 1];
                    Assert.True(lines[k].StartsWith(method), kv.Key + ": split " + off + " is at \"" + lines[k] + "\", not at " + method);
                }
            }
        }

        static Dictionary<string, string> TestFilters(string root)
        {
            var filters = new Dictionary<string, string>();
            foreach (string cfg in Directory.GetFiles(Path.Combine(root, "tests", "mutation"), "*.json")) {
                // every config has a filter (without one Stryker runs every test of the project), a plain JSON string
                // without escapes (the match would end at an escaped quote)
                Match m = Regex.Match(File.ReadAllText(cfg), @"""test-case-filter""\s*:\s*""((?:[^""\\]|\\.)*)""");
                Assert.True(m.Success, cfg + ": no test-case-filter");
                Assert.DoesNotContain("\\", m.Groups[1].Value);
                filters[Path.GetFileNameWithoutExtension(cfg)] = m.Groups[1].Value;
            }
            return filters;
        }

        // the terms of a filter: its |-alternatives, parentheses removed
        static string[] Alternatives(string filter) => filter.Split('|').Select(t => t.Trim('(', ')')).ToArray();

        [Fact]
        public void TestFilters_EveryTermNamesTests()
        {
            // a FullyQualifiedName term that names no test (a typo, a renamed class) silently drops those tests; a
            // negated term or a DisplayName exclusion that matches nothing silently excludes nothing (the display name
            // of a theory case comes from its data: the excluded word must occur in the test sources)
            string root = RepoRoot();
            Assert.NotNull(root);
            var names = typeof(MutationConfigTests).Assembly.GetTypes()
                .SelectMany(t => t.GetMethods().Where(mi => mi.GetCustomAttributes(typeof(FactAttribute), true).Length > 0)
                    .Select(mi => t.FullName + "." + mi.Name)).ToList();
            string sources = string.Join("\n", Directory.GetFiles(Path.Combine(root, "tests", "geometry3Sharp.Tests"), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)).Select(File.ReadAllText));
            // the classes of *.CsCheck.cs files are compiled on net10.0 only (the csproj drops them on net48; the shards
            // run on net10.0): on net48 a term may name one of them
            var netOnlyClasses = new List<string>();
#if NETFRAMEWORK
            foreach (string f in Directory.GetFiles(Path.Combine(root, "tests", "geometry3Sharp.Tests"), "*.CsCheck.cs", SearchOption.AllDirectories))
                foreach (Match c in Regex.Matches(File.ReadAllText(f), @"\bclass\s+(\w+)"))
                    netOnlyClasses.Add("geometry3Sharp.Tests." + c.Groups[1].Value + ".");
#endif
            var filters = TestFilters(root);
            Assert.True(filters.Count >= 24);
            foreach (var kv in filters)
                foreach (string alt in Alternatives(kv.Value))
                    foreach (string cond in alt.Split('&')) {
                        Match m = Regex.Match(cond, @"^FullyQualifiedName!?~(.+)$");
                        // (the coverage-based sets of tests/mutation/coverage_select.py: exact method names, and the rows of a
                        // theory whose display name contains a word of its data)
                        Match e = Regex.Match(cond, @"^FullyQualifiedName=(.+)$");
                        Match d = Regex.Match(cond, @"^DisplayName!?~([\w^.\- ]+)$");
                        Assert.True(m.Success || e.Success || d.Success, kv.Key + ": unknown condition " + cond);
                        if (m.Success)
                            Assert.True(names.Any(n => n.Contains(m.Groups[1].Value)) || netOnlyClasses.Any(n => n.Contains(m.Groups[1].Value)), kv.Key + ": " + cond + " names no test");
                        else if (e.Success)
                            Assert.True(names.Contains(e.Groups[1].Value), kv.Key + ": " + cond + " names no test method");
                        else if (cond.StartsWith("DisplayName!~"))
                            Assert.True(sources.Contains("\"" + d.Groups[1].Value), kv.Key + ": " + cond + " names no test case");
                        else
                            // (a row of a theory: a string of its data, an enum value such as Union, or a number)
                            Assert.True(sources.Contains("\"" + d.Groups[1].Value) || sources.Contains("." + d.Groups[1].Value)
                                || Regex.IsMatch(sources, @"[(, ]" + Regex.Escape(d.Groups[1].Value) + @"[,)]"), kv.Key + ": " + cond + " names no test case");
                    }
        }

        [Fact]
        public void ArrangementParts_ExactMeshBooleanTests_IsTheClassItself_WithThreeNamedExtrasInPart3()
        {
            // the term `ExactMeshBooleanTests` is a substring match and pulled in 11 classes named after it (about 131 s of
            // 198 s): the coverage capture of the four parts never ended (350 min). The class itself, with the trailing dot;
            // the three tests of those classes that kill survivors of arrangement-3 (measured) are named one by one
            string root = RepoRoot();
            Assert.NotNull(root);
            var filters = TestFilters(root);
            string[] extras = {
                "FullyQualifiedName~ExactMeshBooleanTestsIssue710.TinyCubes_UnderSimilarity",
                "FullyQualifiedName~ExactMeshBooleanTestsTraced.Traced_SameThresholdsAsOwnRays_ExceptWithinTheBoundOfAHalfInteger",
                "FullyQualifiedName~ExactMeshBooleanTestsTraced.Traced_SerialEqualsParallel_RepeatedAndReused" };
            for (int i = 1; i <= 4; ++i) {
                var terms = Alternatives(filters["stryker-mesh-arrangement-" + i]).ToList();
                Assert.Contains("FullyQualifiedName~ExactMeshBooleanTests.", terms);
                Assert.DoesNotContain("FullyQualifiedName~ExactMeshBooleanTests", terms);
                Assert.Equal(i == 3 ? 3 : 0, terms.Count(t => t.StartsWith("FullyQualifiedName~ExactMeshBooleanTests") && t != "FullyQualifiedName~ExactMeshBooleanTests."));
                if (i == 3) foreach (string e in extras) Assert.Contains(e, terms);
            }
        }

        [Fact]
        public void InputOrderTests_RunInEveryShardThatMutatesTheCodeOfTheCanonicalOrder()
        {
            // #1464: the shards whose span holds the ordering of the pieces, the inside-out triangle, SortPoints, the constraint's
            // direction in triangulate_touched and the fan start / exact InCircle of ExactPlanarSimplify; a mutant of the old rule
            // survived the filters of boolean-1 and arrangement-4 that lacked the tests of the order (hand mutants, review)
            string root = RepoRoot();
            Assert.NotNull(root);
            var filters = TestFilters(root);
            foreach (string part in new[] { "stryker-mesh-boolean-1", "stryker-mesh-boolean-7", "stryker-mesh-arrangement-1", "stryker-mesh-arrangement-4", "stryker-mesh-planar" })
                Assert.Contains("FullyQualifiedName~ExactBooleanInputOrderTests", Alternatives(filters[part]));
            // (SortPoints sits in the span of arrangement-1; its test is in a file of its own, as it does not compile against the base)
            Assert.Contains("FullyQualifiedName~ExactMeshArrangementSortPointsTests", Alternatives(filters["stryker-mesh-arrangement-1"]));
        }

        [Fact]
        public void Planar_ExactMeshBooleanTests_IsTheClassItself()
        {
            // the bare term matched the 11 classes named after it as well (as in the arrangement shards)
            string root = RepoRoot();
            Assert.NotNull(root);
            var terms = Alternatives(TestFilters(root)["stryker-mesh-planar"]).ToList();
            Assert.Contains("FullyQualifiedName~ExactMeshBooleanTests.", terms);
            Assert.DoesNotContain("FullyQualifiedName~ExactMeshBooleanTests", terms);
        }

        [Fact]
        public void RoundingParts_SharedTests_FewExtras()
        {
            // every part of the rounding shard runs the same tests; the coverage pass costs about 100-200 minutes per
            // part with them (README). rounding-7 (now rounding-8, since the split of D1) on the 19-term union of every rounding test (229 tests, 73 s instead
            // of 32 s) was still in its coverage pass after 262 minutes (master run 42567558219). Its span (set_vertex
            // to the end) adds the tests of the Exact Boolean 2.0 changes there: the tolerances of the largest
            // component and the ScaleDisparity guard (6913d092) and the exact flag cleared on a position write (4b94d093)
            string root = RepoRoot();
            Assert.NotNull(root);
            var filters = TestFilters(root);
            var shared = new HashSet<string>(Alternatives(filters["stryker-mesh-rounding-2"]));
            Assert.Equal(8, shared.Count);
            // (owner 2026-11-15, #843: the prefixes had grown the set to 339 tests, about 189 s, and every part timed out in
            // its coverage pass: ExactMeshBooleanTests is the class itself, not the open-winding classes named after it,
            // and the position search's tests, 10 s, run only where the search is, rounding-8)
            Assert.Contains("FullyQualifiedName~ExactMeshBooleanTests.", shared);
            Assert.Contains("FullyQualifiedName~MeshRoundingRepairTests&FullyQualifiedName!~MeshRoundingRepairTestsPositionSearch", shared);
            // (RoundingSerialWorkTests: per part only the cases of its code, a few seconds each: the per-triangle scans of
            // Apply and the range check, the tree's boxes, degenerate_triangles, remove_tiny_components)
            const string serialWork = "FullyQualifiedName~RoundingSerialWorkTests.";
            const string sliverStage = "FullyQualifiedName~ExactMeshImprintSliverStageTests";
            // (the evaluation limit of the final stage, StageMaxEvaluationsPerDefect, #1489: set in Apply, parts 1 and 10; the neutral contractions of the stage,
            // AcceptNeutralContractionsInStage: improves() in part 3, try_collapse in part 5, Apply's resets in part 10, the fields in part 1; derived from the changed lines of the PR against
            // the span of each part, part 4 holds none)
            const string stageLimit = "FullyQualifiedName~ExactMeshImprintSliverTests.StageEvaluationLimit";
            var searchTests = new[] {
                "FullyQualifiedName~RoundingExactPairsTests.SkippingSearch_SameAsFull_AndSkips&DisplayName!~FoldedCluster",
                "FullyQualifiedName~RoundingExactPairsTests.WithoutSharedPositionsTouch_NoSkip",
                "FullyQualifiedName~MeshRoundingRepairTestsPositionSearch",
                // (fix_degenerate: a cap is flipped before a contraction is tried; under a second)
                "FullyQualifiedName~RoundingCapFirstTests" };
            var extras = new Dictionary<string, string[]>() {
                // (the range check and for_triangles; Apply's finite check and anchors in rounding-10; the tree's boxes in
                // rounding-12)
                ["stryker-mesh-rounding-1"] = new[] { serialWork + "NotFiniteInOneTriangle", serialWork + "OutsideRangeInOneTriangle",
                    serialWork + "LargestMagnitudeInsideTheRange", serialWork + "NoPasses_OneBlock",
                    // (IsThinOrTiny, the input test of KeepWhenEmptied, #985)
                    "FullyQualifiedName~SafeRoundingLastComponentTests",
                    // (DescribeBlocker, the text of RoundingNotClean and the place of a defect, #1805)
                    "FullyQualifiedName~RoundingNotCleanMessageTests", "FullyQualifiedName~RoundingNotCleanMessageInternalTests",
                    // (RuleLockedEdges and the final stage where they follow a contraction, #1034: the lock tests in parts 1, 10 and 5)
                    sliverStage, stageLimit },
                ["stryker-mesh-rounding-10"] = new[] { serialWork + "NotFiniteInOneTriangle", serialWork + "Field_SerialEqualsParallel", sliverStage, stageLimit,
                    // (VolumeBefore / VolumeAfter, #1463: Apply's two sums and signed_volume are in this part's span)
                    "FullyQualifiedName~RoundingVolumeReportTests",
                    // (the place of a remaining defect and of a removed component at the end of Apply, #1805)
                    "FullyQualifiedName~RoundingNotCleanMessageTests", "FullyQualifiedName~RoundingNotCleanMessageInternalTests",
                    // (the pair budget's growth with the defects, RC4a)
                    "FullyQualifiedName~SafeRoundingBudgetTests" },
                ["stryker-mesh-rounding-5"] = new[] { sliverStage },
                // (ghost_list to drop: the checks of the check mode, check_bounds, check_ghosts and check_all_bounds, and
                // the references; gate run 44013112256; about 10 s, 9 s of them
                // Searches_IncrementalAfterEdits (Slow): the local run of the part took 47 minutes)
                ["stryker-mesh-rounding-4"] = new[] {
                    "FullyQualifiedName~MeshRoundingRepairFilterTests.FilterDecisions_AgreeWithExactTest",
                    "FullyQualifiedName~MeshRoundingRepairFilterTests.BoundaryPairs_FilterAgreesWithExactTest",
                    "FullyQualifiedName~MeshRoundingRepairIncrementalTests.SharedByIdOnly_SameResultChecked",
                    "FullyQualifiedName~MeshRoundingRepairIncrementalTests.Searches_IncrementalAfterEdits" },
                // (ulp to try_move: the separation of false contacts, try_separate, and the removal of contact vertices,
                // try_remove_vertex and runs3; gate run 44013112256; about 11 s with Searches_IncrementalAfterEdits: the local
                // run of the part took 80 minutes)
                ["stryker-mesh-rounding-7"] = new[] {
                    "FullyQualifiedName~ExactBooleanContactCountTests", "FullyQualifiedName~ExactBooleanRoundingContactsTests",
                    "FullyQualifiedName~MeshRoundingRepairIncrementalTests.SharedByIdOnly_SameResultChecked",
                    "FullyQualifiedName~MeshRoundingRepairIncrementalTests.Searches_IncrementalAfterEdits" },
                // (try_zip and try_strip: the survivors of the scheduled run 44217581261)
                ["stryker-mesh-rounding-13"] = new[] { "FullyQualifiedName~MeshRoundingRepairZipSurvivorTests" },
                ["stryker-mesh-rounding-12"] = new[] { serialWork + "IntersectionsAcrossBlocks", serialWork + "PiercingTriangleAtABlockBorder",
                    serialWork + "Field_Clean",
                    // (the separating axes in intersecting_pairs_all: the pairs they drop counted against all box pairs, the
                    // check of a dropped pair, the size limit; about 2 s)
                    "FullyQualifiedName~RoundingSeparatingAxesTests.ApartPairs_AreExactlyTheBoxPairsApartByTheAxesOfEitherTriangle",
                    "FullyQualifiedName~RoundingSeparatingAxesTests.CheckMode_EveryDroppedPairIsTestedExactly_CountsAreThoseWithoutTheAxes",
                    "FullyQualifiedName~RoundingSeparatingAxesTests.AboveTheSizeLimit_NoAxes_SameResult" },
                ["stryker-mesh-rounding-3"] = new[] { serialWork + "NoPasses_OneBlock", serialWork + "NoPasses_TinyDegenerate", serialWork + "Field_Clean",
                    // (pair_budget, RC4a)
                    "FullyQualifiedName~SafeRoundingBudgetTests", sliverStage },
                // (set_vertex to fix_intersection: the exact flag a position write clears, the position search; since #1716 in three parts, rounding-8
                // (set_vertex to the position search), rounding-14 (the position search to forget_failed_pairs) and rounding-15 (forget_failed_pairs to
                // fix_intersection: pair_removes_bad, search_pairs, search_corners), each with these tests: the old part did not finish in 350 minutes)
                ["stryker-mesh-rounding-8"] = searchTests,
                ["stryker-mesh-rounding-14"] = searchTests,
                ["stryker-mesh-rounding-15"] = searchTests,
                // (fix_intersection to the end: the tolerances of the largest component and the ScaleDisparity guard of
                // remove_tiny_components, and its component walk)
                ["stryker-mesh-rounding-9"] = new[] {
                    "FullyQualifiedName~ExactBooleanFarComponentTests",
                    "FullyQualifiedName~ExactBooleanScaleDisparityTests",
                    serialWork + "ConnectedComponents_SameOrder", serialWork + "Field_Clean", serialWork + "NoPasses_TinyDegenerate",
                    // (KeepWhenEmptied in remove_tiny_components, #985)
                    "FullyQualifiedName~SafeRoundingLastComponentTests",
                    // (the place of a component kept as thin, ScaleDisparity, #1805)
                    "FullyQualifiedName~RoundingNotCleanMessageTests", "FullyQualifiedName~RoundingNotCleanMessageInternalTests",
                    // (the numerically-zero-volume removal in remove_tiny_components, #1067, and its margin)
                    "FullyQualifiedName~SafeRoundingZeroVolumeSheetTests", "FullyQualifiedName~SafeRoundingZeroVolumeMarginTests" },
            };
            for (int i = 1; i <= 15; ++i) {
                string part = "stryker-mesh-rounding-" + i;
                var want = shared.Concat(extras.TryGetValue(part, out var e) ? e : new string[0]).OrderBy(x => x, StringComparer.Ordinal);
                Assert.Equal(want, Alternatives(filters[part]).OrderBy(x => x, StringComparer.Ordinal));
            }
        }

        // The UV parameterization shards (tests/mutation/README.md, "UV parameterization"): every file of parameterization/
        // is mutated by exactly one of them, so a new file cannot go unmeasured without this test failing.
        [Fact]
        public void UvShards_EveryParameterizationFileIsMutatedByExactlyOneShard()
        {
            string root = RepoRoot();
            Assert.NotNull(root);
            var mutated = new List<string>();
            foreach (string cfg in Directory.GetFiles(Path.Combine(root, "tests", "mutation"), "stryker-mesh-uv-*.json"))
                foreach (Match m in Regex.Matches(File.ReadAllText(cfg), @"""\*\*/(parameterization/[^""{}]+)"""))
                    mutated.Add(m.Groups[1].Value);
            var files = Directory.GetFiles(Path.Combine(root, "parameterization"), "*.cs")
                .Select(f => "parameterization/" + Path.GetFileName(f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(files, mutated.OrderBy(x => x, StringComparer.Ordinal));
        }

        // The UV shards share one test filter. The sweeps are left out on purpose: RobustnessSweepTests (1197 tests) and
        // SymmetryInvarianceTests (411) would run against every mutant they cover, and the CI runs them on their own.
        [Fact]
        public void UvShards_ShareOneTestFilter_WithoutTheSweeps()
        {
            string root = RepoRoot();
            Assert.NotNull(root);
            var filters = TestFilters(root).Where(kv => kv.Key.StartsWith("stryker-mesh-uv-", StringComparison.Ordinal)).ToList();
            Assert.Equal(7, filters.Count);
            Assert.Single(filters.Select(kv => kv.Value).Distinct());
            Assert.DoesNotContain("RobustnessSweepTests", filters[0].Value);
            Assert.DoesNotContain("SymmetryInvarianceTests", filters[0].Value);
        }
    }
}
