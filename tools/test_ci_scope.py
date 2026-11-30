"""Unit tests of tools/ci_scope.py (python3 -m unittest discover -s tools -p 'test_ci_scope.py')."""

import glob
import os
import re
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ci_scope as c  # noqa: E402

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


class CiWorkflow(unittest.TestCase):
    """Runner load (2026-11-13): the conditions of ci.yml that keep master and draft PRs cheap."""

    @classmethod
    def setUpClass(cls):
        with open(os.path.join(ROOT, ".github", "workflows", "ci.yml"), encoding="utf-8") as f:
            cls.text = f.read()

    def job(self, name):
        return re.search(r"\n  %s:\n(.*?)(?=\n  [a-z0-9-]+:\n|\Z)" % name, self.text, re.S).group(1)

    def test_master_runs_share_one_group_and_queue(self):
        # a group per SHA let every merge run to the end (20 runs piled up); cancelling master runs lost commits' results
        block = re.search(r"\nconcurrency:\n(.*?)\n\n", self.text, re.S).group(1)
        self.assertNotIn("github.sha", block)
        self.assertIn("github.event.pull_request.number || github.ref", block)
        self.assertIn("cancel-in-progress: ${{ github.event_name == 'pull_request' }}", block)

    def test_draft_gate_is_on_scope_and_everything_needs_it(self):
        header = self.job("scope").split("steps:")[0]
        self.assertRegex(header, r"(^|\n)    if: \(github.event_name != 'pull_request' \|\| github.event.pull_request.draft == false\) && ")
        # labeled starts the full stage (label full-ci, owner 2026-11-23); a labeled run of a ready PR is a complete run (scope runs,
        # so no job is skipped that ran before on the same head, except quick, which the full stage covers). No unlabeled: a run
        # without the label on a head that had a full run would replace its real checks by skipped ones
        self.assertRegex(self.text, r"pull_request:\n    types: \[opened, synchronize, reopened, ready_for_review, labeled\]\n")
        self.assertNotIn("unlabeled", re.search(r"pull_request:\n    types: (.*)\n", self.text).group(1))
        names = re.findall(r"\n  ([a-z0-9-]+):\n(?:    [^\n]*\n|\s*#[^\n]*\n)*?    (?:runs-on|name|needs|if):", self.text.split("\njobs:\n")[1])
        self.assertGreaterEqual(len(set(names)), 5)
        for name in set(names) - {"scope"}:
            self.assertRegex(self.job(name).split("steps:")[0], r"needs: (scope|\[scope)", name)

    def gate(self, event_name, draft=False, action="synchronize", label=None, labels=()):
        header = self.job("scope").split("steps:")[0]
        expr = re.search(r"^    if: (.*)$", header, re.M).group(1)

        class Ns:
            pass

        g = Ns()
        g.event_name = event_name
        g.event = Ns()
        g.event.pull_request = Ns()
        g.event.pull_request.draft = draft
        g.event.action = action
        g.event.label = Ns()
        g.event.label.name = label
        g.event.pull_request.labels = list(labels) + ([label] if label else [])
        py = expr.replace("&&", " and ").replace("||", " or ").replace("false", "False").replace("!(", " not (")
        py = py.replace("github.event.pull_request.labels.*.name", "github.event.pull_request.labels")
        return bool(eval(py, {"github": g, "contains": lambda seq, x: x in seq}))

    def test_gate_event_matrix(self):
        for ev in ("push", "workflow_dispatch"):
            self.assertTrue(self.gate(ev, draft=False))
        self.assertTrue(self.gate("pull_request", draft=False))
        self.assertFalse(self.gate("pull_request", draft=True))
        # (review of #1469) label events: full-ci starts the full stage, bugfix re-runs it; any other label runs nothing
        self.assertTrue(self.gate("pull_request", action="labeled", label="full-ci"))
        self.assertTrue(self.gate("pull_request", action="labeled", label="bugfix", labels=["full-ci"]))
        # bugfix without full-ci starts nothing: the later full-ci event runs the full stage with it (one run, not two)
        self.assertFalse(self.gate("pull_request", action="labeled", label="bugfix"))
        for other in ("mutation", "gate-change", "documentation"):
            self.assertFalse(self.gate("pull_request", action="labeled", label=other), other)

    def test_other_label_runs_do_not_cancel(self):
        # their run gets a group of its own (with its run id), so it cannot cancel the full matrix under way
        group = re.search(r"\n  group: (.*)\n", self.text).group(1)
        self.assertIn("github.event.action == 'labeled' && github.event.label.name != 'full-ci' && !(github.event.label.name == 'bugfix' "
                      "&& contains(github.event.pull_request.labels.*.name, 'full-ci')) && format('-label-{0}', github.run_id)", group)

    def test_skipped_runs_have_their_own_group(self):
        # the only skipped run is one of a draft; it must not cancel a real run of the PR (a ready PR run under way, then a draft push)
        group = re.search(r"\n  group: (.*)\n", self.text).group(1)
        self.assertIn("github.event.pull_request.draft && '-skipped'", group)

    def test_windows_jobs_skip_drafts_like_isolated(self):
        condition = "github.event_name != 'pull_request' || github.event.pull_request.draft == false"
        self.assertIn(condition, self.job("isolated").split("steps:")[0])
        header = self.job("netstandard").split("steps:")[0]
        self.assertIn("runs-on: windows-latest", header)
        self.assertRegex(header, r"\n    if: needs\.scope\.outputs\.full == 'true' && \(" + re.escape(condition) + r"\)\n")
        # its two shards (netstandard, netstandard-b) are the matrix of that one job
        self.assertIn("name: netstandard-b", header)


class NetstandardShards(unittest.TestCase):
    """The two net48 shards of the netstandard job: b is the exact complement of a (every test runs once)."""

    @classmethod
    def setUpClass(cls):
        with open(os.path.join(ROOT, ".github", "workflows", "ci.yml"), encoding="utf-8") as f:
            text = f.read()
        cls.a = re.search(r"shard: a\r?\n\s+filter: (.*?)\r?\n", text).group(1)
        cls.b = re.search(r"shard: b\r?\n\s+filter: (.*?)\r?\n", text).group(1)

    def test_b_is_the_complement_of_a(self):
        self.assertRegex(self.a, r"^\(FullyQualifiedName~\w+(\|FullyQualifiedName~\w+)*\)$")
        self.assertRegex(self.b, r"^\(FullyQualifiedName!~\w+(&FullyQualifiedName!~\w+)*\)$")
        in_a = re.findall(r"FullyQualifiedName~(\w+)", self.a)
        in_b = re.findall(r"FullyQualifiedName!~(\w+)", self.b)
        self.assertEqual(in_a, in_b)
        self.assertEqual(len(in_a), len(set(in_a)), "a substring is listed twice")

    def test_every_test_name_is_in_exactly_one_shard(self):
        subs_a = re.findall(r"FullyQualifiedName~(\w+)", self.a)
        subs_b = re.findall(r"FullyQualifiedName!~(\w+)", self.b)
        for name in ("g3.Tests.QualityMesh2Tests.A", "g3.Tests.ScenarioS2BooleanChainTests.A", "g3.Tests.OtherTests.A"):
            in_a = any(s in name for s in subs_a)
            in_b = all(s not in name for s in subs_b)
            self.assertNotEqual(in_a, in_b, name)


class TwoStageWorkflow(unittest.TestCase):
    """Owner 2026-11-23 (runner load): quick stage on every event of a ready PR, the full matrix only with the label full-ci, the
    commit status full-ci as the merge gate, and batched master runs instead of one per merge."""

    @classmethod
    def setUpClass(cls):
        with open(os.path.join(ROOT, ".github", "workflows", "ci.yml"), encoding="utf-8") as f:
            cls.text = f.read()
        cls.on = cls.text.split("\njobs:\n")[0]

    def job(self, name):
        return re.search(r"\n  %s:\n(.*?)(?=\n  [a-z0-9-]+:\n|\Z)" % name, self.text, re.S).group(1)

    def header(self, name):
        return self.job(name).split("steps:")[0]

    def test_full_stage_jobs_need_the_full_output(self):
        for name in ("linux", "isolated", "time-rule", "netstandard", "windows-net10", "tier-rule"):
            self.assertIn("needs.scope.outputs.full == 'true'", self.header(name), name)
        # (the tier rule is a merge-gate check: in ci.yml, so the status covers it; tier-rule.yml has no pull_request trigger; the
        # Markdown it reads, docs/OPERATIONS.md and docs/guides, is in the paths of ci.yml: DocsOnly)
        with open(os.path.join(ROOT, ".github", "workflows", "tier-rule.yml"), encoding="utf-8") as f:
            self.assertNotIn("pull_request", f.read().split("\njobs:")[0].replace("# (pull requests", ""))

    def test_quick_runs_on_a_pr_exactly_when_the_full_stage_does_not(self):
        h = self.header("quick")
        self.assertRegex(h, r"\n    if: github\.event_name == 'pull_request' && needs\.scope\.outputs\.full != 'true'\n")
        q = self.job("quick")
        self.assertIn("dotnet build geometry3Sharp_netstandard.csproj -c Release\n", q)     # both target frameworks
        self.assertIn("dotnet build tests/geometry3Sharp.Tests -c Release -f net10.0", q)
        self.assertIn("tools/ci_scope.py --quick", q)
        self.assertIn('--filter "$(cat filter.txt)"', q)
        self.assertIn("timeout-minutes: 20", h)

    def test_the_full_output_comes_from_the_label_the_batch_or_always(self):
        step = self.job("scope").split("- id: full")[1]
        self.assertIn("FULL_LABEL: ${{ contains(github.event.pull_request.labels.*.name, 'full-ci') }}", step)
        self.assertIn('echo "full=$FULL_LABEL"', step)
        self.assertIn("schedule)\n              python3 tools/master_batch.py", step)
        self.assertIn('*)\n              echo "full=true"', step)
        self.assertIn("full: ${{ steps.full.outputs.full }}", self.header("scope"))

    def test_master_is_batched(self):
        push = self.on.split("  push:\n")[1].split("\n  pull_request:")[0]
        self.assertNotIn("branches", push)           # no run per merge
        self.assertIn("tags: ['**']", push)
        self.assertRegex(self.on, r"\n  schedule:\n    - cron: '\d+ \*/2 \* \* \*'")
        self.assertIn("workflow_dispatch:", self.on)
        self.assertIn("actions: read", self.header("scope"))

    def test_the_status_is_the_merge_gate(self):
        h = self.header("full-ci-status")
        self.assertIn("needs: [scope, linux, isolated, time-rule, netstandard, windows-net10, tier-rule, new-tests-on-base, determinism]", h)
        # (review: a cancelled run posts nothing, so it cannot race the newer run's status)
        self.assertIn("if: ${{ !cancelled() && ", h)
        self.assertNotIn("always()", h)
        self.assertIn("statuses: write", h)
        body = self.job("full-ci-status")
        self.assertIn("context=full-ci", body)
        self.assertIn('SHA: ${{ github.event.pull_request.head.sha }}', body)
        # pending without the label; success only from linux and netstandard passed
        self.assertIn('if [ "$FULL" != true ]; then\n            state=pending', body)
        self.assertIn('[ "$LINUX" = success ] && [ "$NETSTANDARD" = success ] && [ "$WINDOWS_NET10" = success ] && [ "$TIER_RULE" = success ] && [ "$NEW_TESTS" = success ]', body)
        self.assertIn("WINDOWS_NET10: ${{ needs.windows-net10.result }}", h)
        self.assertIn('ok "$DETERMINISM"', body)

    def test_the_windows_net10_leg(self):
        # (owner 2026-11-27, #1713) a full-stage job on Windows like netstandard (not on a draft), steps only with library tests in
        # scope, the selection of tools/ci_scope.py --platform (the quick selection plus the fixed set), without Slow and Nightly
        h = self.header("windows-net10")
        self.assertIn("runs-on: windows-latest", h)
        self.assertRegex(h, r"\n    if: needs\.scope\.outputs\.full == 'true' && \(github\.event_name != 'pull_request' \|\| github\.event\.pull_request\.draft == false\)\n")
        self.assertIn("timeout-minutes: 30", h)
        body = self.job("windows-net10")
        for step in body.split("\n      - ")[1:]:
            if "upload-artifact" not in step:
                self.assertIn("if: needs.scope.outputs.library == 'true'", step, step[:60])
        self.assertIn("dotnet build tests/geometry3Sharp.Tests -c Release -f net10.0", body)
        self.assertIn("tools/ci_scope.py --platform", body)
        self.assertIn("dotnet test tests/geometry3Sharp.Tests -c Release -f net10.0 --no-build", body)
        self.assertIn('--filter "$(cat filter.txt)"', body)

    def test_new_tests_on_base_and_determinism_are_jobs_of_the_full_stage(self):
        # (review of #1469: they were in the merge rule but not in the status; reusable workflows in the PR's context now)
        for name, extra in (("new-tests-on-base", ""), ("determinism", " && needs.scope.outputs.determinism == 'true'")):
            h = self.job(name)
            self.assertIn("uses: ./.github/workflows/%s.yml" % name, h)
            self.assertIn("if: github.event_name == 'pull_request' && needs.scope.outputs.full == 'true'" + extra + "\n", h)
            with open(os.path.join(ROOT, ".github", "workflows", name + ".yml"), encoding="utf-8") as f:
                on = f.read().split("\njobs:")[0]
            self.assertIn("workflow_call:", on, name)
            self.assertNotIn("pull_request:", on, name)        # no run of its own on a PR (it would not be in the gate)
        self.assertIn("determinism: ${{ steps.scope.outputs.determinism }}", self.header("scope"))

    def test_the_status_goes_pending_when_the_full_stage_starts(self):
        # (re-review N1: a bugfix re-run on a green head must not show the old green while it runs)
        scope = self.job("scope")
        self.assertIn("statuses: write", self.header("scope"))
        step = scope.split("- name: The status full-ci is pending while the full stage runs")[1]
        self.assertIn("if: github.event_name == 'pull_request' && steps.full.outputs.full == 'true'", step)
        self.assertIn("-f state=pending -f context=full-ci", step)
        self.assertIn("SHA: ${{ github.event.pull_request.head.sha }}", step)
        # it comes after the step that decides `full`
        self.assertLess(scope.index("- id: full"), scope.index("The status full-ci is pending"))

    def test_the_suites_of_a_batch_come_from_master_batch(self):
        h = self.header("scope")
        for k in ("library", "g3cli", "ps1"):
            self.assertIn("%s: ${{ steps.full.outputs.%s || steps.scope.outputs.%s }}" % (k, k, k), h)


class DocsOnly(unittest.TestCase):
    """A PR of Markdown only never runs ci.yml (its paths), so docs.yml posts the merge gate `full-ci` for it (review: without that
    such a PR would wait forever for a required `full-ci`)."""

    def test_docs_only(self):
        self.assertTrue(c.docs_only(["docs/a.md", "README.md"]))
        self.assertFalse(c.docs_only(["docs/a.md", "tools/check_docs.py"]))
        self.assertFalse(c.docs_only(["docs/design/FIXED_WIDTH_EXACT_POINTS.md"]))
        self.assertFalse(c.docs_only([]))

    def test_the_exceptions_are_those_of_ci_yml(self):
        with open(os.path.join(ROOT, ".github", "workflows", "ci.yml"), encoding="utf-8") as f:
            text = f.read()
        paths = re.search(r"\n  pull_request:\n(?:    [^\n]*\n)*?    paths: \[(.*)\]\n", text).group(1)
        items = [x.strip().strip("'") for x in paths.split(",")]
        self.assertEqual(["**", "!**/*.md"], items[:2])
        self.assertEqual(sorted(c.CI_MARKDOWN), sorted(items[2:]))

    def test_markdown_that_tests_or_the_tier_rule_read_is_not_docs_only(self):
        # (review of #1469: these got a docs-only green full-ci although a test or the tier rule reads them)
        for p in ("docs/OPERATIONS.md", "docs/ROBUSTNESS_SWEEP.md", "docs/design/EXACT_FALLBACK_MONOMIALS.md",
                  "docs/design/INDIRECT_PREDICATES.md", "docs/design/MESHING2D_GOLDEN_FORMAT.md", "docs/design/MESHING2D_CATALOGUE.md",
                  "docs/guides/boolean.md", "docs/guides/sub/x.md"):
            self.assertFalse(c.docs_only([p]), p)
            self.assertFalse(c.docs_only(["docs/x.md", p]), p)
        # every Markdown file of SHARED is CI Markdown (the list is derived from it)
        for s_ in c.SHARED:
            if s_.endswith(".md"):
                self.assertTrue(c.is_ci_markdown(s_), s_)

    def test_determinism_scope(self):
        self.assertTrue(c.scope(["tools/DeterminismHarness/Program.cs"])["determinism"])
        self.assertTrue(c.scope(["docs/examples/Ex.cs"])["determinism"])
        self.assertFalse(c.scope(["math/Vector3d.cs"])["determinism"])

    def test_docs_yml_posts_the_gate_only_for_docs_only_prs(self):
        with open(os.path.join(ROOT, ".github", "workflows", "docs.yml"), encoding="utf-8") as f:
            text = f.read()
        self.assertIn("statuses: write", text)
        self.assertIn("tools/ci_scope.py --docs-only", text)
        self.assertIn("context=full-ci", text)
        self.assertIn("steps.docs_only.outputs.docs_only == 'true'", text)
        # (review nit: a failed docs check posts failure, not a pending status)
        self.assertIn("OUTCOME: ${{ steps.check.outcome }}", text)
        self.assertIn('else state=failure', text)


class Quick(unittest.TestCase):
    """tools/ci_scope.py --quick: the net10.0 test classes of the changed areas."""

    def setUp(self):
        import tempfile
        self.root = tempfile.mkdtemp()
        self.addCleanup(__import__("shutil").rmtree, self.root)

    def write(self, path, text):
        full = os.path.join(self.root, path)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8") as f:
            f.write(text)

    def case(self, cls, uses=""):
        return "namespace g3.Tests {\n public class %s {\n  [Fact] public void A() { %s }\n }\n}\n" % (cls, uses)

    def quick(self, *paths):
        return c.quick_tests(paths, root=self.root)

    def test_a_changed_test_file_runs_its_classes(self):
        self.write(c.TEST_DIR + "FooTests.cs", self.case("FooTests") + "class Helper {}\n")
        r = self.quick(c.TEST_DIR + "FooTests.cs")
        self.assertIn("FooTests", r["classes"])
        self.assertNotIn("Helper", r["classes"])
        self.assertFalse(r["broad"])
        self.assertTrue(set(c.SMOKE) <= set(r["classes"]))

    def test_a_partial_class_file_gives_its_class(self):
        self.write(c.TEST_DIR + "FooTestsExtra.cs", "// class NotThis\n" + self.case("FooTestsExtra"))
        self.assertIn("FooTestsExtra", self.quick(c.TEST_DIR + "FooTestsExtra.cs")["classes"])
        self.assertNotIn("NotThis", self.quick(c.TEST_DIR + "FooTestsExtra.cs")["classes"])

    def test_a_library_file_runs_the_tests_that_use_its_types(self):
        self.write("mesh_ops/Widget.cs", "namespace g3 {\n public class Widget {\n  class Before {}\n }\n}\n")
        self.write(c.TEST_DIR + "WidgetTests.cs", self.case("WidgetTests", "new Widget();"))
        self.write(c.TEST_DIR + "OtherTests.cs", self.case("OtherTests", "Widget w;"))
        self.write(c.TEST_DIR + "UnrelatedTests.cs", self.case("UnrelatedTests", "Before b; Widgets x;"))
        r = self.quick("mesh_ops/Widget.cs")
        self.assertIn("WidgetTests", r["classes"])
        self.assertIn("OtherTests", r["classes"])
        self.assertNotIn("UnrelatedTests", r["classes"])      # (a nested type and a longer word do not count)
        self.assertFalse(r["broad"])

    def test_a_demo_file_runs_no_library_tests(self):
        # demos/G3Demos/Demos/Core.cs declares eg `public static class Shapes` and `class MeshCheck`; before demos/ was a tool
        # directory its types were matched against the tests (about 13 unrelated classes for a demos-only change)
        self.write("demos/G3Demos/Demos/Core.cs", "namespace G3Demos.Demos {\n public static class Shapes { }\n}\n")
        self.write(c.TEST_DIR + "ShapesTests.cs", self.case("ShapesTests", "Shapes.X();"))
        r = self.quick("demos/G3Demos/Demos/Core.cs")
        self.assertNotIn("ShapesTests", r["classes"])
        self.assertFalse(r["broad"])

    def test_a_partial_library_file_counts_for_its_class(self):
        self.write("mesh_ops/WidgetIncremental.cs", "namespace g3 { public partial class Widget { } }\n")
        self.write(c.TEST_DIR + "OtherTests.cs", self.case("OtherTests", "Widget w;"))
        self.assertIn("OtherTests", self.quick("mesh_ops/WidgetIncremental.cs")["classes"])

    def test_a_widely_used_type_is_broad(self):
        self.write("math/Vector.cs", "namespace g3 { public struct Vector { } }\n")
        for i in range(c.MAX_CLASSES + 1):
            self.write(c.TEST_DIR + "Use%dTests.cs" % i, self.case("Use%dTests" % i, "Vector v;"))
        self.write(c.TEST_DIR + "VectorTests.cs", self.case("VectorTests", "Vector v;"))
        r = self.quick("math/Vector.cs")
        self.assertTrue(r["broad"])
        self.assertEqual(sorted(set(c.SMOKE) | {"VectorTests"}), r["classes"])
        self.assertIn("Broad change: smoke set only", c.quick_summary(r))

    def test_harness_build_settings_and_data_are_broad(self):
        for p in (c.TEST_DIR + "Harness/Oracle.cs", "geometry3Sharp_netstandard.csproj", "BannedSymbols.txt",
                  c.TEST_DIR + "geometry3Sharp.Tests.csproj"):
            r = self.quick(p)
            self.assertTrue(r["broad"], p)
            self.assertEqual(sorted(c.SMOKE), r["classes"], p)

    def test_tools_docs_and_other_projects_run_no_test(self):
        for p in ("tools/a.py", "docs/x.md", "benchmarks/B/Program.cs", "tests/g3cli.Tests/A.cs", "addons/geometry3Sharp.Clipper2/X.cs"):
            r = self.quick(p)
            self.assertEqual([], r["classes"], p)
            self.assertFalse(r["broad"], p)
        self.assertEqual("", c.quick_filter([]))

    def test_files_the_tests_read_and_doc_examples(self):
        self.assertIn("DocExamplesTests", self.quick("docs/OPERATIONS.md")["classes"])
        self.assertIn("DocExamplesTests", self.quick("docs/examples/Ex.cs")["classes"])
        self.assertIn("RobustnessSweepTests", self.quick("docs/ROBUSTNESS_SWEEP.md")["classes"])

    def test_a_deleted_file_is_left_to_the_build(self):
        r = self.quick("mesh_ops/Gone.cs")
        self.assertFalse(r["broad"])
        self.assertEqual(sorted(c.SMOKE), r["classes"])

    def test_the_filter(self):
        f = c.quick_filter(["BTests", "ATests"])
        self.assertEqual("(FullyQualifiedName~.ATests.|FullyQualifiedName~+ATests.|FullyQualifiedName~.BTests.|FullyQualifiedName~+BTests.)"
                         "&Category!=Slow&Category!=Nightly", f)
        # (a class of the global namespace has the FullyQualifiedName `C.M`)
        self.assertEqual("(FullyQualifiedName~GTests.)&Category!=Slow&Category!=Nightly", c.quick_filter(["GTests"], ["GTests"]))

    def test_the_platform_filter(self):
        # the fixed set always, as class-name prefixes, plus the quick classes; never empty; without Slow and Nightly
        fixed = "FullyQualifiedName~.Quad|FullyQualifiedName~.CrossField|FullyQualifiedName~.PureQuad|" \
                "FullyQualifiedName~.QuadFixtureInput|FullyQualifiedName~.CoreMath"
        self.assertEqual("(" + fixed + ")&Category!=Slow&Category!=Nightly", c.platform_filter())
        self.assertEqual("(" + fixed + "|FullyQualifiedName~.ATests.|FullyQualifiedName~+ATests.)&Category!=Slow&Category!=Nightly", c.platform_filter(["ATests"]))
        # each prefix names existing test classes (a renamed class would silently drop out of the leg)
        names = {t for f in c.test_files(ROOT) for t in c.test_classes_of(c._read(ROOT, f))}
        for p in c.PLATFORM_PREFIXES:
            self.assertTrue(any(n.startswith(p) for n in names), p)

    def test_a_class_without_a_namespace_is_marked_global(self):
        self.write(c.TEST_DIR + "Spatial/GTests.cs", "using Xunit;\npublic class GTests {\n [Fact] public void A() {}\n}\n")
        self.write(c.TEST_DIR + "NTests.cs", self.case("NTests"))
        r = self.quick(c.TEST_DIR + "Spatial/GTests.cs", c.TEST_DIR + "NTests.cs")
        self.assertEqual(["GTests"], r["global"])
        self.assertIn("GTests", r["classes"])
        real = c.quick_tests([c.TEST_DIR + "Spatial/NtsQuadtreeComparisonTests.cs"])
        self.assertIn("NtsQuadtreeComparisonTests", real["global"])

    def test_the_smoke_classes_exist_and_are_not_slow(self):
        files = c.test_files(ROOT)
        for cls in c.SMOKE:
            hits = [f for f in files if cls in c.test_classes_of(open(os.path.join(ROOT, f), encoding="utf-8").read())]
            self.assertTrue(hits, cls)
            for f in hits:
                self.assertNotIn('"Slow"', open(os.path.join(ROOT, f), encoding="utf-8").read(), cls)

    def test_on_the_real_tree(self):
        r = c.quick_tests(["mesh_ops/MeshRoundingRepair.cs"])
        self.assertIn("MeshRoundingRepairTests", r["classes"])
        self.assertLessEqual(len(r["classes"]), c.MAX_CLASSES + len(c.SMOKE) + 20)

    def test_cli(self):
        import subprocess
        out = subprocess.run([sys.executable, os.path.join(ROOT, "tools", "ci_scope.py"), "--quick"], input="tools/a.py\n",
                             capture_output=True, text=True, check=True).stdout.splitlines()
        self.assertEqual(["filter=", "broad=false"], out)


class Scope(unittest.TestCase):
    def test_library_and_tests_run_everything(self):
        for p in ("math/Vector2d.cs", "tests/geometry3Sharp.Tests/FooTests.cs", ".github/workflows/ci.yml",
                  "geometry3Sharp_netstandard.csproj", "BannedSymbols.txt", "addons/geometry3Sharp.Clipper2/X.cs",
                  "tests/g3cli.Tests/A.cs", "docs/design/FIXED_WIDTH_EXACT_POINTS.md", "docs/examples/Ex.cs",
                  "docs/OPERATIONS.md", "docs/ROBUSTNESS_SWEEP.md", "docs/design/DETERMINISM_PROOF.md"):
            self.assertTrue(c.scope([p])["library"], p)

    def test_tools_benchmarks_docs_only(self):
        for p in ("tools/new_tests_on_base.py", "tools/ReaderFuzzPilot/a.py", "benchmarks/MeshRepairBenchmark/x.py",
                  "benchmarks/TerrainBenchmark/Program.cs", "docs/design/OTHER.md", "tools/g3cli/Program.cs",
                  "tools/PredicateCompiler/Program.cs", "benchmarks/Meshing2Benchmark/Program.cs"):
            self.assertFalse(c.scope([p])["library"], p)

    def test_the_pages_workflow_is_not_library(self):
        # the Pages deploy of the demos builds and checks the demos only; every other workflow still counts as library
        self.assertFalse(c.scope([".github/workflows/pages.yml"])["library"])
        self.assertTrue(c.scope([".github/workflows/pages.yml", ".github/workflows/ci.yml"])["library"])
        self.assertTrue(c.scope([".github/workflows/docs.yml"])["library"])

    def test_the_remesh_quality_workflow_is_not_library(self):
        # the manual Thingi10K remesh benchmark runs the benchmark only, no library test
        self.assertFalse(c.scope([".github/workflows/remesh-quality.yml"])["library"])
        self.assertTrue(c.scope([".github/workflows/remesh-quality.yml", "mesh/Remesher.cs"])["library"])

    def test_demos_are_not_library(self):
        # the browser demos (demos/G3Demos) only reference the library: a change there runs no library suite, and the quick
        # stage does not map its file names (eg Demos/Core.cs) to test classes
        for p in ("demos/G3Demos/Demos/Core.cs", "demos/G3Demos/Pages/DemoPage.razor", "demos/G3Demos/wwwroot/index.html",
                  "demos/G3Demos/G3Demos.csproj", "demos/G3Demos/e2e/cases.json"):
            self.assertFalse(c.scope([p])["library"], p)

    def test_shared_files_count_as_library(self):
        for p in ("benchmarks/QuadtreeBenchmark/Q.cs", "benchmarks/Meshing2Benchmark/Oracle/O.cs",
                  "benchmarks/Meshing2Benchmark/golden/m3.json", "tools/analyzers/G3ExactCodeAnalyzers/A.cs",
                  "tools/PredicateCompiler/Compiler.cs", "tools/g3cli/TrianglePolyFormat.cs"):
            self.assertTrue(c.scope([p])["library"], p)

    def test_one_library_file_among_tools_runs_everything(self):
        self.assertTrue(c.scope(["tools/a.py", "math/Vector2d.cs", "docs/x.md"])["library"])

    def test_g3cli_and_ps1(self):
        r = c.scope(["tools/g3cli/Program.cs"])
        self.assertEqual((r["library"], r["g3cli"], r["ps1"]), (False, True, False))
        r = c.scope(["benchmarks/MeshRepairBenchmark/test_validity_reporting.ps1"])
        self.assertEqual((r["library"], r["g3cli"], r["ps1"]), (False, False, True))
        for path in ("benchmarks/net48-compare/run.ps1", "benchmarks/BooleanComparison/Profile.cs", "benchmarks/SmallInputWrapBenchmark/Program.cs"):
            r = c.scope([path])
            self.assertEqual((r["library"], r["g3cli"], r["ps1"]), (False, False, True), path)
        r = c.scope(["tools/new_tests_on_base.py"])
        self.assertEqual((r["library"], r["g3cli"], r["ps1"]), (False, False, False))

    def test_empty_change_list_is_not_a_library_change(self):
        self.assertFalse(c.scope([])["library"])


class SharedListIsComplete(unittest.TestCase):
    """Every file a test project or the library project includes from tools/, benchmarks/ or docs/ is on the list."""

    def test_included_paths_are_shared(self):
        # (tests/g3cli.Tests includes tools/g3cli: its tests run when that changes, the g3cli output)
        projects = [p for p in glob.glob(os.path.join(ROOT, "tests", "*", "*.csproj")) if "g3cli.Tests" not in p]
        projects.append(os.path.join(ROOT, "geometry3Sharp_netstandard.csproj"))
        problems = []
        for proj in projects:
            base = os.path.dirname(proj)
            text = open(proj, encoding="utf-8").read()
            for m in re.finditer(r'(?:Include|Update)="([^"]+)"', text):
                inc = m.group(1).replace("\\", "/")
                if "%(" in inc and "*" not in inc:
                    continue
                full = os.path.normpath(os.path.join(base, inc.split("*")[0]))
                rel = os.path.relpath(full, ROOT).replace("\\", "/")
                if not rel.startswith(c.TOOL_DIRS):
                    continue
                probe = rel if not inc.endswith("*.cs") and "*" not in inc else rel.rstrip("/") + "/probe"
                if inc.split("*")[0].endswith("/") or "*" in inc:
                    probe = rel.rstrip("/") + "/probe"
                if not c.affects_library_tests(probe):
                    problems.append(f"{os.path.relpath(proj, ROOT)}: {inc}")
        self.assertEqual(problems, [], "add these to SHARED in tools/ci_scope.py")


if __name__ == "__main__":
    unittest.main()
