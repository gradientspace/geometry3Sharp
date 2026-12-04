# Working on geometry3Sharp

How we work with agents (tiers, task brief, review): [docs/AGENT_WORKFLOW.md](docs/AGENT_WORKFLOW.md).
Direction, phases and open items: [docs/ROADMAP.md](docs/ROADMAP.md) (an index; details in `docs/roadmap/`). Sources of ported or implemented
methods: [docs/SOURCES.md](docs/SOURCES.md). Test strategy: [docs/QA.md](docs/QA.md), local
setup (SDK install): [docs/QA.md#5-local-setup](docs/QA.md#5-local-setup).

## Rules

- Everything is in English: answers to the user, messages between sessions, code, comments, commit messages, PRs and docs.
- Times for the user are given in the Europe/Berlin time zone (CET / CEST), not in UTC, eg "08:40 (Berlin)".
- Every change comes with tests, if possible ones that fail on the old code. Check them with mutations
  (break the change, the tests must fail). CI runs the test methods a PR adds against the base branch's library and
  reports which fail there (`New tests on base`, `tools/new_tests_on_base.py`); with the label `bugfix` at least one
  must fail.
- A new or changed operation also gets: an invariance test over `Similarity.All()`
  (`tests/geometry3Sharp.Tests/Harness/Invariance.cs`; the 2^k scales must give the same result bit for bit),
  a reuse test (compute twice on one instance) if it has `Compute()`, and a determinism test (parallel equals
  serial, repeated runs) if it has a parallel path. Tests of a success path check the result (closed,
  manifold, finite, eg `MeshRobustRepair.NotCleanReason`), not only the status.
- Test time (owner 2026-11-09): a test takes at most 5 s (CI re-runs the tests tagged `Slow` and those on `SLOW_BACKLOG.txt` alone and judges them
  on that time; every other test is judged on its duration in the full CI run's trx, linux net10.0; owner 2026-11-12). A test or a library operation on one input above 20 s in
  any run, the full run included, is a potential defect and gets an issue with a diagnosis.
  Exceptions up to 10 s carry the `Slow` trait and a one-line reason in the test; nothing above 10 s. A check that
  needs more (a corpus, a soak or long determinism run) is made cheaper with the same power (smaller procedural
  inputs, shared work, split cases; a mutant the old test kills must still be killed) or moves to a benchmark or a
  scheduled job. The scheduled tier is `[Trait("Category", "Nightly")]` (`.github/workflows/nightly.yml`, daily on master and
  on demand; PR and master CI exclude it): only for a check whose run is the check and takes more than 10 s, with the
  reason in the test (eg the exact reference path of the 2D mesher oracle); it must still finish in the job's time budget.
- A new reader or input format is added to `ReaderFuzzTests`.
- Licenses: implement from papers; port only from MIT / Apache / BSD sources, never from GPL code (CGAL,
  parts of TetWild). List the sources in `docs/SOURCES.md`.
- Do not commit mesh files (Thingi10K and other test meshes have their own licenses); generate test meshes
  procedurally.
- Stay API compatible with upstream 1.0.324. Enforced: `dotnet pack` validates the API against the 1.0.324
  package and fails on a break; an intentional break goes into `CompatibilitySuppressions.xml`, justified in the PR.
- In the exact code (`math/Exact*`, `math/AdaptivePredicates.cs`, `mesh_ops/ExactMesh*` and the exact files they call,
  listed in `.editorconfig`) FMA, `float` and parallel loops are build errors (`BannedSymbols.txt`, analyzers
  G3E0001-3). A new parallel loop there needs a review (no floating-point reduction across threads) and an entry in
  `core/ExactCodeAllowList.cs`.

## Cost controls

Binding for every session: [AGENT_WORKFLOW.md](docs/AGENT_WORKFLOW.md) section 8 (budget rules, messaging, runner
sessions, milestone mutation runs).

## Before every push

Docs-only changes (only `*.md` files) run `python3 tools/check_docs.py` locally and trigger the fast `.github/workflows/docs.yml` check in CI; the full library CI (`.github/workflows/ci.yml`) skips them. Exceptions: `docs/design/FIXED_WIDTH_EXACT_POINTS.md`, whose bound table
`GeneratedPredicatesTests` checks against the generator, runs CI and the generator tests; `docs/design/DETERMINISM_PROOF.md`,
whose stage 0 ledger `DeterminismScopeAnalyzerTests` checks against `DeterministicApis.txt`, runs CI and those tests; and so does all
other Markdown that a test or the tier rule reads (`tools/ci_scope.py` `CI_MARKDOWN`: the `.md` entries of `SHARED`, eg
`docs/OPERATIONS.md`, and `docs/guides/**`). A change to existing library code, including code in `docs/examples`, runs
the full list. A change to tools, tests or new files only runs the filtered tests of the changed areas, the builds of
all targets (net10.0, netstandard2.0, the net48 test projects) and `dotnet pack` (API validation); GitHub CI runs the
rest. One PR per feature, as clean commits, not stacked sub-step PRs; hand-applied mutants for exact
code (Stryker only at milestones, below); an upper-bound check before any performance spike; and before designing an
optimization or algorithm, a search of the library for existing building blocks and a literature check
([AGENT_WORKFLOW.md](docs/AGENT_WORKFLOW.md) sections 2, 3 and 8); and a short prior-art check before options go to the owner
or when a finding hits a fundamental limit (section 2).

Run the steps of `.github/workflows/ci.yml` locally:

```
dotnet test tests/geometry3Sharp.Tests -c Release
dotnet test tests/g3cli.Tests -c Release
dotnet pack geometry3Sharp_netstandard.csproj -c Release -o <dir> -p:Version=1.0.0-ci.1
dotnet run --project tests/PackageSmokeTest -c Release -p:G3PackageVersion=1.0.0-ci.1 -p:G3PackageSource=<dir> -- <dir>/geometry3Sharp.1.0.0-ci.1.nupkg
dotnet build tests/geometry3Sharp.Tests -c Release -f net48 -p:TestNet48=true
dotnet test tests/geometry3Sharp.Clipper2.Tests -c Release
dotnet pack addons/geometry3Sharp.Clipper2/geometry3Sharp.Clipper2.csproj -c Release -o <dir> -p:Version=1.0.0-ci.1
dotnet run --project tests/Clipper2PackageSmokeTest -c Release -p:G3PackageVersion=1.0.0-ci.1 -p:G3PackageSource=<dir> -- <dir>/geometry3Sharp.Clipper2.1.0.0-ci.1.nupkg
dotnet build tests/geometry3Sharp.Clipper2.Tests -c Release -f net48 -p:TestNet48=true
dotnet build benchmarks/<each>/<each>.csproj -c Release
dotnet build tools/PredicateCompiler -c Release
```

A change to a csproj, `tools/` or `docs/design` also runs the fast Python tool tests of the `linux` job (a test-project include that
is missing from `SHARED` in `tools/ci_scope.py` fails there):

```
python3 -m unittest discover -s tools -p 'test_ci_scope.py'
python3 -m unittest discover -s tools -p 'test_trx_durations.py'
python3 -m unittest discover -s tools -p 'test_changed_line_coverage.py'
python3 -m unittest discover -s tools -p 'test_gate_check.py'
python3 -m unittest discover -s tools -p 'test_review_triggers.py'
python3 -m unittest discover -s tools -p 'test_check_docs.py'
python3 -m unittest discover -s tools -p 'test_master_batch.py'
python3 tools/check_docs.py
```

Where documentation changes go (enforced by `tools/check_docs.py` — avoid growing monolith files or dumping ad-hoc files into `docs/` root):
- User-facing operation docs & contracts: `docs/guides/<topic>.md` (+ link in `docs/OPERATIONS.md`, compiled example in `docs/examples/`). Keep table rows `<= 500` chars; put details in subsections.
- CLI / MCP commands: `tools/g3cli/docs/<domain>.md` (+ one-line index row in `tools/g3cli/README.md`).
- Design specs & studies: `docs/design/<NAME>.md` (+ entry in `docs/design/README.md`).
- Academic papers & third-party licenses: matching domain file in `docs/sources/<domain>.md` (+ entry in `docs/sources/README.md`).
- QA policy & test-tier rules: matching page in `docs/qa/<topic>.md` (+ entry in `docs/qa/README.md`).
- Performance baselines, research notes, and historical audits: `docs/perf/`, `docs/research/`, and `docs/archive/` (+ entry in their `README.md`).
- Open topics & status tracking: `docs/OPEN_TOPICS.md` and `docs/roadmap/<domain>.md`.

A new mutated file or Stryker config also needs its entry in the `paths` of `.github/workflows/mutation.yml` (test files are
not trigger paths; a PR runs it only under the label `mutation`, owner 2026-12-03); the `changes` job of that workflow checks it (run from
`tests/mutation`):

```
python3 test_select_shards.py && python3 test_baseline.py && python3 test_incremental.py && python3 test_suggest_split.py
```

Push discipline (owner 2026-11-15, runner load: most CI runs were cancelled by the next push): push once per finished step,
after the local checks; collect review fixes into one push; do not push while the PR's CI runs, unless the push fixes a failure
it showed.

Draft PRs and spikes: before a push, build the library for all targets (net10.0, netstandard2.0) and the net48 test
project, and run the tests of the changed areas (`dotnet test --filter ...`). The full list above runs before the PR
is marked ready for review; on GitHub the full matrix runs only with the label `full-ci` (below; a draft has no CI).

A draft PR gets no GitHub CI, so the local checks above are the gate of a draft. For a run on GitHub, start `ci.yml` by hand
(Actions tab, or `gh workflow run ci.yml --ref <branch>`; the checks attach to the head commit; manual runs run the full tier).
CI has two stages on a ready PR (owner 2026-11-23, [docs/qa/ci-and-gates.md](docs/qa/ci-and-gates.md) 2.14): every push
runs the job `quick` (the library builds for net10.0 and netstandard2.0 and the net10.0 tests of the changed areas,
`tools/ci_scope.py --quick`; a signal); the full matrix (linux, netstandard with net48, windows-net10, isolated, time-rule, tier-rule,
new-tests-on-base, determinism) runs only while the PR has the label `full-ci`, which the coordinator sets (like
`bugfix`, best after it: setting `bugfix` later re-runs the full matrix, `bugfix` without `full-ci` and other labels start nothing). The merge rule: the
commit status `full-ci` green on the final head (it covers all of these; for a PR of Markdown that no test reads `docs.yml`
posts it). Master runs batched every 2 hours (skipped when only Markdown that no test reads changed, tools-only batches without
the library suites; `tools/master_batch.py`; a red batch: `tools/master_bisect.py`), manual runs and tags run everything; a PR that changes only
tools, benchmarks or docs the tests do not read skips the library suites (`tools/ci_scope.py`). net48 on a PR (owner 2026-12-03,
cost audit, [ci-and-gates.md](docs/qa/ci-and-gates.md) 2.16) is one job `netstandard`: the net48 build of the test project, the
net48 tests of the changed areas (the `--quick` selection) and a fixed platform set (formatting, locale, libm, casts,
determinism; `tools/ci_scope.py --net48 pr`); the full net48 suite (shards `netstandard` / `netstandard-b`) runs on master (the
batched runs), manual runs and tags only, so a net48-only failure can first show on master. Locally:
`dotnet test ... --filter "Category!=Slow"` for the quick set.

Every push gets a PR; watch its CI (a draft has none) and fix red CI right away. CI runs on pull requests and on master (batched) only (a branch
without a PR, or a PR with a merge conflict, which GitHub does not run: resolve the conflict, or start it with
`workflow_dispatch`), and a new push cancels the PR's run under way.

## Review before every merge

Before a PR is marked ready or merged, review its diff (`/code-review`, or an agent that gets the code but not
the author's reasoning, so it is not anchored on it), with [docs/REVIEW_CHECKLIST.md](docs/REVIEW_CHECKLIST.md)
(the fault classes earlier reviews found): the classes whose diff trigger matches the diff, found by reading it or with
`python3 tools/review_triggers.py <base>...<head>`; the review names the classes it checked. Fix the findings in the same PR, or say in the PR why not. Changes
to exact arithmetic (`math/Exact*`, `math/AdaptivePredicates.cs`, implicit points, error bounds) and to
`mesh_ops/ExactMesh*` always get this review, including a check of every new error bound. Mutation runs gate no merge
(owner 2026-12-03, from the 30-day analysis of the mutation runs: no defect found by them, most failures their own tooling).
The review of a PR that touches exact arithmetic (`math/Exact*`, `math/AdaptivePredicates.cs`, implicit points),
`mesh_ops/ExactMesh*` or an error bound lists the mutants it applied by hand, each with the input that kills it; a survivor
gets a test in the same PR. Stryker runs in full on master only at milestones (a release candidate, the end of a feature or
speed track, a new exact file: `workflow_dispatch` of `mutation.yml`); there is no scheduled run, and a PR runs it only under
the label `mutation`, which the coordinator sets when a review asks for it. A shard below its threshold in a milestone run
gets a follow-up PR with tests, a revert only for a real defect. A PR that edits a split file runs `resplit.py apply` when
`resplit.py check` (or `MutationConfigTests`) asks for it; re-balancing the splits waits for a milestone run.

Performance or quality claims are backed by a benchmark (`benchmarks/`), with before/after numbers in the
benchmark README or the PR.
