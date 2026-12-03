# Mutation tests

[Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/) (Apache-2.0) makes small changes
(mutants) to the code and runs the tests against each one. A mutant that no test notices "survives". A
surviving mutant marks a test gap: a change to that code that the tests would let through. See
[docs/QA.md](../../docs/QA.md), section 2.2.

## Scope

Two jobs of the [mutation workflow](../../.github/workflows/mutation.yml): `exact-arithmetic` (this section and
the next ones) and `exact-mesh` (the exact mesh pipeline, [below](#exact-mesh-pipeline-stryker-mesh-json)).

[stryker-config.json](stryker-config.json) covers the exact arithmetic that is not a predicate:
- `math/ExactPoint3.cs`
- `math/ExactDoubleWord.cs` and the arithmetic of the exact route of `intersection/IntrTriangle3Triangle3.cs` (two spans: `plane_normal` to `crossing_exact`, `grid` to `lerp`; move them when the file changes; the routing `find_transversal` and `odd_vertex` are guards behind which `find_exact` decides)

The predicates are shards of the `exact-mesh` job since 23 November 2026 (before, with the three files above in one `stryker-config.json` shard of 1782 mutants, whose full run projected 160 to 210 minutes at CI speed against the job's 150): `predicates-1` and `predicates-2` (`math/ExactPredicates.cs`, split at `negate128`: 1034 mutants, 459 and 456 in the suggestion of `suggest_split.py` from a full local run of 44 minutes for the old two files; measured 24 and 21 minutes of job time on the runner) and `adaptive` (`math/AdaptivePredicates.cs`, 471 mutants, 28 minutes of job time on the runner). The four configs share the test filter; their first full run on master (mutation run 45135032781, commit 0929d288, 23 November 2026) gave arithmetic 87.61 % in 18 minutes, predicates-1 88.89 % in 24, predicates-2 90.32 % in 21 and adaptive 89.16 % in 28 (job times on the runner, far under the 75 minute target), so the thresholds are break = score rounded down less 2, low = break + 2: arithmetic 85 / 87, predicates-1 86 / 88, predicates-2 88 / 90, adaptive 87 / 89.

The tests that run against the mutants are `ExactPredicatesTests`, `ExactImplicitPointTests`,
`ExactBooleanBuildingBlockTests`, `PredicateDifferentialTests`, `ExactPoint3ConversionTests` and `ExactOrient3dKernelTests`. A new test
class for these files must be added to the `test-case-filter` and to the paths of the workflow. These are
the unit tests of these files; the boolean and repair tests are
too slow to run against every mutant.

## Running

The [mutation workflow](../../.github/workflows/mutation.yml) runs in full on master in the evening (19:17 UTC: the big boolean
shards Monday to Saturday, the others on Sunday, [below](#exact-boolean-30-process)) and on demand through "Run workflow". On a pull request, it waits until the PR is ready for review (drafts run nothing); **a pull request makes no full
shard run** (3.0: a full shard is a 3 to 6 hour runner slot; exception: the exact-arithmetic gate,
[below](#exact-boolean-30-process)), only incrementally where a baseline fits. Then
[select_shards.py](select_shards.py) picks the configs from the changed files, using the `mutate` and
`test-case-filter` of each config:

| The PR changes | Runs | Fails below `break`? |
|---|---|---|
| a mutated file | incremental: the mutants of the changed lines; the others keep their result from the baseline (below). Without a baseline in the cache that fits: nothing, the summary says "full run on master" (except the gate below) | yes, on the combined score |
| the config | nothing, the summary says "full run on master" (except the gate below); an edit that only moves the spans of `mutate` (offsets after a source edit, a resplit) runs incrementally, as a mutated file | yes where it runs |
| only tests of the `test-case-filter` | `--since`: the mutants those tests cover | no: a score over a part of the mutants is not comparable with the threshold, so it only reports |
| `.config/dotnet-tools.json` | every config is selected in full, which a PR does not run: "full run on master" (except the gate below) | yes where it runs |
| the workflow | as above (full, so "full run on master") if the edit touches a line that can change how a shard runs; an edit that stays in the regions below runs nothing by itself (`select_shards.py` checks the diff by line position) | yes |
| anything else, including `geometry3Sharp.Tests.csproj` | nothing (the scheduled runs cover it) | |

"Run workflow" (workflow_dispatch) runs every config in full, or only the ones named in its `shards` input
(`arithmetic`, `rounding-1`, `boolean-1`, prefixes such as `boolean-*`, and the groups `nightly` and `weekly`).

### Baseline (incremental runs)

Every full run stores its JSON report as the baseline of its config in the Actions cache
([baseline.py](baseline.py) `store`: only the files with tested mutants, keyed by relative paths; cache key
`mutation-baseline-<config>-<hash of the tools and `BASELINE_FORMAT`>-<run id>`; the report holds the run's config as
`g3-config`). A PR that changes a mutated file restores
the newest baseline of its config: its own from an earlier full run of the PR, else the one of its base branch (on
master the scheduled runs). Then [run_stryker.sh](run_stryker.sh) with [incremental.py](incremental.py):

1. `plan`: a line diff of each mutated file against its source in the baseline report gives the changed lines; the run
   config is the config with `mutate` limited to them (character spans `File.cs{a..b}`, within the config's own span,
   so split shards stay split). The baseline is used only if its `g3-config` equals the config up to the spans of
   `mutate` and the `thresholds` (the same files in the same order, every other key equal; a threshold change voids no
   baseline, the merged score is judged against the new break; a PR that edits the thresholds still changes its config,
   so its shard runs in full on master); else the shard runs in full. The baseline's
   spans are carried over the line diff: a part of the config's span that they do not cover (a resplit moved a
   boundary) runs too; a span boundary on a changed line moves to the start of that change, whose lines run anyway.
2. Stryker runs that config with `--break-at 0`: it mutates only the changed lines.
3. `merge`: the shard's score is the run's mutants plus the baseline's mutants that touch no changed line and now lie in
   the config's span, with
   Stryker's formula (killed and timeouts over killed, timeouts, survived and no coverage); below the config's break
   threshold the job fails. The job summary shows the counts.

A new Stryker version or a bump of `BASELINE_FORMAT` changes the cache key, and `plan` rejects a baseline of another
config (its `g3-config`), so a baseline of another config or format is never used; without a baseline the shard runs in
full and stores one. (Format 2, 2026-11-13: the config moved from the key into the report, so that an edit that only
moves spans keeps the baseline.) (The
baseline's results can still be out of date for other reasons: see the limits.)

**`BASELINE_FORMAT`** ([the file](BASELINE_FORMAT), an integer) stands in the cache key for the scripts: the key used to
hash `baseline.py` and `incremental.py`, so any edit of them (a comment, a message) dropped every shard's baseline and
the next PR ran in full for 4-6 hours. The FORMAT of a baseline is what `baseline.py` stores (`relative_key`, `strip`:
which files, under which keys, with which fields of Stryker's report), how `incremental.py` finds its file in it
(`baseline_file`), and the fields `plan` and `merge` read of it (`source`, and `status` and `location` lines per mutant).
Bump the file (and nothing else) when an OLD stored baseline would give other results through the new code, i.e. when
one of these changes: then every shard runs in full once and stores a new baseline (the next scheduled or dispatched run on
master seeds them). `test_baseline.py` fingerprints the first two and `baseline_file` (as ASTs: comments and docstrings
do not count) and fails when one changes; `test_incremental.test_plan_and_merge_read_only_these_baseline_fields` pins
the fields read (a new field fails it). Decide, bump the file if needed, and set `FORMAT_FINGERPRINT` to the value in the
message. A change of the matching, counting or scoring logic (`changes`, `spans_of`, `touches`, `MIN_UNCHANGED`,
`COUNTED`, `score`) reads old and new baselines the same way: no bump, but the script rule below applies. A baseline
without a mutant that counts is not used (the shard runs in full), and a merge without any counted mutant fails.

**Which edits of the workflow run every shard in full.** Only those that can change how a shard runs: the
runner, the checkout, `setup-dotnet`, `dotnet tool restore`, the Stryker step (its env, run and comments), the
`path` and `if` of the baseline steps, `strategy.matrix`, workflow-level `env` and `permissions`, unknown jobs, keys
and steps. These do not: the trigger (`name`, `on:` with the paths, the cron, the dispatch input), `concurrency`, the
whole `changes` job, `needs`, `if`, `timeout-minutes` and `strategy.fail-fast` / `max-parallel` of the Stryker jobs,
the reporting steps (Summary, Surviving mutants, upload-artifact, but only after the Stryker step, once, with plain keys and a read-only `cat` or `jq` command: they run before "Prepare the baseline", so a step that wrote into `StrykerOutput` would change what is stored) and the cache `key` / `restore-keys` lines (a
changed key can only lose baselines, and a shard without a baseline runs in full anyway;
`test_cache_keys_name_the_shard_and_the_format` checks that every key names its config and `BASELINE_FORMAT`). A
comment or blank line counts with its neighbours. A workflow that uses YAML anchors, aliases or merge keys is not
classified: any edit of it runs everything (the real one has none; `test_select_shards` checks that). The shards themselves come from the configs (the matrix is
`fromJSON` of the selection), so a new or changed shard runs in full through its own config file, and the others do not.
`max-parallel` is 6 (owner 2026-11-13, it was 12): a full run has 45 mesh shards plus the arithmetic job (the table below was measured when there were 25), at most 6 of them at a time; with the
arithmetic job and the selection job that is 8, which leaves 12 of the account's 20 concurrent jobs for CI. At about 4 hours a shard
(1 to 5 hours) a full run needs about 17 hours of wall time. A concurrency group per slot does not work: a group keeps one running and
one pending job and cancels every older pending one, so most shards would end as cancelled.

### Milestone process (owner 2026-12-03)

Replaces the PR gate and the scheduled runs of the 3.0 process below. Full runs on master only at milestones
(`gh workflow run mutation.yml --ref master -f shards=all`, or a list): a release candidate, the end of a feature or speed track,
a new exact file. Run `python3 resplit.py apply` (and commit it) before the dispatch. A PR runs nothing unless it has the label
`mutation`; with it, the rules of the 3.0 process below apply. Reasons and numbers: [docs/qa/mutation-and-coverage.md](../../docs/qa/mutation-and-coverage.md) 2.2.

### Exact Boolean 3.0 process

(Owner 2026-11-11; CLAUDE.md "Review before every merge", docs/roadmap/exact-boolean.md "3.0 process".) The per-PR full
shards cost a 6 hour runner slot each and were cancelled at the limit (#539) without a result, so during 3.0:

- **Pull requests (owner 2026-11-23, runner load: mutation was 44 % of the Actions minutes, almost all on PRs that touch no
  exact code).** A PR runs a shard only **incrementally** (`source`: the mutants of the changed lines, the others from the
  master baseline), and only if the PR changes a file of the exact-code section of `.editorconfig` that the shard mutates
  (`exact_gated` in `select_shards.py` reads its globs: `math/Exact*.cs`, `AdaptivePredicates.cs`, `FixedPoint3.cs`,
  `Generated/*.cs`, `mesh_ops/ExactMesh*.cs`, the planar, triangulation, envelope and terrain-slope files, ...; no second
  hand-kept list), or if the PR has the label **`mutation`**: then every shard that mutates a changed file runs incrementally.
  The coordinator sets `mutation` (like `bugfix`) for a PR that adds or changes an error bound outside the exact files (a
  `rounding-*`, `hausdorff` or `uv-*` file); the `changes` job reads the labels live, so after setting it the coordinator
  **must re-run** the PR's latest mutation run, or set the label before the last push (there is no `labeled` trigger, so other
  labels never cancel a Stryker run under way; the price is that the label alone starts nothing). A PR that touches `tools/ErrorBoundAudit/**` or a file the audit anchors (`tools/ErrorBoundAudit/bounds.py`) gets a
  hint in the job summary ("error bound touched?"), not an automatic run.
- **What a PR does not run** (`select_shards.py --pr`, `pr_selection`; the `changes` job lists each shard as "NOT RUN on this
  PR" with the reason, and the job is not started): full runs (a config, the workflow or the mutation tools changed; also the
  representative shard of the scripts), `--since` runs of changed tests only, and incremental runs of non-exact code without
  the label. A shard of a changed exact-code file that is `full` only because the workflow, the tools or a script changed (not
  its own config) runs incrementally instead (its baseline still fits its config), so the PR stays gated. A gate that moves to
  master (its own config changed, or no baseline fits) is a `::warning::` with "GATE ON MASTER", in the `changes` job or in the
  shard's job: the coordinator dispatches that shard's full run on master after the merge. Such a job is green, but its
  threshold was not checked: read the warning, not the colour.
- **Exact code without a shard** (`NO_SHARD` in `select_shards.py`: the continuous collision, the exact
  triangle intersection and its filter, the exact ray test, the contouring certificate, two helpers of the exact boolean, the
  terrain slope files outside the terrain shards): a PR that changes one gets no mutation run, only the notice "exact code without
  a mutation shard" in the `changes` job (`select_shards.py hint`); the review is its check. The workflow's trigger paths hold
  every glob of the exact section, and `test_select_shards.py` checks that every exact file is in a shard or on that list. A shard that finds out in its job that it needs a full run (no baseline in the cache fits) writes "full run on
  master" to its summary and succeeds (`run_stryker.sh` with `NO_FULL=1`; `test_run_stryker.py`). There is no exception any
  more: before 2026-11-23 a shard of a changed exact-code file kept its full run on the PR. Such a PR (an exact change that needs
  a full shard run: no baseline, a changed config) merges on green CI and review, and the full run of its shards that the
  coordinator dispatches on master after the merge is the gate (CLAUDE.md "Review before every merge"). A PR stores no
  baseline. The test files of the shards are no longer trigger paths of the workflow (`test_select_shards.py` checks that the
  paths cover every mutated source and config, and hold no test file).
- **Scheduled full runs on master** (19:17 UTC): `nightly` (Monday to Saturday: `boolean-*`, `arrangement-*`, `rounding-*`, 28
  of the 87 mesh configs) and `weekly` (Sunday: envelope, geodesic, hausdorff, terrain, planar, fixed, generated, uv, imprint, solid-pipeline-*, mitered-offset-*, partition-*, exact-winding, separating-axes, bisector-*, rdr-*, arithmetic: 59
  mesh configs and the arithmetic job), chosen by `select_shards.py --only nightly|weekly` from the cron line that started the run. They seed and refresh
  the baselines of the incremental PR runs; survivors are tasks of the area's next PR. Every shard runs at least once a week
  (`test_select_shards.py`). Timing is an **estimate, not a measurement**: a shard takes 1 to 6 hours and 6 run at a time
  (`max-parallel`), so the 24 nightly shards need about 12 to 16 hours, from 19:17 UTC to between 07:00 and 11:00 UTC, partly
  into the Berlin working day; the first measured nights replace this. The narrowed test sets (below) belong to shards of the
  weekly group only (the weekly run is their unfiltered check, set by its cron line: `G3_FULL_TESTS` in the workflow, not by the weekday when a late shard starts; `test_select_shards.py` checks that no nightly shard gets a
  filter file).
- **The schedule and the daily dispatch** (docs/QA.md 2.12): the two cron lines are the fallback of an external dispatcher.
  A plain `workflow_dispatch` (`shards=all`) that ran on a day is a full run of all 88 shards (87 mesh configs and the arithmetic job) (more than a day of runner time,
  so a daily `shards=all` dispatcher queues the next day's run behind it: change the dispatcher to `nightly` / `weekly`, or retire
  it) and makes the schedule guard skip that evening's cron run (a plain dispatch after the cron run of the same UTC day is
  skipped too, as the day's run: use `force`); without the dispatcher the cron lines are the only starter (GitHub has started them up to 8 hours
  late). A dispatch with `shards=nightly` or `weekly` is a custom run: never skipped, and not counted as the day's run, so the
  cron run of the evening would run as well.
- **The runs on master do not cancel each other.** The concurrency group is `mutation-<ref>` for a PR, with `cancel-in-progress`
  (a new push cancels the old run), and `mutation-schedule` / `mutation-workflow_dispatch` for the others, never cancelling.
  GitHub keeps one running and **one pending** run per group and cancels an older pending run when another arrives, so a
  scheduled run can never drop a pending dispatch (a gate run) and the reverse; two dispatches in a row do replace a pending one
  (the later request wins), and a scheduled run that finds the previous one still running waits for it. A scheduled and a
  dispatched run can run at the same time (the schedule guard skips the scheduled one when a plain dispatch of the day ran or
  runs).
- **The 3.0 completion gate** is a full run of every touched shard above its break threshold on master, on GitHub or run
  locally by the owner.

### Local runs

`run_local.sh` (Linux, macOS, Git Bash) and `run_local.ps1` (Windows PowerShell or PowerShell 7) run one or more shards in
full with the CI configuration: the Stryker version of `.config/dotnet-tools.json` (`dotnet tool restore`), the
`stryker-*.json` of the shard (break threshold included) and the heap limit of the mesh shards. Unlike a scheduled run they
always run the **whole test filter of the config** (`G3_FULL_TESTS=1`, no narrowed test set: the result is a check of record).
They need the dotnet SDK, Python 3 and git, a **clean working tree** (the result is valid for one commit) and several hours per
shard.

```
bash tests/mutation/run_local.sh boolean-3 boolean-4            # named shards
bash tests/mutation/run_local.sh --touched origin/master        # the shards select_shards.py picks for the PR
pwsh tests/mutation/run_local.ps1 -Touched origin/master        # the same on Windows
```

Each shard writes `tests/mutation/local-results/<head sha>/<shard>.json` (the exit code is 1 when a shard is below its break
threshold: the file is written anyway). The fields: `sha` (HEAD), `shard`, `config` and `config_sha256` (the config file,
LF line breaks), `stryker_version`, `mode` ("full"), `clean_tree`, `score`, `break`, `counts` (killed, timeout, survived,
nocoverage), `survivors` (`Survived|NoCoverage File.cs:line Mutator`), `finished_utc`, `platform`.

**Handing a result in:** commit the file(s) to the PR branch (a commit that adds only `local-results/` files; the code must
not change after the run, or the result is for another commit). The `changes` job of the workflow checks the result files
that the PR adds (`local_result.py check`; also runnable by hand: `python3 tests/mutation/local_result.py check --head <sha>
<file>...`). A result is valid when

- its `sha` is the head of the PR, or an ancestor of it from which the head differs only by files under
  `tests/mutation/local-results/` (and its directory is named after the sha),
- `config_sha256` and `break` are those of the shard's config at the head and `stryker_version` is the one of the tools file,
- the counts give the `score` (killed and timeouts over killed, timeouts, survived and no coverage), and `score >= break`,
- `mode` is "full" and the tree was clean.

A valid result counts as the shard passing for the 3.0 completion gate (the job summary says so); an invalid one fails the
check and says why. Attaching the JSON as a PR comment is fine for the reviewers to read, but only the committed file is
checked. Tests: `test_local_result.py` (the validator, including mutants of its checks) and `test_run_local.py` (the script
with a stub `dotnet`).

### Splits that survive edits

The offsets of a split file move with every edit before them, but the table `SplitMethod` in
`tests/geometry3Sharp.Tests/MutationConfigTests.cs` names the method each split is at. `python3 tests/mutation/resplit.py
check` says which configs' offsets are not at their method any more, `resplit.py apply` rewrites them (an offset that is
anywhere from a method's first attribute or comment line to its signature stays as it is). A rewritten config has no baseline
until the next scheduled run of its shard on master: re-split only when `check` asks for it. To add a part: add the method to
`SplitMethod`, copy a neighbour's config (same test filter and break threshold), run `apply`. `test_resplit.py` tests the tool.

### Coverage pass: only the shard's files are mutated

Stryker.NET 5.0 mutates and compiles EVERY source file of the library whatever `mutate` names; the patterns only mark the
other files' mutants as ignored, after the coverage capture (StrykerRunner: mutate, analyze coverage, then filter). During the
capture every execution of every placed mutant records its coverage under a lock, so the capture pays for the 160 741 mutants
of the library in every hot loop: a boolean test of 0.32 s took 2-3 minutes, and the boolean shards of #881 and #883 were
cancelled at the job's limit before their mutants ran. `coverage-analysis` `all` is as slow; no Stryker option filters
before the compilation. The fix, from #615 (CI-speed session): Stryker compiles but does not mutate a file whose leading
comment contains `<auto-generated`. [exclude_other_sources.py](exclude_other_sources.py) puts one such comment line on top of
every library file that the shard's `mutate` does not name, and [run_stryker.sh](run_stryker.sh) does that before Stryker and
takes it off again in its EXIT trap (also on SIGTERM / SIGINT, a cancelled job; further signals are ignored while it restores,
since GNU timeout and a cancelled job signal the whole process group; Stryker is stopped first); a restore that leaves the
tracked files different fails the run. `exclude_other_sources.py check` fails CI's linux job if a library file still carries
the marker, so it reaches no commit, build or pack. Tests: test_exclude_other_sources.py, test_run_stryker_restore.py.
A boolean shard then places the 4996 mutants of ExactMeshBoolean.cs only. `G3_NO_EXCLUDE=1` switches the marking off.

### Coverage-based test sets

The marking leaves the instrumentation of the mutated file itself, and the open-winding tests run their hot loops there: under
the capture they are still some 100 to 300 times slower than plain (`ByDefault_OpenMeshesBelowTheCapGoToAntipodal_SoupsToo`,
2.9 s plain, 14 minutes). With the 439 tests of the former boolean filter (204 s plain) the capture alone takes hours, so no
full run, the input of narrow_tests.py, can finish. [coverage_select.py](coverage_select.py) chooses each boolean shard's tests
from plain per-test LINE coverage instead (coverlet, at normal speed): the lines of the shard's span that any test covers, and
a greedy cover of them, cheapest per new line first; a test that alone covers some line is always kept. A theory over
`Similarity.All()` costs all its rows, so its rows are candidates of their own (`Method|row`: the rows whose display name
contains `row`, a filter term `(FullyQualifiedName=Method&DisplayName~row)`). The budget is about 12 s of plain test time per
shard (about 90 minutes of capture at the worst factor); a span whose cover costs more is split finer.

It is weaker than narrow_tests.py's choice from recorded killers (a test that covers a line need not kill its mutants), so the
sets are a seed: once a full kill report of a shard exists (a nightly run, or a local one), make its filter with narrow_tests.py
from the report of a run with the WHOLE former filter, or reseed from coverage after a large change of the file. To reseed:

```
python3 coverage_select.py collect --methods items.txt --out <dir>     # about 50 minutes for 306 items, one at a time
python3 coverage_select.py choose  --coverage <dir> --durations plain.trx --file mesh_ops/ExactMeshBoolean.cs stryker-mesh-boolean-*.json
python3 coverage_select.py apply   --coverage <dir> --durations plain.trx --file mesh_ops/ExactMeshBoolean.cs stryker-mesh-boolean-*.json
```

`items.txt` lists the test methods of the former filter (the method names of plain.trx) and the rows of its theories of more
than 1 s; `plain.trx` is a plain run of that filter (`dotnet test ... --logger trx`). A new test class is not in any set until
the sets are reseeded.

### Narrowed test sets

A shard needs only the tests that kill its mutants. [narrow_tests.py](narrow_tests.py) turns the report of a full run
(`killedBy` / `coveredBy` of every mutant) into a filter file `test-filters/<config name>.json` (kept tests, plus a hash of
the config and the content hashes of the mutated files and of the test files it was made from):

```
python3 narrow_tests.py make --report mutation-report.json --config stryker-mesh-rounding-2.json \
    [--durations full-run.trx] -o test-filters/stryker-mesh-rounding-2.json
```

The kept set is a greedy cover with one recorded killer of every killed mutant (a sole killer is always kept; with
`--durations` the cover prefers cheap tests). Stryker records no killer for a timed-out mutant (`killedBy` is empty, only
`coveredBy`), so `--timeouts one` (default; owner decision 2026-11-13) keeps one covering test per such mutant (a timeout can turn
into a survivor if that test does not hang) and `--timeouts all` keeps every covering test of such a mutant (nothing can be
lost, but the saving is small on shards with many timeouts).

**Rule: the scheduled run of every Sunday (UTC) is unfiltered** (`full_config` in [run_stryker.sh](run_stryker.sh) ignores the
filter files when `GITHUB_EVENT_NAME=schedule` and `date -u +%u` is 7; a run that GitHub starts late into Monday counts as
Monday), as is every run with `G3_FULL_TESTS=1`, so a kill that the narrowed runs lost shows up within a week as a survivor
of the Sunday report, which is also the report the next filter files are made from. Measured on the stored reports of
2026-11-09 to 12 (`--timeouts one`; saving of the coverage capture / of the mutant runs): envelope-1 92 / 93 %, -2 86 / 85 %,
-3 59 / 52 %, -4 50 / 8 % (no filter, below 20 %), fixed 35 / 35 %, rounding-1..8 80-99 / 76-100 %, arithmetic 84 / 66 %,
terrain-arith 100 / 100 %, terrain-kernel 85 / 85 %; arrangement, boolean, planar and terrain-overlay have no full master
report yet. With `--timeouts all` only arithmetic, terrain-arith (86 / 40 %) and terrain-kernel keep 20 % or more. Survivors lose no kill by this: a mutant that no test kills stays
unkilled, and a survivor whose covering tests were all dropped becomes `NoCoverage`, which the score counts the same.
`make` writes nothing when the estimated saving of the mutant runs is below 20 % (`--min-saving`): such a shard keeps its
full filter. In the full run (`full()` of [run_stryker.sh](run_stryker.sh), which is also the run without a baseline of a
`source` shard) the script calls `narrow_tests.py apply`: with a current filter file Stryker gets the exact list of kept
tests as `test-case-filter` (`FullyQualifiedName=...|...`), so the coverage capture and every survivor / timeout run
execute those tests only; the job summary says `narrowed: N of M tests`. **Current** means: the config (but `thresholds`, `reporters`, `concurrency`) is unchanged, every mutated file and every test file with a test in the report has its content from the report
(line breaks and BOM aside), and no other test file mentions a class name of the filter. Anything else (stale, no file,
unreadable) runs the config as it is and the summary says why (`full: mutated file changed: ...`). Incremental runs and
`--since` runs keep the config's filter.

Make the filter only from a report of a run with the FULL filter (`G3_FULL_TESTS=1`, or the fallback above): the
`killedBy` of a narrowed run names kept tests only, so a filter made from it could never grow. A narrowed run is
therefore a repeat of an earlier result for unchanged code, not a new one; **the unfiltered full run on master is the
check of record** (code that the mutated files call, test helpers and data files without a test of their own, and test files linked from outside the test project are not in the guard: a change there can make a kept test stop killing a
mutant that a dropped test still kills). Measured on the stored reports of 2026-11-09 to 12 (test times of the master
full run of 2026-11-13, so the numbers are a proxy): see [docs/roadmap/platform.md](../../docs/roadmap/platform.md).
**Checked-in filters** (`test-filters/`, made 2026-11-15 from the newest full master reports with `--durations` of the master
full run of 2026-11-13, `--timeouts one`): envelope-1 (9 of 21 tests, estimated saving of the mutant runs 93 %), envelope-2
(9 of 21, 85 %), envelope-3 (10 of 21, 52 %), terrain-arith (18 of 47, 57 %). geodesic-1 (9 of 103 tests, 64 %) and geodesic-2 (4 of 103, 61 %) were made on 2026-11-24 from the reports of the weekly full run 45088174041 (2026-11-23) with `--durations` of the master full run 45457969552 (linux net10.0, 2026-11-24); both shards are dominated by timeouts (172 and 225 against 190 and 130 kills), which `--timeouts one` keeps with one covering test each, so the next weekly (unfiltered) run is the check that the filtered run loses no timeout. Not made, and why: envelope-4 (7 % weighted by the same durations, 31 % unweighted; the kept set holds the expensive `ContainsTriangle` oracle tests) and
terrain-overlay (19 %) are below 20 %; terrain-kernel (85 %) is already stale (new test file `TerrainSlopeLocalFrameTests.cs`
names its classes); rounding-1..8 (76-100 %) are stale (`MeshRoundingRepair.cs` changed since the reports of 2026-11-11);
arrangement, planar and boolean have no full master report (boolean is another session's, see its shard PRs). A filter is
current only while the mutated and test files of its shard are unchanged, so these files go stale with the next edit of such
a file: then the full filter runs and says so in the job summary (`full: ...`), nothing is lost. To renew one, download
`mutation-report-mesh-<shard>` from the Sunday run (the unfiltered one) and run `make` as above, one PR per renewal round. The
nested-class names (`Outer+Inner.Method`) are the ones of the trx and of Stryker's report; if a filter ever matched no test,
the shard would fail its threshold loudly, and the Sunday run would show it.
`G3_TEST_FILTERS=<dir>` reads the filter files from another directory (default `test-filters/`). Tests:
`python3 test_narrow_tests.py`.

Stryker's own `--with-baseline` (5.0, experimental) is not used: it looks the baseline up by relative path while its
report stores absolute paths, so it never matches; and it matches mutants by source text and mutator name, which is
ambiguous for 48 % of the mutants of `MeshRoundingRepair.cs` (`a > b` gives two "Equality mutation"s; measured on
1 November), which run again anyway. Here mutants are matched by position, through the line diff.

Details of the line diff: a deletion reruns the lines before and after it, and their baseline results are dropped (not
counted twice); an unchanged run of fewer than 3 lines between two changes counts as changed (the diff pairs short
common lines such as `return false;` inside rewritten code); a file with `\r` line breaks runs in full (the spans are
character offsets of the text as Stryker reads it).

Limits:
- A mutant that reaches beyond the changed lines (a statement or block around a changed line) is neither run (Stryker
  mutates only mutants inside the spans) nor taken from the baseline (its code changed): it is left out until the next
  full run. The summary counts the baseline mutants on changed lines.
- Likewise at a moved span boundary: Stryker mutates only mutants that lie wholly inside a span, so a mutant that crosses
  the old boundary (a block around it) was in neither shard's baseline and is not in the added part either; it is left
  out until the next full run (rare: the boundaries sit between members, except a few such as the envelope split at a
  local function). A baseline mutant that now crosses the span is not counted, as in a full run.
- A baseline result is reused even if a test or another file changed in the same PR: a test the PR weakens or removes
  keeps its kills, and a change in a called file is not seen. So a PR that changes a mutated file and weakens its
  tests can pass where a full run would fail. The scheduled full runs are the check of record, and the review checks test
  changes in such PRs.

The HTML report is uploaded as an artifact, and a summary appears in the job summary. Tests of the selection:
`python3 tests/mutation/test_select_shards.py`.

The Python tests of this directory also run on Windows (Git Bash, `python` instead of `python3`; run them from `tests/mutation`). The tests that start `run_stryker.sh` put a `python3` next to the fake `dotnet` (`shell_shims.py`, as the Store stub of that name fails), and write their files with LF; two signal tests of `test_run_stryker_restore.py` are skipped there (POSIX process groups). `test_exclude_other_sources.py` takes about 20 minutes on a Windows disk with a virus scanner (it applies and undoes the marker on 520 files for each of 70 configs); the rest of the directory takes a few minutes.

To run it locally, from the repository root:

```
dotnet tool restore
cd tests/mutation
dotnet stryker --config-file stryker-config.json
```

The report goes to `tests/mutation/StrykerOutput/<date>/reports/`. A run takes about 50 minutes on 4 cores,
most of it in the predicate tests with subnormal inputs.

## Baseline (October 2026)

The score was **83.4 %**: 973 mutants killed, 4 timeouts (which count as killed), 177 survived and 17 not
covered.

| File | Killed | Survived | No coverage |
|---|---|---|---|
| `AdaptivePredicates.cs` | 393 | 50 | 0 |
| `ExactPredicates.cs` | 458 | 74 | 1 |
| `ExactPoint3.cs` | 122 (+4 timeouts) | 53 | 16 |

**Current (October 2026, with `PredicateDifferentialTests` and `ExactPoint3ConversionTests`): 87.05 %**
(GitHub runner, 37 minutes).

The `break` threshold of that combined shard was 86: the measured score rounded down, less one point, because timeouts
(which count as killed) vary between runners. Since the split of 23 November 2026 (`predicates-1`, `predicates-2` and
`adaptive` have their own configs) `stryker-config.json` mutates fewer files, and its thresholds come from the first full
run of the split shards (run 45135032781: 87.61 %, break 85, low 87, set by the owner; see the table of the shards). Raise
them as tests kill more mutants; never lower them to get a run green.

Many survivors are **equivalent**. A mutant that only makes a filter decide less often (`>` against `>=`,
`onlyD` forced to `true`, a larger bound, `permanent >= UnderflowLimit`) leaves the result unchanged, because
the fallback computes the exact sign.

**Follow-up measurement (`PredicateDifferentialTests`, `ExactPoint3ConversionTests`).** The groups below were
first read as test gaps. Differential tests aimed at them changed the picture:

1. **Filter error bounds (`ExactPredicates`): one real gap, now closed; the rest practically equivalent.**
   - `PredicateDifferentialTests` compares nearly degenerate configurations with exact integer evaluation.
     The points are a few ulps off a line, plane, circle or sphere, with differences of very different
     magnitudes, far from the origin.
   - These random configurations alone killed none of the 74 survivors in `ExactPredicates`.
   - The InSphere permanent was a real gap. Mutants such as `cdp * bezp` to `cdp / bezp` shrink the bound
     where one z difference is large and the others are 0, and the filter then returns wrong signs.
     `InSphere_OnePointFarOutOfPlane_OthersNearlyCoplanar` builds such inputs: one point far along z, one far
     along x, two nearly on a line in the plane z = 0. With it, the file has 467 killed and 65 survived
     (before: 458 and 74). The score of the file went from 85.9 % to 87.6 %.
   - Of the 11 InSphere survivors left:
     - `-det > bound` to `+det > bound` cannot be reached, because the line before already returns for
       `det > bound`.
     - Four change the underflow guards (`permanent < UnderflowLimit` or `>=`); see 2.
     - Six mutate the subnormal error term (`... * UnderflowUnit`). It matters only in a narrow band of
       inputs whose products are just above the underflow range. That is untested, but no realistic input
       reaches it.
   - The survivors in `Orient2d`, `Orient3d` and `InCircle` are of the same kinds.
   - Shewchuk's bounds are worst-case bounds with a margin of several times the typical error. A bound
     made smaller by one term gives a wrong sign only on inputs constructed for that worst case, as for
     the permanent above.
2. **Underflow guards:**
   - `>=` instead of `>` differs only when the permanent equals `UnderflowLimit` exactly. Equivalent.
   - `<` lets the filter decide only for tiny permanents (below `UnderflowLimit`). There the bound rests on
     the absolute subnormal term alone, which item 1 leaves untested. The mutant is equivalent if that term is
     sound. Its margin (`UnderflowUnit`) is 256 times the smallest subnormal.
3. **Input checks in `ExactPredicates`:**
   - The `throw` for NaN in `Expansion.in_range` is equivalent: NaN fails the range check, and the integer
     path throws anyway.
   - The `MinMagnitude` / `MaxMagnitude` boundaries only choose between two exact paths. Equivalent.
4. **Coincident-point shortcuts** (`a == e || ...`): the shortcuts save time, and the exact paths give 0 for
   coincident points as well. Equivalent.
5. **`ExactPoint3`: a real gap, now closed for the most part.**
   - `ExactPoint3ConversionTests` checks `ToDouble`, `ScaleB`, `BitLength`, `Decompose`, `Create` and
     `ApproxVector3d` exactly, in integer arithmetic, over the whole double range: subnormal results,
     overflow, the sign of zero, quotients of very different sizes.
   - The file's mutants: killed 126 before, 154 after; without coverage 16 before, 2 after. The file's score
     went from 65 % to 81 %. (The second run counts 190 mutants instead of 195, because Stryker's
     "block already covered" filter removes a different number of them.)
   - The remaining survivors are mostly equivalent:
     - exception messages;
     - `>>` against `>>>` on a masked value;
     - `|=` against `^=` on a cleared bit;
     - `GetHashCode`, whose arithmetic only needs to be deterministic.
6. **`AdaptivePredicates`**:
   - The `StageDCount` counters are not checked.
   - The merge order in the expansion sums (lines 284 and 287) is not checked either. Shewchuk's sums need
     the merge by magnitude for non-overlapping output; a test with expansions of very different magnitudes
     would show it.
   - Open.

The calls of `PredicateStats` (profiling counters, removed by the compiler unless the library is built with
`-p:G3PredicateStats=true`) are excluded with `ignore-methods` (in all configs, also the `stryker-mesh-*.json`
ones below): removing them changes nothing.

Mark equivalent mutants in the code with `// Stryker disable once <mutator>: <reason>` instead of writing a test
for them. This happens when the files in `math/Exact*` are next changed anyway; they are being worked on in
other PRs.

## Exact mesh pipeline (stryker-mesh-*.json)

The `exact-mesh` job mutates the exact mesh pipeline, in shards that run in parallel (a matrix job, one runner
each). Each shard runs the unit tests of its file (the `test-case-filter` of its config):

| Shard | Mutated | Tests |
|---|---|---|
| `rounding-1` .. `rounding-15` | `mesh_ops/MeshRoundingRepair.cs`, split at `Apply`, `pos`, `position_add`, `rebuild_tree`, `degenerate_triangles`, `ghost_add`, `segments_distance`, `try_zip`, `strip_around`, `ulp`, `set_vertex`, `position_search`, `forget_failed_pairs` and `fix_intersection` (in offset order the parts are 1, 10, 11, 2, 12, 3, 4, 5, 13, 6, 7, 8, 14, 15, 9: the new parts take new numbers, so the baselines of the others stay; since 27 November 2026, #1716: `rounding-8` (`set_vertex` to `fix_intersection`, 33.5k characters, twice `rounding-7`) was cancelled at the 350-minute job limit in the master run 45911269497 and had no baseline: it is split at `position_search` (new `rounding-14`, 11.7k characters, `position_search` to `in_inside_out_component`) and at `forget_failed_pairs` (new `rounding-15`, 11.9k characters, `forget_failed_pairs`, `pair_removes_bad`, `search_pairs` and `search_corners`) into parts of 9.9k (`rounding-8`, `set_vertex` to `room_at`), 11.7k and 11.9k characters, each with the filter and threshold of the old part; the cuts balance the characters (no per-mutant report of the cancelled run exists: `suggest_split.py` needs the report of a full run), so the first full runs on master (workflow_dispatch) seed the three baselines and say whether a part needs another cut; since 15 November 2026, second step of #843: with the narrowed set, `rounding-1`, `-2` and `-5` still projected 374 to 390 minutes, the coverage pass alone 238 to 252 minutes, against 120 minutes for `rounding-4` with the same tests: the pass grows with how often the instrumented span runs (`pos`, `box`, `area`, `is_bad` in `rounding-1`; `canonical`, `intersects`, `near` in `rounding-2`), so these parts are split by span, `rounding-1` in three (`Apply` and `pos` begin the new parts 10 and 11), `rounding-2` at `rebuild_tree` (12) and `rounding-5` at `try_zip` (13), each with the threshold of its old part; since 15 November 2026, #843, owner: the prefix terms of the shared filter had grown the set to 339 tests, about 189 s (`ExactMeshBooleanTests` also matched eight newer open-winding classes such as `ExactMeshBooleanTestsTraced`, and `MeshRoundingRepairTests` the position search's 26 cases), and every part spent its 350 minutes in the coverage pass without reaching a mutant; the term is now the class itself (`ExactMeshBooleanTests.`), the position search's tests run only in `rounding-8`, where the search is, and the old `rounding-8` is split at `fix_intersection` (the new `rounding-9`, with the old part's threshold and the extras of its span: `ExactBooleanFarComponentTests`, `ExactBooleanScaleDisparityTests` and the component cases of `RoundingSerialWorkTests`); parts 1-3 add the `RoundingSerialWorkTests` cases of their code; each part 156 to 193 tests, 37 to 50 s, as on 11 November when the parts finished in 3 to 5.4 hours. Before: since the Exact Boolean 2.0 integration; character offsets, as `boolean-1/2`; since 10 November 2026 eight parts: the reference rule of the drift (D1, Boolean 2.1, #513) doubled the old third part, 13.2k to 26.5k characters, so it is split at `ghost_add` and the later parts are renumbered (the old `rounding-4` .. `rounding-7` are `rounding-5` .. `rounding-8`); since 8 November 2026 seven parts: the file has about 1350 mutants, the coverage pass costs about 200 minutes in every part (a CI measurement: 201 min for 147 tests, 196 min for the other half, with 23-26 s per mutant after it) and one half alone needed about 340 and 570 minutes, past the job's 350. The cuts balance an estimated mutant count per method (calibrated on the two halves' 497 and 849 mutants), about 130 to 220 mutants per part, an estimated 265 to 300 minutes each: a margin of about 14 % on a slow runner. Every part keeps the break threshold 59 of the whole shard until its own full run gives a reason to change it. Why not `coverage-analysis` all or off: `all` was still capturing after 45 minutes on a 53 s suite, `off` had 32 timeouts in 47 mutants (the timeout window comes from the uninstrumented initial run, shorter than the instrumented suite), so every survivor became a "killed" timeout) | `MeshRoundingRepairTests`, `MeshRoundingRepairStrategyTests`, `ExactMeshBooleanTests`, `ExactBooleanSurvivorTests`, `ExactBooleanIssueCasesTests`, `ExactBooleanByDesignTests`, `SafeRoundingBoundTests`, `ExactBooleanPropertyFindings` (the displacement bound); `rounding-8` (until #513 `rounding-7`) also the tests of the Exact Boolean 2.0 changes in its span (`set_vertex` to the end): `ExactBooleanFarComponentTests` and `ExactBooleanScaleDisparityTests` (the tolerances of the largest component, the `ScaleDisparity` guard of `remove_tiny_components`) and two `RoundingExactPairsTests` (the exact flag a position write clears), without the `FoldedCluster` case (9 s of the 11 s), 184 tests, about 42 s of suite time instead of 32 s (not `RoundingTinyComponentTests`: its `Task.Run` with a time limit would leave a mutant that hangs spinning in Stryker's shared test host). Since 17 November 2026 (#1034) parts 1, 10 and 5 also run `ExactMeshImprintSliverStageTests` (the rule-locked parts of split edges and the final stage where they follow a contraction: the fields, `Apply` and `try_collapse`; 32 tests, about 3 s). Until 9 November 2026 `rounding-7` ran the 19-term union of every rounding test (229 tests, 73 s): its coverage pass was still running after 262 minutes and the job never reached its mutants (master run 42567558219); `MutationConfigTests` pins the shared filter and these extras) |
| `boolean-1` .. `boolean-9` | `mesh_ops/ExactMeshBoolean.cs`, split at `EdgeTable.Build`, `far_term`, `verify_traced`, `corner_box`, `plane_side_abs`, `snap_half`, `tree_decides` and `orient3d_filtered` (boolean-8 and -9 were cut from the range of boolean-6 on 22 November 2026 for #1370: its 851 mutants projected to 433 min against the 350 min limit; they start with boolean-6's test filter and break threshold until each has its own first score; since 20 November 2026 `boolean-1` (`prepare_sheet`, the roles in `Compute`) and `boolean-2` (`label_sheets`) also run `ExactBooleanSheetTests`, which are not in the coverage-based sets until `coverage_select.py` is run again; since 15 November 2026 seven parts of about 330-390 covered lines each, with the coverage pass fixed above; before: four parts at `open_winding_per_patch`, `trace_clusters` and `front_winding`, whose capture with the whole class list did not finish in the job's 350 minutes, #881, #883) | coverage-based sets of 7 to 15 test methods or theory rows each, 0.5 to 8.8 s plain (section "Coverage-based test sets"). First CI run (run 43696797761, 15 November 2026, #913; Stryker time, tested mutants, score, break = the score rounded down less two points, low = break + 2): `boolean-1` 9 min, 364, 53.51 %, 51; `boolean-2` 50 min, 514, 54.86 %, 52; `boolean-3` 86 min, 380, 46.04 %, 44; `boolean-4` 36 min, 791, 60.00 %, 58; `boolean-5` 164 min, 683, 88.31 % (284 of them timeouts), 86; `boolean-6` 200 min, 818, 50.49 %, 48; `boolean-7` 36 min, 718, 61.91 %, 59. The sets come from line coverage, not from killers, so the scores are lower than the old 79; their survivors are tasks of the area's next PR, and the sets are refined from this run's kill report. Every shard has 252 compile-error mutants: Stryker's safe mode drops all mutants of `corner_point` (CS0170, a struct field read before assignment) and `open_winding_per_patch` (CS0165) after one mutant there fails to compile, so those two methods are not mutation-tested |
| `arrangement-1` .. `arrangement-4` | `mesh_ops/ExactMeshArrangement.cs`, split at `build_triangles`, `candidates` and `triangulate_touched` (since 8 November 2026 `arrangement-2` is three shards: on #403 it had 1375 mutants, its coverage pass took 71 min and the job was cancelled after 350 minutes, 272 of them testing; each part keeps the break threshold 72 until its own full runs give a reason to change it; since 16 November 2026 the term is the class itself, `ExactMeshBooleanTests.`: as a substring it pulled in 11 classes named after it, 131 of 198 s, and the capture of all four parts ended in the job's timeout. Local run of `arrangement-3`: capture 31 min, 95 min in all, 86.7 % against break 72; the excluded classes, run alone against its 67 survivors, took a 2 h 52 min capture and killed 31 to 38 of them, all by three tests, which `arrangement-3` names: `Issue710.TinyCubes_UnderSimilarity`, `Traced.Traced_SameThresholdsAsOwnRays_ExceptWithinTheBoundOfAHalfInteger` and `Traced.Traced_SerialEqualsParallel_RepeatedAndReused`) | `ExactFilterBoundTests`, `ExactArrangementScalingTests`, `ExactMeshBooleanTests`, `ExactBooleanEdgeOrderTests`, `ExactBooleanBuildingBlockTests`, the `ExactVertices` tests, `BooleanPerformanceTests`, `ExactImplicitPointTests`, `ExactPoint3FixedWidthTests`, `ExactBooleanPairSearchTests`, `ExactTouchOnlyCoplanarTests`, `ExactPlanesFixedWidthTests` |
| `planar` | `mesh_ops/ExactPlanarSimplify.cs`, `mesh_ops/ExactTriangulation2.cs` | `ExactPlanarSimplifyTests`, `ExactTriangulation2Tests`, `ExactBooleanBuildingBlockTests`, `ExactMeshBooleanTests` (the class itself, trailing dot) |
| `cells` | `mesh_ops/ExactMeshCells.cs` (layer B of the sheet role: the local cells of the arrangement's pieces joined around the edges by the exact radial order, and the labelling of them from the sheet's marks; since 20 November 2026; one small file, the weekly group; the labelling in `ExactMeshBoolean.label_sheets` is mutated by the boolean shards, whose coverage-based sets (`coverage_select.py`) have to be refreshed to include `ExactBooleanSheetTests`; first full run (workflow_dispatch on the PR branch, run 44998443431, head edde8202, 22 November 2026): 81.05 % (365 killed, 7 timeouts, 82 survived, 8 without coverage; 454 mutants tested), so `break` 79 and `low` 81: the score rounded down, less two points; the survivors that remain are classified in the PR of the sheet role) | `ExactBooleanSheetTests`, `ExactMeshCellsTests`, `ExactBooleanRadialOrderTests` |
| `partition-1` .. `partition-7` | `mesh_ops/ExactMeshPartition.cs`, split at `find_mask_id`, `run_rounding_pipeline`, `tri_runs`, `pair_nonmanifold_shell_edge`, `try_coupled_edge_collapse` and `pick_absorption_target` (exact conformal multi-material partitioning and Policy R2 coupled rounding, docs/design/EXACT_MESH_PARTITION.md; exact code under `mesh_ops/ExactMesh*.cs`, weekly group; placeholder thresholds break 86, low 87, high 90 in each part until the first full runs on master; new shards: GATE ON MASTER). Split because the whole-file shard stopped early on master (run 46662581692: 2353 mutants to test, 132 started after 30 minutes, projected 523 minutes against the 350 minute limit; 625 more were compile errors, CS0165 on `matBox` and `groupsB` in `audit_rounded_orientations` and `try_absorb_thin_defect_cells`, which Safe Mode dropped whole; the two locals are initialised since, owner 2026-12-01, and a local mutant listing gives 2914 mutants to test, 237 compile errors of single mutants and no Safe Mode). The cuts balance the 3513 created mutants of that listing, each weighted alike: `suggest_split.py` estimates 662 minutes of testing at concurrency 2 for the whole file and 125 to 171 minutes per part with the overhead | `ExactMeshPartitionTests` |
| `tolerance-band` | `mesh_ops/ToleranceBandBoolean.cs` (3-valued supervaluation / Kleene K_3 interval Booleans, docs/design/TOLERANCE_BAND_BOOLEAN.md; exact-code rules `RS0030` / `G3E0001–G3E0003`; placeholder thresholds `high: 85, low: 80, break: 75` are unmeasured and will be set from the first milestone run on master under #2144) | `ToleranceBandBooleanTests` |
| `fixed` | `math/FixedPoint3.cs` (the arrangement's fixed-width exact points and their arithmetic; a shard of its own, so that its score does not mix with the threshold of `stryker-config.json`) and `math/ExactLimbSigns.cs` (the classification's sign stages and the arrangement's last Orient and InCircle stages on stack limbs, built on that arithmetic; docs/design/EXACT_LIMB_SIGNS.md) | `ExactPoint3FixedWidthTests`, `ExactLimbSignsTests`, `ExactLimbSignsTestsPlanar`, `ExactBooleanBuildingBlockTests`, `ExactPlanesFixedWidthTests` |
| `generated` | `math/Generated/IndirectPredicates.cs` (the generated indirect predicates, docs/design/INDIRECT_PREDICATES.md; with the filter (#250) 94.94 %, 826 of 870 killed; the survivors: 26 that only shrink the filter's bound (its magnitude path; no input reaches the slack, the derivation and the constant tests guard it), exception texts, comparisons at equality that cannot occur, the always-exact path; break 92), and `math/Generated/DoublePredicates.cs` (the generated monomial kernels of the exact predicates on doubles, docs/design/EXACT_FALLBACK_MONOMIALS.md; that file alone, local run 2026-11-13: 518 mutants, 506 killed, 12 timeouts, none survived; 52 are marked in the generated code with their reason: 29 that change no result (`>>` against `>>>` on unsigned operands, comparisons at an equality that cannot occur, `|=` against `^=` on a clear bit, a carry only tested against 0, more limbs than needed), and 23 real ones of the same mutator on the same statements (19 shift directions, 2 `|=` to `&=`, 2 comparison directions); a run without the marks killed those, and they are pinned as hand mutants at the generator (27 in all, each applied, the kernels regenerated, `GeneratedDoublePredicatesTests` must fail: all killed; the script and its output are on the branch `runs/exact-numbers`, `pr1/hand_mutants.sh`)) | `GeneratedPredicatesIndirectTests`, `GeneratedDoublePredicatesTests` |
| `predicates-1`, `predicates-2` | `math/ExactPredicates.cs`, split at `negate128` (459 and 456 mutants by the suggestion; since 23 November 2026, before part of `stryker-config.json`; break 86, low 88 (`predicates-1`) and break 88, low 90 (`predicates-2`) from run 45135032781) | `ExactPredicatesTests`, `ExactImplicitPointTests`, `ExactBooleanBuildingBlockTests`, `PredicateDifferentialTests`, `ExactPoint3ConversionTests`, `ExactOrient3dKernelTests` and the others of the filter of `stryker-config.json`, the same filter in all four configs |
| `adaptive` | `math/AdaptivePredicates.cs` (471 mutants; since 23 November 2026, before part of `stryker-config.json`; break 87, low 89 from run 45135032781) | the same filter |
| `box3` | `intersection/IntrExactBox3.cs` (the exact box decisions of the line, ray and segment classes with the oriented and the axis-aligned box, and the culling form of `DMeshAABBTree3`; an exact-code file of `.editorconfig`, so it is gated). Local full runs on 23 and 24 November 2026 (959 mutants, about 40 to 55 minutes): 57.56 % with the first tests of #1432, 66.12 % after the review rounds, 73.94 % with the edge tests of `IntrBox3FilterEdgeTests`, **76.83 %** (788 killed, 8 timeouts, 234 survived, 6 without coverage) with the corner-aimed rays and the `Prep`, ray-branch and non-solid tests; so break 74, low 76, high 90 until the CI run on master. The remaining survivors by direction: about 61 flip a strictness at a tie of computed values (same value, only the index of the winner differs, or the bound is certified either way), 7 are the loop bound `i <= 3` (the index 3 reads the same data), 19 are the finiteness sum, `Away` and the origin-inside test (a changed sign makes more cases take the longer route, or tests the same finite values), 55 are in `RayAabb` and `RayAabbMay` (comparison ties and the equivalent guards), and about 96 are in the exact route and the routing (a mutant that sends a case to the exact route gives the same answer). Mutants that shrink an error bound or a margin were the target of the edge tests: `Kind`, `TErr`, `Away`, `Verdict`, `Prep`'s exact-zero test of `eQ`, the margin `3 u (|tn| + |tf|)` (killed by rays aimed at corners and edges), the errors with only `eP` or only `eQ` non-zero; left: `eQ` of an axis-aligned box in a segment (only the internal `Find` takes a segment with an axis-aligned box: no public path), and the ties of the exact route. | `IntrBox3ExactTests`, `IntrBox3PublicApiTests`, `IntrBox3FilterEdgeTests` |
| `separating-axes` | `intersection/TriangleSeparatingAxes.cs` (the conservative "apart" test in front of the pair test of the rounding's full pair search, with its rounding margin; an exact-code file of `.editorconfig`, so it is gated: a PR that changes it keeps its incremental run). Break 95; first local run: see the PR | `TriangleSeparatingAxesTests` (soundness against exact arithmetic, the margin from both sides, the value of every term, underflow, UTM and extreme scales, values that are not finite), `RoundingSeparatingAxesTests` |
| `bisector-1`, `bisector-2` | `math/Generated/BisectorPredicates.cs` (the generated bisector predicates of certified remeshing, docs/design/BISECTOR_PREDICATES.md), split at `DetSitesNormal` (`MutationConfigTests` pins it; a regeneration that moves it moves the spans), and `math/ExactBisectorSoS.cs` in `bisector-2`. Local full run on 2026-11-28 (#1741; one run of the whole file took about 3 hours, hence the split): `bisector-1` 90.08 % in 85 min, break 88, low 90; `bisector-2` 86.79 % in 98 min, break 84, low 86 (break = the score rounded down less 2). Left: weakened filter magnitudes, the range-gate helpers, `nth_smallest` `<` / `<=` (equivalent for distinct ids). New shards: GATE ON MASTER | `GeneratedPredicatesBisectorTests`, `ExactBisectorSoSTests` |
| `rdr-1`, `rdr-2` | `mesh_ops/ExactRestrictedVoronoi.cs` (rdr-1) and `mesh_ops/RestrictedDelaunayRefinement.cs` (rdr-2): the restricted Voronoi diagram by exact clipping and the refinement driver of certified remeshing, stage 1b (docs/design/CERTIFIED_REMESHING.md 14.9); one shard per file; thresholds from the local full runs (PR B of stage 1b): rdr-1 85.35 % (break 83, low 85), rdr-2 78.59 % (break 76, low 78) | `RestrictedDelaunayRefinementTests` |
| `ray-triangle` | `math/ExactRayTriangle.cs` (the exact ray-triangle decisions of `IntrRay3Triangle3`, `IntersectionUtil.Intersects`, every ray query of `DMeshAABBTree3`, `IsInside`'s crossing count and the exact winding of `VolumeSampleCells`: the point and direction forms, the symbolic perturbation, `LineDirection`, `SecondPoint`; an exact-code file of `.editorconfig`, so it is gated; #1685). Local full runs on 27 November 2026 (283 mutants, about 13 minutes each): 83.46 % with the tests of #1680 (212 killed, 42 survived of 254 tested; the other 29 compile errors or ignored), **93.85 %** (244 killed, 16 survived of 260 tested; the other 23 compile errors or ignored) after the tests of the non-finite guards, the in-plane rule of the perturbed ray and `LineDirection`'s exponent; so break 91, low 93, high 95 until the CI run on master. The survivors: 3 in the comparisons after an inequality test of the perturbation (`>` for `>=` after `!=`: equivalent), 1 the removal of the filter's early return (the exact stage gives the same sign), 3 in `LineDirection`'s finiteness guard (a boundary that gives the same exact multiple), and 9 in the spans of `SecondPoint` and `exponent` that the Z3 pilot `ray_second_point.py` pins (the range guard, the ScaleB boundary and the exponent's bit masks, which the point form's callers, tools and tests only, do not reach). | `ExactRayTriangleTests`, `ExactRayTriangleDirectionTests`, `RayTriangleExactDirectionRegressionTests`, `RayQueryScaleTests`, `RayQueryWatertightTests`, `SpatialQueryIssueCasesTests` |
| `ray-triangle-float` | `intersection/IntrRay3Triangle3.cs` (the double route of `IntrRay3Triangle3` and its error bounds, #1705: the D . N filter, the t gate and the barycentric gates that send a cancelling quotient to the exact one, the guard of a non-finite t, the power-of-two scaling, and the exact quotients; not exact code, so a PR runs it only with the label `mutation`; weekly group; since 1 December 2026). Local full runs (about 300 mutants, 6 minutes each): 66.08 % with the accuracy tests of #1981 alone (87 survived, 9 no coverage: the real rounding is far below the gates' worst-case bounds, so a gate that is too loose or too tight by a term passes them); with `RayTriangleRouteTests`, which pins the documented route bit for bit on inputs around every gate' threshold and at the ranges of the scaling (far origins, origins within 2^-1018 of a vertex where the gates' underflow term decides, huge and subnormal triangles, needles hit exactly on their long edge), **98.02 %** (247 killed, 5 survived); with the threshold tests of #2031 **99.21 %** (250 killed, 2 survived): break 97, low 99, high 100, set by the owner on 1 December 2026. Of its 5 survivors, three were not equivalent: `>` for `>=` in the D . N filter (twice) and `<` for `<=` in the gate helper `within` change the route only where both sides are equal, but there the double route (within its gate's bound, not correctly rounded) and the exact quotient differ in the last bits; `GatesMetWithEquality_TakeTheDoubleRoute_WithinTheBound` kills them with inputs that meet each gate with equality (D . N = 2^-26 S, D . N = 2^-900, and the t gate), and checks that the double t stays within its documented bound there (local full run with it: **99.21 %**, 250 killed, 0 timeouts, 2 survived). The other two, `>>>` for `>>` on a masked value and on a positive one, are equivalent but stay survivors: a Stryker disable filters by mutator category, not by replacement, and their statements also hold the killed `Bitwise` mutants `| 0x7FF` and `<< 52`, which a disable would drop with them. Disabled, each with its reason in the file: the barycentrics of the static `Intersects`, t computed and discarded in the barycentric-only exact call, the body of the `D . N = 0` branch that no hit reaches, the sign of zero and the reflection through the origin in the integer conversion, the `||` of `ScaleExponent`'s guard (m = 0 and a non-finite m: no hit reaches either), and the subnormal exponent path's `/ 2^64`, `<<`, `>>>` and `+ 64` (any of these scalings of a subnormal triangle gives the same doubles) | `RayTriangleRouteTests`, `RayTriangleTiltedShallowTests`, `RayTriangleShallowParameterRegressionTests` and the filter of `ray-triangle` |
| `snaprounding` | `comp_geom/SnapRounding2.cs` (the snap rounding grid `SnapGrid` and `SnapRounding2.Apply`: exact tests and their double filters; an exact-code file of `.editorconfig`, so it is gated; weekly group; since 24 November 2026. First full run on master (run 45596292484, 25 November 2026): 68.35 %, 650 survived, 81 no coverage; thresholds break 66, low 68, high 75, set by the owner on 25 November 2026 (placeholder before: break 86, low 87, high 90); the survivors are tasks of the area's next PR) | `SnapRounding2Tests`, `SnapRounding2IndexTests`, `SnapGridPixelFilterTests`, `Meshing2SnapGateTests`, `QualityMesh2SnapDegenerateTests`, `Meshing2OracleSnapMarkerTests`, `QualityMesh2OracleRestoreTests`, `QualityMesh2ToleranceLimitTests`, `QualityMesh2PairKeyHashTests`, `QualityMesh2CollapsedRingDomainLibraryTests`, `ConstrainedDelaunayMesh2Tests`, `SnapRounding2MeetsGuardTests` (the only test that kills the 2^29 guard mutant), `ConstrainedDelaunayMesh2BundleTests`, `...CavityTests`, `...NodingCapTests`, `...OverlapTests`, `Meshing2OracleReportedProvenanceTests`, `QualityMesh2DroppedPartDiagnosticTests`; not `QualityMesh2GradingLibraryTests` (10 s for its calls of the snap) |
| `quality-maxangle` | `comp_geom/QualityMesh2AnglePredicates.cs` (the exact maximum-angle predicate of `QualityMesh2.MaxAngle`: filters, the exact `BigInteger` fallback and the 2^-45 refine margin; an exact-code file of `.editorconfig`, so it is gated; weekly group; placeholder thresholds break 86, low 87, high 90 until the owner sets the final ones after the first full run on master) | `QualityMesh2MaxAngleTests`, `Meshing2OracleTests` |
| `quality-relocate` | `comp_geom/QualityMesh2.cs`, five narrow spans over the maximum angle's code (`MutationConfigTests` pins their first and last lines): the phase switch in the refinement loop, `RelocateForMaxAngle` to the end of `RelocationPass` (with `StarLargestAngleCos`, `CornerCos`), `BadByMaxAngle`, the guard line of the Voronoi candidate in `SplitTriangle`, and `MaxAngleCandidate` with its helpers (#1999, #2014; not exact code, so not gated; weekly group; since 1 December 2026; local run 85.29 % (261 of 306) at 71ab5688 after the tests below, hosted run 46718265298 (481c04e1): 83.33 % before them; thresholds by the owner's rule for a new shard, break = score - 3 rounded down: break 82, low 84, high 85; the first full run on master confirms them; after an edit of the file `python3 tests/mutation/resplit.py check` finds shifted spans and `apply` rewrites them from the NarrowSpans lines). Survivors left by design (each checked by hand on 312 to 900 procedural inputs, 2026-12-01): (a) no behaviour to observe: the cancellation check inside a pass (every 256th vertex: the check at the start of the next pass or the refinement's own check throws anyway), the `break` after an empty pass (a further pass of nothing), the `--moved` count (only compared with 0), the search cap `<= MaxAngleSearch` (the cap is reached thousands of times in the probes, and a 65th triangle never changes the winner) and the guard `r2 > 0` / infinite; (b) equivalent or near-equivalent: `sa >= 0` and `nl >= 0` (a zero weight or edge only adds a NaN candidate, which `Usable` rejects), the inward flip of the apex normal (a counter-clockwise star's normal already points inward), `c == p0` and `Usable` before `nc > best` (such a candidate cannot raise the cosine), `nc >= best` and `<= bound` in `Within` (exact ties of rounded values), `j < i` (a triangle is not its own neighbour), `Seg[e] > 0` (segment 0 is never crossed in the probes), `bestRadius > 0` (a fit candidate has a positive radius), `NextGeneration` before the candidates (each candidate's score takes its own generation), the `required` branch of the relocation and the `oldBelow` count (`newBelow > oldBelow` is implied by the guard after it, which rejects a triangle that was not below before), the `exempt.Clear()` of the grid switch (no difference on 400 seeds), `Orient2d <= 0` and `Usable(x)` of the candidate fit (no probe input reaches them), the guard's `hasMax` / `tryOffCentre` (implied by `BadByMaxAngle` and by the call site) and its `off` / `voronoi` flags (the kernel never refuses a fit candidate); the mutants that the procedural inputs do tell apart are pinned in `QualityMesh2MaxAngleRelocationTests`: `MutationShard_PinnedRows`, `MutationShard_NoRing_Rows`, `MutationShard_SnapGrid_Rows`, `DegreeCap_FiveToEight_Pinned`, the counters of `TwoPhases_GradedInput_BoundsMet_CountPinned` and `Relocation_CancelledDuringTheFirstPass_ThrowsAtTheNextPass` | `QualityMesh2MaxAngleTests`, `QualityMesh2MaxAngleCandidateTests`, `QualityMesh2MaxAngleRelocationTests` |
| `quality-coarsen` | `comp_geom/QualityMesh2.cs`, four narrow spans over `CoarseningRounds` (#1989, #2019, #2059): the round loop with the idle rule's use, `IdleRound` and `LiveSteinerCount`, the frontier of `CoarseningLocalSmoothing` (`coarseDirty` to `FlushChanges`), and `OdtSmooth` to the end of `TrySift` (with `NewTriangleWithinBounds`, `SiftPass`); weekly group; since 1 December 2026; hosted run 46718265298 (481c04e1): 86.42 %; break 83, low 85, high 86 by the same rule | `QualityMesh2CoarseningTests` |
| `envelope-1` .. `envelope-4` | `mesh_ops/PolyhedralEnvelope.cs`, split at `Builder.add`, `bit_length` and `ContainsTriangle` (since 8 November 2026 four shards: the whole file had 687 mutants, each running all 15 tests (`coverage-analysis` all) with a 30 s additional timeout, and the job was cancelled after 350 minutes; the polyhedral envelope, docs/design/ENVELOPE.md 4.4). First CI measurement (run 42474504758, 8 November 2026): `envelope-1` 82.18 % (138 killed, 5 timeouts, 30 survived, 1 no coverage), `envelope-2` 76.30 % (121 / 11 / 34 / 7), `envelope-3` 87.61 % (94 / 5 / 13 / 1), `envelope-4` 77.69 % (187 / 1 / 48 / 6); break 80, 74, 85 and 75 (the score rounded down, less two points), low = break + 2. Killed without timeouts: 540 of 702, 76.9 %. The earlier break of 90 came from a provisional local score of an older file and older tests (#263, before `ContainsTriangle`: 385 killed and 96 timeouts of 494, 97.37 %, of which 19.4 points were timeouts; the killed share then was 77.9 %, the same as now). Stryker's timeout per run is 1.5 times the initial run plus the additional timeout; the oracle test `ContainsTriangle_MatchesOracle` (141 s of the suite's 183 s) widened that window from about 75 s to about 305 s, so mutants that only slow the BigInteger paths (filters, helpers, margins) now finish and survive instead of timing out as "killed". The survivors are mostly such performance or bound-slack mutants (as the filter bounds below); a few look like real gaps (the cube axis choice, `Math.Abs(d.y) < Math.Abs(d.z)`, `f > nf`, the `Orient3d > 0` of the output check) and are open. Each part runs 2 to 4 hours on a runner, the coverage pass 20 to 37 minutes of it) | `PolyhedralEnvelopeTests` |
| `terrain-arith` | `math/ExactIntervals.cs`, `math/ExactSlopePredicates.cs`, `mesh_ops/TerrainSlope.cs` (terrain slope design, phase 1a: exact intervals and slope predicates; local run 88.65 % at #267; break 85) | `ExactIntervalsTests`, `TerrainSlopeOracleTests` |
| `terrain-kernel` | `math/ExactSlopeKernel.cs` (the exact slope kernel of phase 1a; local run 89.08 % at #283; break 85) | `ExactSlopeKernelTests` and the fast `TerrainSlopeDesignTests` cases named in the filter |
| `terrain-overlay` | `mesh_ops/TerrainSlopeOverlay.cs` (phase 1b, the symbolic overlay with the terrain; local run 97.06 % at #285: 2 equivalent survivors, the SoS x tie-break that differs only for zero-length edges; break 90). That score and the master run of 14 November (97.30 %: 395 killed, 326 timeouts, 1 survived) were mostly timeouts; the gate run 44013112256 (17 November, after `exclude_other_sources.py`) gave 66.13 %. With the volume, bound, invariance and accuracy classes added to the filter (17 November), a local run with the CI configuration gave 96.09 % (573 killed, 139 timeouts, 13 survived, 16 no coverage; 83 minutes, 4 cpus), but none of 16 random timeouts was real (each applied by hand: the filter passes in about 30 s), so the score without them is about 77 % (573 of 741). The break is open (an owner decision); the survivors include guards that only save work (`NearBox`, the box tests, the bound expansions), the timings of `PhaseSeconds`, `FaceOf` (not read by the library) comparisons at SoS ties that cannot occur, and sign tests of the face construction that the tests do not pin (open tasks) | `TerrainSlopeCatchLineTests` without `RandomTerrains`, `TerrainSlopeVolumeTests`, `TerrainSlopeCatchLineBoundTests`, `TerrainSlopeCatchLineInvarianceTests`, `TerrainSlopeAccuracyTests` |
| `geodesic-1`, `geodesic-2` | `mesh_ops/ExactMeshGeodesicDistance.cs` (the certified geodesic test oracle, docs/design/GEODESICS.md 6b), split at `Add` (one part did not finish within a local 2-hour limit: 717 mutants, 122 min projected). First local runs (13 November 2026, net10.0, 4 cpus): `geodesic-1` 98.64 % (190 killed, 172 timeouts, 0 survived, 5 no coverage; 43 min of testing after a 24 min coverage pass), `geodesic-2` 96.47 % (130 killed, 225 timeouts, 0 survived, 13 no coverage; 53 min). Most timeouts are mutants that disable pruning, so the window count explodes until the time limit: killed without timeouts 51.8 % and 35.3 %. The uncovered mutants are guard paths (the degenerate corner angle, the fan walk at a boundary, the compaction of dead windows, the failure exits of the frame change, terminal windows of continuation-free inputs) the guards added by the exact-code review of 15 November, `Result.LowerBoundMissing` (a vertex with finite Upper but no Lower) and the fan-count check in `VertexKind` (a fan walk that stopped early), which no valid manifold input reaches and which are expected to stay uncovered, and the edge relaxation of Upper, which is redundant on every test mesh (removing it fails no test, also not the edge-fixpoint property test; kept as a sound safety net). Break 96 and 94 (the score rounded down, less two points), low = break + 2 | `ExactMeshGeodesicDistanceTests` |
| `geodesic-polyhedral-1` .. `geodesic-polyhedral-5` | `mesh_ops/PolyhedralGeodesicDistance.cs` (the public plain-double polyhedral geodesic distance and its error bounds, docs/design/GEODESICS.md A.7 and A.10; #1965), split at method boundaries into five parts that each finish within 2 hours locally (the whole file has 1530 mutants without the compile errors, about 4.5 hours of testing at 10.7 s per mutant on 4 cpus, plus a coverage pass of about 18 minutes per shard): lines 1-252 (`Compute`, `Run`), 253-378 (the geometry, `Place`, the side frames, the emission), 379-623 (`PopMin` to `Propagate`; 450 mutants), 624-740 (`MakeChild`; 273) and 741 to the end (the bound functions `OpeningCharge`, `HopError`, `DirectionError`, `EmissionError`, `CollapseErrors`, the openings; 299); the first two together have 508. Not exact code: a PR runs it only under the label `mutation`, master weekly. The filter names the seven test classes of the class (`FullyQualifiedName~` of a method prefix cannot name a file); the scaling tests of other classes (`MagnitudeRobustnessTests`, `MetamorphicBugHunt2Tests`) are not in it. Thresholds: the placeholder break 86, low 87, high 90 of the PR; the first local runs are in `local-results/` and the PR (#1965), and the first full run on master seeds the baselines and is the gate | `PolyhedralGeodesicDistanceTests`, `PolyhedralGeodesicBoundTests`, `PolyhedralGeodesicPathTests`, `PolyhedralGeodesicSliverTests`, `CoverageGate2DPolyhedralGeodesicTests`, `CoverageGate3PolyhedralGeodesicTests`, `CoverageGate3PolyhedralGeodesicGrowthTests` |
| `hausdorff` | `mesh_ops/MeshHausdorffDistance.cs`, `queries/TriangleDeviationBounds.cs`, `queries/CertifiedTriangleBounds.cs`, `queries/CertifiedPointMeshDistance.cs` (the certified Hausdorff bounds, #738, #740, #742; not part of the exact mesh pipeline, but a shard of the same job. The filter keeps the fast tests of the certified bounds: the whole area's 167 tests, 68 s of suite time, were still in Stryker's coverage pass after 2 hours locally, so the dense-sampling, scale and large-mesh tests are left out (79 tests, about 16 s). First CI run (run 43559626690, 14 November 2026, 184 minutes, 1379 mutants): 62.66 % (828 killed, 115 timeouts, 436 survived; survivors by file: MeshHausdorffDistance 174, TriangleDeviationBounds 148, CertifiedPointMeshDistance 87, CertifiedTriangleBounds 27); break 60 (the score rounded down, less two points), low 62. A local run was not possible in the cloud session. The survivors are open: tasks for the area's next PR) | `CertifiedTriangleBoundsTests`, `HausdorffCertifiedUpperTests`, `HausdorffDistanceTests` without its three slowest, `HausdorffPatchBoundTests` without its three slowest, `HausdorffRoundingTests`, `HausdorffSymmetricBudgetTests`, `MeshDeviationTests` |
| `solid-pipeline-1` .. `solid-pipeline-5` | `mesh_ops/SolidBooleanPipeline.cs`, split at `compute`, `SeparateSelfContactsChecked`, `closed_and_consistent` and `IsFinite` (the opt-in pipeline of input check, exact boolean, guarded reduction and final check; not exact code, so no merge gate: the weekly group, incremental on PRs where a baseline fits). Since 28 November 2026 five parts of the former single `solid-pipeline` (1752 mutants, 216k characters), each with the filter below and the old break 75 / low 77 / high 85 until its own first full run on master sets it (do not lower any threshold): the single shard scored **64.06 %** against break 75 in the master run 46073670078 (master 20116116) and in the run 46108477462 (master 776fb2ec) stopped early ("127 of 1752 mutants started after 40 min, projection 463 min over the 350 min limit"). The score fell because the filter missed five newer test classes (`SolidBooleanPipelineVerificationTests`, `...GridAfterRoundingTests`, `...GridBeforeFallbackTests`, `...GridBeforeFallbackEnumTests`, `...InventedSurfaceHoleTests`: 456 tests in 26 s, 628 in 29 s with them; `...SelfContactTests` was already in); the run time is the file's size: 463 minutes for 1752 mutants is 0.26 minutes each, so a part of about 400 mutants finishes in about 105 minutes plus the build and the coverage pass. There is no report of a full run to weigh the mutants by (`suggest_split.py` needs one), so the cuts balance an estimated mutant count per method (operators, comparisons, literals, statements and branches, scaled to the 1752 of the run; the numbers are an estimate): `compute` alone is about 380 mutants (22 %) and cannot be cut inside, so four parts would leave the largest at about 500 (28 %) and five at 380: part 1 (up to `compute`: the report and settings, `Compute`, the grid step and retry, `CellExponent`) about 290, part 2 (`compute`) about 380, part 3 (`SeparateSelfContactsChecked` to `DropThinInsideOut`: the self contacts, the exact normals and snapping, the thin-input measure) about 320, part 4 (`closed_and_consistent` to `RoundingVolumeExceeds`: thin solids, the cavity owner and winding tests, `InsideOutAdvice`, `runBoolean`, the invented-surface measure) about 380, part 5 (`IsFinite` to the end: `verify`, the rounding-volume floor, `repair`, the reduction and `FinalCheck`) about 380. The first full runs on master (workflow_dispatch) seed the five baselines and say whether a part needs another cut (`suggest_split.py` with the report) | `SolidBooleanPipelineTests` (the class itself, trailing dot), `SolidBooleanPairContactsTests`, `SolidBooleanPipelinePropertyTests` (CsCheck, net10.0) and the classes `SolidBooleanPipeline` + `InputGrid`, `ThinSolid`, `ThinInput`, `Sheet`, `GridStep`, `CavityOwner`, `FinalCheck`, `ThinInsideOut`, `InsideOutPerInput`, `InsideOutExtent`, `ThinInsideOutReport`, `ResultKind`, `RobustRefusal`, `SelfContact`, `Verification`, `GridAfterRounding`, `GridBeforeFallback`, `GridBeforeFallbackEnum`, `InventedSurfaceHole` + `Tests`, `ExactBooleanOrientationNestingTests.Pipeline_`, `InsideOutAdviceTests`, `InsideOutAdviceInternalTests`, `RepairSelfIntersectionTests` |
| `mitered-offset-1` .. `mitered-offset-6` | `mesh_ops/MeshMiteredOffset.cs`, split at `compute_in_work_frame`, `extract_welded_work_mesh`, `link_umbrella_tris`, `collect_violated_endpoint_planes` and `try_strict_cone_axis` (the mitered offset and sheet thickening of #1763; not exact code, so no merge gate: the weekly group, incremental on PRs where a baseline fits). 3082 mutants in the file (2305 to test); the cuts balance an estimated mutant count per method, since the whole-file local run stopped at the 2 hour limit of the session before its report. Thresholds from the first full run on master (run 46990858961, below: break = score - 3 rounded down, low = break + 2). The dual-cone fallback of `emit_vertex_corner_clipped` is not reachable with 4-degree knife wedges or saddle corners: open | `MeshMiteredOffsetTests`, `SolidBooleanPipelineTests.ThickenOpenSheet`, `DocExamplesTests.MiteredOffsetExample` |
| `exact-winding` | `spatial/ExactWindingCache.cs` (the default `DMeshAABBTree3.WindingNumber` since #1294: the boundary reduction, the coupled Antipodal edge angles with their error bounds `numErr` / `denErr` in `finish_edge_angle`, the row sweeps; not on the exact-code list, so no merge gate: weekly group, incremental PR runs). First local run (22 November 2026, 99 min, 1319 mutants, tests of the first config): 65.77 % (760 killed, 20 timeouts, 309 survived, 97 without coverage); break 63, low 65 (the score rounded down, less two points). Survivors by method: `rescale_diff_2d` 74, `scaled_d_factor` 56, `rescale_pow2` 30, `on_open_edge_angle_x` 26, `build_node` 22, `finish_edge_angle` 22, `CollectLineCrossingsX` 17, `EvaluateFullRowX` 16, `GetHashCode` 16 (hash mixing, equivalent), `on_vertex_angle_x` 14, the rest below 13 each. The extreme-scale rescaling and the vertex / open-edge limits are the open part (tasks of the area's next PR); the error-bound clauses are killed (`numErr`, `denErr` of the fast and of the rescaled path, `ExactWindingCacheInternalTests`: oracle, branch-cut noise, open-edge noise, rounded differences) | `ExactWindingNumberTests`, `ExactWindingCacheInternalTests`, `FastWindingExpansionUsedTests`, `WindingNumberTests`, `WindingEdgeCaseTests` without `Boolean_IdenticalInputs` |

The job log shows a progress line every 10 minutes (`run_stryker.sh`: the test runs started, counted from the per-run log files Stryker writes with `--log-to-file`, against the mutants to test), so a shard that will not finish within the job's 350 minutes is visible before it is cancelled. Stryker's own progress reporter prints nothing without a terminal, and the dots reporter nothing either (tried on 8 November 2026). The coverage pass is silent: `--verbosity debug` / `trace` log no line per test during capture (the test host logs batches, not tests), so the ticker only shows its elapsed time. The Stryker logs are uploaded as an artifact with `if: always()`. A shard whose projection after the capture is over the limit by 15 % on two ticks in a row is stopped early (exit 3, `StrykerOutput/stopped-early`, reported in the job summary).

On a pull request, the workflow's `changes` job starts `exact-mesh` only if one of these files, their tests or
the configs changed (not this README) (and `exact-arithmetic` only for its own files); schedule and "Run workflow" start both. A new
test class for these files goes into the filter of its shard, the workflow's `paths` and the `mesh` pattern of the
`changes` job. The job also prints the surviving and uncovered mutants to its log (step "Surviving mutants").

Things to know:
- **Stryker instruments the whole library**, not only the mutated files (about 97 000 mutants are created and all
  but the shard's are then ignored). The tests run on instrumented code, so a shard takes 1 to 5 hours on a
  GitHub runner, most of it in the boolean tests. Locally, `dotnet stryker --config-file stryker-mesh-<shard>.json`
  in this directory.
- **The splits are character offsets**, not lines: Stryker.NET reads `File.cs{a..b}` as a text span. A file with
  several shards (`rounding`, `boolean`, `arrangement`, `envelope`) is cut at the start of a method each (the first
  attribute or comment line above it, as `MutationConfigTests` reads it, which lists the method of every split in
  `SplitMethod`); the shards meet there and the last one runs to the end of the file (`1000000`). A mutant that
  reaches over a split point (a block around the method start) is left out of both parts, which is why the cut is at
  a method start. Every shard of a file has the same test filter and break threshold unless its own full runs give a
  reason to change them.
  **Any edit before a split point moves every later offset**, so after a larger change to the file the test fails
  until the offsets are moved back to their methods. Since 2026-11-13 such an edit of the configs (only the spans move)
  runs those shards incrementally (`select_shards.config_edit_moves_only_spans`, `incremental.plan`); before, every
  shard of the file ran in full. Still keep the number of parts small (each repeats the build and coverage overhead),
  and choose the cut points with
  [suggest_split.py](suggest_split.py) from the report of a full run (below).
- **`suggest_split.py`** (a manual tool, nothing in CI runs it; tested by `test_suggest_split.py`):
  `python3 suggest_split.py <report> mesh_ops/File.cs --parts 3` or `--target-minutes 150`. The report is the JSON
  report of a full run (the cached baseline `stryker-report.json` or the artifact's `mutation-report.json`). It weighs
  each mutant by its status (a timeout costs `timeout-ratio * b + additional-timeout` seconds, a survivor `b`, a killed
  mutant `0.3 b`, an uncovered one nothing; `b` is the covering tests' time, 10 s by default, 8 to 20 s measured), cuts at
  method starts so that the longest part is as short as possible, and estimates each part as its testing time over the
  concurrency plus the overhead of build and coverage capture (60 minutes). The estimate is a model: look at the real
  time of each part after the split and move an offset if needed. Each extra part repeats the overhead (56-71
  minutes of coverage capture for the arrangement), so more parts are not better than needed; the target is a part
  well under the job's 350 minutes (about 150), because the run time varies by a factor of two between runners.
  After a split: add the method to `SplitMethod` in `MutationConfigTests`, the config, and the shard to the table.
- **What runs when a script changes.** `run_stryker.sh`, `incremental.py` and `baseline.py` are in every shard's real
  Stryker run, which the tests with a fake `dotnet` cannot see: a PR that changes one of them runs the shard `fixed`
  (the cheapest, about 30 minutes) in full as a representative, besides what its other files select. A bump of
  `BASELINE_FORMAT` runs nothing by itself (a PR that needs a baseline without one runs in full). `select_shards.py`
  and the test files run in the `changes` job of every workflow run, which the trigger paths start for any change under
  `tests/mutation/`. `run_stryker.sh` prints the runner's CPUs and memory at its start (a standard runner of a public
  repository should show 4 and about 16 GB).
- **Memory:** a mutant can make a loop allocate without end. `DOTNET_GCHeapHardLimit` (6 GB per process) and
  `concurrency: 2` turn that into an OutOfMemoryException in the test host (the mutant is killed); without them
  the first run lost its runner.
- **Timeouts** count as killed, and their number varies between runs: the first run of `ExactMeshBoolean.cs`
  (one shard, on a busier runner) had 215 timeouts and 85.5 %, the second (two shards) 63 timeouts and 71 %
  together; `arrangement-1` had 164 and then 263. A mutant that makes the boolean loop times out, and each
  timeout costs the test time plus `additional-timeout`, which is most of the run time of the arrangement
  shards. They use 10 s (`arrangement-2` took 5 h 14 min with 30 s, close to the job's 350 minutes, and 1 h 50
  min with 10 s, with fewer timeouts, 356 against 461: those mutants really loop). The other shards keep 30 s: with
  10 s, slow but finishing tests timed out, and timeouts that are not loops hide survivors (`rounding` went from
  10 to 108 timeouts and from 59.9 % to 72.6 %, `boolean-2` from 7 to 119 and from 65.6 % to 80.8 %). The thresholds are the score rounded down, less two
  points, and less half the share of timeouts in shards with many of them (`arrangement-1` 32 %,
  `arrangement-2` 43 %), so that a quieter runner that turns timeouts into survivors does not fail the job.

### Scores (October 2026)

Mutation score per shard (killed and timeouts over all tested and uncovered mutants), on GitHub runners:

| Shard | Before | After | Break |
|---|---|---|---|
| `rounding` | 54.1 % (370 killed, 17 timeouts, 264 survived, 64 no coverage) | 59.9 % (418 killed, 10 timeouts, 231 survived, 56 no coverage); 28 October, second pass: **62.8 %** (416 killed, 14 timeouts, 230 survived, 25 no coverage) | 59 (was 57) |
| `boolean-1` | 86.5 % (317 killed, 55 timeouts, 45 survived, 13 no coverage) | 80.0 % (334 killed, 10 timeouts, 73 survived, 13 no coverage); second pass: **87.7 %** (385 killed, 58 timeouts, 47 survived, 13 no coverage) | 79 (was 77) |
| `boolean-2` | 60.8 % (382 killed, 8 timeouts, 199 survived, 53 no coverage) | 65.6 % (454 killed, 7 timeouts, 161 survived, 81 no coverage); second pass: **89.3 %** (534 killed, 105 timeouts, 50 survived, 27 no coverage) | 79 (was 63) |
| `arrangement-1` | 83.0 % (516 killed, 164 timeouts, 113 survived, 26 no coverage) | 85.8 % (440 killed, 263 timeouts, 103 survived, 13 no coverage) | 67 |
| `arrangement-2` | 94.7 % (668 killed, 354 timeouts, 29 survived, 28 no coverage) | 95.2 % (566 killed, 461 timeouts, 24 survived, 28 no coverage) | 72 |
| `planar` | 60.0 % (348 killed, 12 timeouts, 189 survived, 51 no coverage) | 69.0 % (402 killed, 12 timeouts, 157 survived, 29 no coverage) | 67 |

"Before" is the first run with the existing tests (for the two boolean shards the run with the split; for the
arrangement the first run whose span matched), "after" the run with the tests below, on the merged master of
27 October. `boolean-1` went down: `ExactMeshBoolean.cs` changed in between (the classification of open input
was reworked), and its timeouts dropped from 55 to 10 (mutants that timed out before now finish and survive);
`boolean-2` has more uncovered mutants for the same reason (new code that no test of the shard reaches yet).
The scores vary between runs on the same code: a run of the arrangement shards with a 10 s timeout gave
`arrangement-1` 94.7 % (529 killed, 247 timeouts, 30 survived) and `arrangement-2` 95.2 %.

### What the survivors showed

New tests, written from the survivors:
- **`MeshRoundingRepairStrategyTests`** (`rounding`). The tests of the whole repair passed with the edge flip, the
  zip of two caps or the move of a cap's apex broken, because another edit or a later pass fixed the mesh as well,
  and no test looked at the counts (`Flips`, `Zips`, `Moves`) or at where the vertices went. Each edit now has a
  hand-built mesh where only it can fix the defect: the counts, the topology and the positions are checked. Also
  the removal of thin closed components against thick and open ones (`maxLength / sum` for `maxLength * sum`, and
  `||` for `&&` in the closed check, survived), and `Apply` twice.
- **`ExactTriangulation2Tests`** (`planar`). The class was only tested through the boolean, which never hands it
  collinear points, points on the outer edges or invalid input. Now: random grid points (many collinear, a third
  on the outer edges) and non-crossing constraints with exact integer predicates, checked against the definition
  of a constrained Delaunay triangulation (tiling, constraints present, locally Delaunay); a constraint across many
  edges; the documented exceptions.
- **`ExactPlanarSimplifyTests`** (`planar`): a box standing on another, turned by 45 degrees (the difference is
  the box: 8 vertices, every crossing point removed), and the retriangulated regions are Delaunay.
- **`ExactBooleanFilterTests`** (`boolean-2`). The floating-point filters of `ExactMeshBoolean` (`orient3d_filtered`,
  `plane_side_filtered`) were only reached through the booleans. Now: where a filter decides, its sign must hold
  for every exact input within the documented error of the doubles, at all corners of the error boxes, for points
  moved off the plane by growing powers of two (the first decided ones are close to the bound); it must decide for
  separated points, and not for tiny, NaN or infinite ones.
- The `ExactVertices` tests of `MeshRoundingRepairTests` cover the exact result coordinates (`ComputeExactVertices`,
  `ToInputExact` with scaled input): they were in no filter of the boolean and arrangement shards.

Groups of survivors that are equivalent or practically equivalent (no test for them):
- **Filter bounds** (`orient3d_filtered`, `planes_approx`, `segment_point` and the other bounds in
  `ExactMeshArrangement`): mutants that drop a term or shrink a factor of a worst-case bound. The bounds are
  Hadamard and Shewchuk bounds with margin; the corner tests above pass even with the input-error factor of
  `orient3d_filtered` divided by three. A wrong sign needs an input constructed for that worst case (as found for
  the InSphere permanent, see above). Mutants that make a filter decide wrongly by more are killed.
- **Performance only**: the point-location walk of `ExactTriangulation2` (its pseudo-random start, the step limit,
  the linear-search fallback), the dirty-triangle tree and the retry sets of `MeshRoundingRepair`, the
  `queued`/`pending` sets of the Delaunay flips, hash and key bit operations, `Counts` keys and statistics
  counters (`windingExactSides`, `LinearSearches`).
- **Guards that the preconditions or earlier checks make unreachable**: in `ExactTriangulation2.crosses` the
  shared-end test and `o1 * o2 >= 0` (with no point on a constraint a collinear end is never inside the segment),
  `s == 0` in `walk_crossings` (no vertex on a constraint), `sc < sd` against `sc <= sd` in `try_zip` (equal values
  returned before), the `tid < 0` undo of `try_zip`; in `ExactPlanarSimplify` the sign normalization of the plane
  (either sign is a canonical form), the orientation of a group (opposite orientations of one plane never meet in
  one fan of a closed result), the reverse direction in `is_link_edge`.
- **The pass loop of `MeshRoundingRepair.Apply`**: one pass more or less, or a sum of the counts that is zero
  for other edits, ends with the same mesh, because a pass without edits changes nothing.

Open (real gaps, not yet tested):
- `MeshRoundingRepair`: the contraction to the midpoint of an edge (both ends fail, the midpoint not). (`overlaps`,
  never called, was dead code and is removed: 30 of the shard's 56 uncovered mutants.)
- `ExactPlanarSimplify`: the convexity check before a Delaunay flip (`&&` for `||` survives: no test has a
  non-convex quad whose diagonal fails the incircle test).
- `ExactMeshBoolean`: the generalized winding numbers of open input (`front_generalized_winding`, the 1/2
  threshold), which another change is reworking; edges with more than two triangles (`pair_around_edge`, the
  order around the edge for ties); the fallback for rays through an edge (`front_winding`, no coverage).
- `ExactMeshArrangement` (`arrangement-2`): the clipping of coplanar triangles into each other (`clip_into`, `|=`
  against `&=`, the corner index), the strict and non-strict orientation tests of the segment crossings, and the
  padding and slack of the candidate boxes (larger boxes only cost time). A third of its mutants time out: a
  broken arrangement makes the boolean loop, which counts as killed but makes the shard slow.

**Second pass (28 October 2026, run 40623882573 on the master state).** Read from the job logs (step "Surviving
mutants"; the artifacts are not reachable from the cloud sessions):
- `rounding` 59.9 % (406 killed, 22 timeouts, 231 survived, 56 no coverage). 30 of the 56 uncovered mutants were the
  unused `overlaps` (removed in #185). New tests (`ExactBooleanSurvivorTests`): `Apply` on an empty mesh (the early
  return was uncovered), and an instance reused on another mesh: without `touched.Clear()` a thin closed component
  without defects was removed because the vertices with the same ids had been edited in the first run. Equivalent or
  practically equivalent, no test: `changed.Clear()` at the start (reassigned before its first read), `>=` against
  `>` on the sums of the edit counts (they only decide whether to recount the pairs, see above), `area(t) <= areaEps`
  (equal only when the area is exactly the bound), the dirty-triangle tree and `version` (performance only, see
  above). Not equivalent, but untested by design: the comparer of the sort of the defects (an order of equally
  plausible edits, a heuristic without a specified result). Open: `--pass` (the loop ignores `MaxPasses` and retries
  every defect in every pass; a test with `MaxPasses = 1` on a mesh that needs two passes would kill it), the stale
  boundary state on reuse with another mesh (`inputBoundary`, `inputBoundaryEdges`, `slidTowards`), the `-0.0`
  normalization of the position keys (`p.x + 0.0`), the bowtie and boundary guards of the contraction, the guards of
  `try_zip` and the moves (`fix_cap`, lines 839-915 of that run), whose effects need hand-built meshes per guard.
- `boolean-2` 65.6 %: the paths of open input that cannot be paired around an edge (`ConflictEdges`, the
  `append_triangle` fallback with copies of vertices, `can_add_edge`) had no coverage because `ExactBooleanOpenInputTests`
  was in no filter; it is now in both boolean shards. The exact midpoints of split edges (`ComputeExactVertices` where
  the surface is connected around both ends of a touching edge) had no coverage: `ExactBooleanSurvivorTests` checks
  them, also with two ends of different denominators. Equivalent: the filter bounds (see above), the `>>` against `>>>`
  of non-negative edge keys. Diagnostics only (public, unchecked): the `Counts` keys, `exactSides--`.
- The new boolean test classes (`ExactBooleanIssueCasesTests`, `ExactBooleanByDesignTests`) are in the filters of
  `rounding`, `boolean-1` and `boolean-2`.
- Scores of this pass (run 40682791644, master `88b9bc7` with these tests; table above): `rounding` 59.9 -> 62.8 %,
  `boolean-1` 80.0 -> 87.7 %, `boolean-2` 65.6 -> 89.3 %. Without the timeouts (killed over all): `boolean-1` 76 % and
  `boolean-2` 75 % (before 78 % and 65 %): the uncovered paths of open input are now killed, and the slower open-input
  tests turn more mutants into timeouts, whose number varies between runs. The thresholds follow the rule above (the
  score rounded down, less two points, less half the share of timeouts): `rounding` 59, `boolean-1` 79, `boolean-2` 79.
- **Bounds and boxes of the exact Boolean (#1423; `ExactBooleanBoundValueTests`, `ExactBooleanBoundValueFrameTests`,
  `ExactBooleanBoundValueProjectionTests`, in the filters of `boolean-2`, `boolean-4` and, for the grid of
  `CrossingGrid`, `boolean-5`).** A wrong box padding, scale, cell size or box index changes how many candidates a
  query visits or when a guarded fallback is taken, not the Boolean's result, so result tests cannot kill it. The value
  tests call `boundary_bound`, `box_distance`, `scaled_norm`, `sum_bound`, `gradient_bound`, `cluster_bound`, `piece_box`,
  `piece_cost`, `carry_bound`, `search`, `patch_winding`, `input_segment`, `LocalFrame.ToGrid`, `exact_difference`,
  `InPlane`, `SegmentProjection` (boxes, cells, `Project`, `Query`), `pierce_prefilter` and `CrossingGrid` (private ones by
  reflection, on the pieces of a computed union of two tilted boxes) and compare each value with an independent
  computation (the documented formula re-coded in the test, exact BigInteger arithmetic for the boxes and projections, a
  brute-force query, exact ties found by search). The mutants of those lines that still survive (counted from the
  Stryker runs of the PR; the master run 45299876025 had 302 survivors on them) are equivalent or harmless:
  - Ties of a `>=` against `>` (`d >= near` is killed by constructed exact equality; the remaining ones are `pe` tie
    `Math.Abs(d) > 2 dd`, the `Abs(side) > threshold` of `usable` and of the final test in `pierce_prefilter`, the
    cell index `t >= n - 1`, `t < 0` of `clamp`): a double that equals the threshold bit for bit, where both branches
    give a valid bound.
  - Terms below the resolution of a value test: `7e-16 * n1` in `slope` (1e-9 of it in the regimes where the slope decides),
    `margin ... + 1e-300`, `pad ... + 1e-300` of the patch query (only where the sum is 0): a change of at most 1e-9
    relative, under the factor 1.01 each bound carries; likewise the `(1 + 1e-12)` on the error in the `Query` pad of
    `CrossingGrid`. (The rest of that pad is pinned at 0.5 and 1.5 of it, the error term and the 1e-15 coordinate term
    each, by `CrossingGrid_Query_FindsACandidateAtHalfThePad_AndNotAtOneAndAHalfPads`; the `(1 + 1e-15)` of `corner_box` by
    `CrossingGrid_CornerBox_WidensTheErrorOfACornerCoordinateAtTheCentre`, on two octahedra about the origin, where a
    corner coordinate is 0 and `a - e` shows the margin.) (`m2 - e2` and `m1 - e1` in `dn` are not in this list, they are
    killed: they drop the product term 4 e1 e2 of `dn`, a relative 4 e1 e2 / dn of the slope, which is about 4e-10 for the
    smallest usable faces (`PiercePrefilter_KeepsTheSegmentsBetweenTheSlope...`: a dense scan of the doubles between the
    slope's threshold and the one without that term, run on a usable face of e / m = 4e-10) and about 6 % for a needle whose
    base face has e / m of a few percent (`PiercePrefilter_ANeedle...`: probes at 0.9 .. 0.99 of the threshold). In between
    the shift is a smooth, increasing function of e / m, so the probes that see it at 6 % see it at larger e / m too. For
    e / m above about 3 the mutants and the code agree: a face is usable only where its side values n . (v - a) exceed
    slope (|v|_1 + |a|_1) + margin, and n . (v - a) <= n1 D with D <= |v|_1 + |a|_1, so a usable face has slope < n1 <=
    6 m1 m2; slope >= 2.02 (e1 m2 + m1 e2) (the mutants' value too) then gives e / m < 3, and beyond it neither the code nor
    a mutant uses the face. `PiercePrefilter_AFaceFarFromTheOriginWith...` pins the e / m ~ 1 case on a tetrahedron far from the
    origin: no usable face, nothing dropped.)
  - `pad / Vector3d.One` in `patch_winding`: division by 1.0 is exact.
  - Guards whose fall-through gives the same value: `scaled_norm` (`m == 0 || NaN || infinite`: `ScaleB` and the square
    root of 0, NaN and infinity return the same; `>> 52` against `>>> 52`: the mask removes the sign; `e == -1023`: both
    scalings leave the same final rounding), `box_distance` (`sum <= 1e300`: the scaled norm equals the plain one where the
    squares do not under- or overflow; below, the plain norm underflows to a smaller distance, which only weakens the
    bound), `pe + px + py` against `pe + px - py` in `Project` (`|d| > 2 dd` bounds |px|, |py| below about 2.2e15 in exact
    arithmetic: |n_i| <= |x_i| + |r_i| and dd >= 2.3e-16 (max|x| + max|r|); the quotient can still be infinite if the difference
    n_i overflows, and then pe is infinite as well. So either the three are finite, and a sum of finite values with |px|, |py| <
    2.2e15 cannot overflow (pe + 2.2e15 rounds to pe unless pe is within 1e292 of the maximum, and then it still rounds to
    pe), or one is infinite or NaN, and then `pe + px + py` and `pe + px - py` are both infinite or NaN: both guards give
    the same answer),
    the early returns of `search` and the `Clear` calls of its `Heap` and `HeapKey` (a search ends only when the heap is empty,
    and the early returns come before the first push; verified by removing either call: no test fails, no input can), `old <= aq`
    ties, `carryBox ??` and the cached `return` of `piece_box` (allocation and recomputation of the same
    value), `if (sign > 0)` and `side >= 0` in `pierce_prefilter` (`side == 0` makes the face unusable anyway), the loop bounds
    `i <= v.Length`, `j <= v.Length` and `j - 1` (empty loops or duplicates of a face), `pass <= 2` and `return` in
    `SegmentProjection` (a third counting pass, the grid of an invalid projection, neither is read), the fast path
    `odIsExact` of `LocalFrame` (the same values, lever 4), `k <= 3` over a three-component vector (the indexer maps 3 to z),
    `cw >= 0`, `ch >= 0` in `CrossingGrid` (a zero width needs a degenerate triangle: its candidates are skipped).
  - **Not proven, listed as unproven (not as equivalent)**: `(a - av) - (bv - b)` for `(a - av) + (bv - b)` in
    `exact_difference`. With x = a - av and y = bv - b the exact error of the difference is x + y (TwoSum), and the mutant
    differs from the code only where x = y != 0 (the code then says "inexact", the mutant "exact"; x = -y != 0 cannot happen:
    an error of 0 makes bv = b and so y = 0). The claim that x = y != 0 never occurs has no proof here: 80 million random pairs
    over exponent differences of -60 .. 60 (31 000 with both parts nonzero, so the earlier "at most one part is nonzero" is
    wrong) and all pairs of the 3-bit and 4-bit formats of a 20-exponent window (sampled for 5 and 6 bits) gave no case with x = y
    != 0, so no pair where the two zero tests differ. `ExactDifference_*` tests the code against exact arithmetic on
    4 000 pairs and on grids of near-cancelling ones. Policy constants, accepted: the slack `1e-12 s` of the gradient bound
    (a sound change of it moves only the exact ties, which the tie tests build for the literal 1e-12) and the factor, the near limit
    and the winding pad are pinned by contract tests at 0.99 / 1.01 (0.999 / 1.001 for the pad) of the constant, not bit for bit.
  - **Killed, not harmless: `ws.Cost.Clear()` in `search`.** `PatchSearch` is one per worker and is reused across the patches
    and across the open meshes j, each with its own boundary `bb[j]`, while `piece_cost` caches by the piece index only. Without
    the clear, the second open mesh reuses the costs of the first boundary; with a nearer boundary they are too small, and
    pieces are decided on an accumulated variation that is too small (unsound).
    `Search_OnAWorkSpaceThatServedAFarBoundary_UsesTheCostsOfTheNearerBoundaryOfTheNextOpenMesh` fails without it (verified
    by removing the call: 0 expected, 3 decided). `ws.Acc.Clear()` is killed too (a stale entry with the same accumulated cost
    skips a piece's push, `Search_DecidesAPieceWhere...` fails without it); `Heap` and `HeapKey` are the harmless ones, above.
  - **Mirrors and properties.** Hand-derived bounds are tested twice: a bit-for-bit mirror of the derived formula (a change
    detector: such a bound changes only together with its derivation) and, where exact arithmetic allows it, a property that
    fails for an unsound bound (the exact corners in the box of `piece_box` and `corner_box`, the exact segment in the pad of
    `input_segment`, the exact length of the grid points in `boundary_bound`'s `Lengths`, the exact projection in `Project`,
    exact differences). The containment of `piece_box` cannot see a smaller `err` (the derivation is far more pessimistic than
    the actual rounding), so there the mirror is the detector. Each class says at its top which tests are mirrors.

Set `break` from a measured score as above and only raise it.

## UV parameterization (stryker-mesh-uv-*.json)

Seven shards of `parameterization/*.cs`, one or two files each (every file is mutated by exactly one shard; the pin
`UvShards_EveryParameterizationFileIsMutatedByExactlyOneShard` in `MutationConfigTests` checks it). They share one test
filter: the UV test classes `UVAtlasTests`, `ParameterizationTests`, `ParameterizationIssueCasesTests`,
`ParameterizationFlippedMapTests`, `FoldoverFreeTests` and `FoldoverFreeToleranceTests` (about 70 s of suite time).
`RobustnessSweepTests` (1197 tests) and `SymmetryInvarianceTests` (411) are left out on purpose: each mutant they cover
would run them, and CI runs them on their own. These shards are not exact code, so the merge gate does not apply: a PR
that changes them runs incrementally where a baseline fits, as the other shards do.

Local full runs (16 and 17 November 2026, container, net10.0, 4 CPUs, concurrency 2), with the break threshold set from
the score (rounded down, less two points; timeouts are 0.3 to 5 % of the mutants, so no halving):

| Shard | Mutated | Tested | Score | Killed / timeouts / survived / no coverage | Break (low) | Stryker time |
|---|---|---|---|---|---|---|
| `uv-atlas` | `UVAtlasGenerator.cs` | 258 | 69.37 % | 191 / 6 / 61 / 26 | 67 (69) | 17 min |
| `uv-charts` | `MeshChartSegmentation.cs`, `MeshDiscCut.cs` | 445 | 77.17 % | 352 / 13 / 80 / 28 | 75 (77) | 27 min |
| `uv-pack` | `UVPacker.cs`, `UVOverlap.cs` | 579 | 69.22 % | 386 / 30 / 163 / 22 | 67 (69) | 57 min |
| `uv-cones` | `ConeFlattening.cs`, `BoundaryFirstFlattening.cs` | 615 | 78.66 % | 490 / 4 / 121 / 13 | 76 (78) | 20 min |
| `uv-slim` | `SLIMParameterization.cs`, `ARAPParameterization.cs` | 579 | 82.17 % | 473 / 11 / 95 / 10 | 80 (82) | 46 min |
| `uv-foldover` | `FoldoverFreeParameterization.cs`, `LSCMParameterization.cs` (and since the spectral option, not in this run: `SpectralConformalParameterization.cs`) | 609 | 82.19 % | 515 / 2 / 92 / 20 | 80 (82) | 29 min |
| `uv-core` | `MeshParameterization.cs` (the shared `ParamMesh`, `ParamMath`, `ConstrainedQuadratic`) | 550 | 79.55 % | 455 / 4 / 91 / 27 | 77 (79) | 25 min |

Local full run of `solid-pipeline` (19 November 2026, Windows, net10.0, 12 CPUs, concurrency 2, with `InputGrid`,
`MinThickness` and `ThinInputs` merged), the break threshold set by the same rule: 711 mutants, 630 tested, **77.30 %**
(487 killed, 0 timeouts, 143 survived), break 75 (low 77), 47 min.
The survivors are mostly message texts (`StopDetail`, `Error`), the validation of the settings, the stage times and the
contact count of the report: tasks for the area's next PR.

Local full runs of `mitered-offset-1` .. `-5` (29 November 2026, container, net10.0, 4 CPUs, concurrency 2, two shards at a
time; the test filter of the table above, about 15 s plain), the thresholds set by the same rule (break = score rounded down
less 2, low = break + 2, high 80):

| Shard | Span (methods) | Tested | Score | Killed / timeouts / survived / no coverage | Break (low) | Stryker time |
|---|---|---|---|---|---|---|
| `mitered-offset-1` | the settings, `Compute` (validation, normalization, the world-coordinate check and repair) | 212 | 66.03 % | 164 / 9 / 39 / 50 | 64 (66) | 34 min |
| `mitered-offset-2` | `compute_in_work_frame` to `safe_diag` (the polyhedra, the boolean, `verify_result_distances`) | 465 | 65.68 % | 283 / 73 / 109 / 77 | 63 (65) | 77 min |
| `mitered-offset-3` | `extract_welded_work_mesh` to `canonicalize_coplanar_normals` (welding, the split into closed and open parts, `SegmentBvh`, orientation) | 486 | 69.94 % | 327 / 22 / 137 / 13 | 67 (69) | 51 min |
| `mitered-offset-4` | `link_umbrella_tris` to `emit_edge_wedge` (umbrellas, non-manifold sectors by exact radial order, prisms and edge wedges) | 426 | 63.43 % | 254 / 27 / 145 / 17 | 61 (63) | 41 min |
| `mitered-offset-5` | `collect_violated_endpoint_planes` to the end (the clipped corner polyhedra, `ConvexPolyhedron`, scaling) | 732 | 60.59 % | 488 / 4 / 240 / 80 | 58 (60) | 126 min |

126 minutes is too close to the job's 150 minute limit, so the span of that run is two shards since 29 November 2026: `mitered-offset-5` (`collect_violated_endpoint_planes` to `is_true_outer_apex`, about 311 of the 732 mutants by the estimate, but about 195 of its 320 survivors and uncovered mutants, which cost the most time) and `mitered-offset-6` (`try_strict_cone_axis` to the end: `ConvexPolyhedron` and scaling, about 421). Both keep the thresholds of the run above (58 / 60) until their first full run on master sets them.

Second round (30 November 2026, #1986: oracle tests of the corner polyhedra, the rim and the endpoint planes, and
`// Stryker disable once` comments on the equivalent mutants of the span; one shard at a time, same machine):
`mitered-offset-2` 63.22 % (349 killed / 0 timeouts / 126 survived / 77 not covered, 57 min; at its break of 63, where the
first run had 73 timeouts beside another shard); `mitered-offset-5` 56.08 % (185 / 4 / 112 / 36, 45 min; 55.14 % before the
disable comments, 7 mutants now ignored with their reason: flags already set before a `break`, capacity arguments, `w == v`).
The duplicate checks of planes, rim planes and directions are tolerance tests (dot above 1 - 1e-10), not equality, so a second
clip by a nearly coplanar plane can cut a sliver: they are not equivalent and stay open survivors. Shard 5 stays below its
break of 58 and is open; the thresholds are unchanged and the first full run on master decides. Its survivors are tasks of the area's next PR:
- `emit_vertex_corner_clipped` (97, 30 of them not covered): the box-boundary guards of steps 3b, 3c and 6 (`boundLimit`),
  the 3c edge-plane relaxation, the normals dedupe (it changes the nAvg weighting), `clipEps`; the dual-cone fallback for the
  strict axis and the zeroed edge planes without a back stop (about 15 not covered): not reachable with 4-degree knife wedges
  or saddle corners, open;
- `is_true_outer_apex` (15) and the step 3b oblique caps: the step 6 clamp bounds the same apex on the paths the tests reach,
  but not provably on all of them, so they are not marked equivalent;
- `collect_violated_umbrella_planes` (20) and `collect_violated_endpoint_planes` (11, 5 not covered: its early returns): the
  endpoint tolerance (`d (1 + 1e-3)`, `1e-9 d`), the coplanar skips, the second umbrella (`uiB`);
- the tolerance dedupes of `collect_violated_umbrella_planes`, the rim planes and `add_unique_dir` (3, above),
  `rim_cuts_umbrella` (2).

Third round (1 and 2 December 2026; local, one shard at a time, additional-timeout 30 s; shards 1, 2 and 6 at d1646b08 before
#2060 and #2062, shards 3, 4 and 5 at 62b630f0 with them merged):
- **Timeout 30 s instead of 10 s** for `mitered-offset-1` .. `-6`. With 10 s the shards' test runs had grown (143 tests in the
  filter after #1926 and #2022) so that a surviving mutant met the limit. Stryker used 71 s per run (1.5 x the 41 s initial run +
  10 s), and a survivor's run took 60 to 70 s under concurrency 2. A probe of line 2362 alone: `n.Dot(n1) >= CoplanarDotThreshold`
  ran 71.4 s and counted as a timeout, i.e. killed, while by hand it passes all 143 tests in 27 s like the original. So shard 5
  showed 77.45 % (185 / 76 / 40 / 36) with 10 s and 56.08 % (185 / 4 / 112 / 36) with 30 s. The 4 timeouts left are real loops
  (`B /= 2.0` in the box doubling, `--k`).
- **Scores with 30 s:** `mitered-offset-1` 70.82 % (break 64), `-2` 73.04 % (break 63), `-3` 72.55 % (337 / 25 / 124 / 13, break 67),
  `-4` 67.17 % (351 / 7 / 159 / 16, break 61), `-5` 56.08 % (break 58) before the tests below and **62.31 %** with them at 62b630f0
  (206 / 4 / 108 / 19), `-6` 84.48 % (break 58). Every shard is above its break; the master run decides.
- **New tests** (each from the documented construction; hand-checked kills):
  - `ClampedKnifeCorners_WithoutANormalAxis_AreCappedAcrossTheNegatedEdgeSum`: the negated edge sum axis (2 kills);
  - `ClampedKnifeEdgeEnd_CornerIsCutAcrossItsProtrudingVertex`: the final clamp of step 6 (6 kills);
  - `BoxWithSplitEdges_MidEdgeVertices_GetNoCornerPiece`: the corner refusal for two face planes (1 kill, was not covered).
  With them, and with the code of #2060 and #2062 merged, shard 5 measures 62.31 % at 62b630f0.
- **Screening:** all 148 survivors and uncovered mutants of shard 5 were applied one at a time against 120 procedural inputs.
  48 change some result, most of them by less than 1e-6 d. The step 3b oblique caps and `is_true_outer_apex` change clamped
  polytopes by 3 to 8e-3 d. No exact expectation for them follows from the construction: the reach along the apex direction
  depends on the neighbouring pieces, up to 2.9 times the corner's own cut. They stay open.
- **The tolerance dedupes** (clip planes, rim planes, `add_unique_dir`) stay survivors, with no disable comment. Over 336 runs
  (short-edge polytopes, folds of 1e-9 to 3e-6 rad, clamped, Inward, DoubleSided sheets), the clip-plane dedupe is reached,
  and its mutant leaves every result bit-identical: the union hides the extra near-coplanar clip. The other two are never reached.
- **Found on the way:** #2051, an Outward refusal of a convex polytope with a 3e-6 rad fold, fixed by #2060. The NotClosed cases
  of the probe came from its own 1e-9 weld of 1e-9 and 1e-7 rad folds, an artefact of the probe.

Shards 1 and 3 were run again after the tests of this PR (`ValidationMessages_...`, `VerifyResultDistances_RimExemption_...`,
`SplitClosedAndOpenComponents_...`); before them they scored 64.89 % and 58.32 %. The timeouts depend on the load of the machine
(shard 1: 38 in the first run with the other shard beside it, 9 in the second), so a score with many timeouts (shard 2) can
come out lower on a runner of its own; the first full run on master sets the thresholds of record. Open survivors, by kind:
- equivalent: in `SegmentBvh` the box distance (a lower bound used only to prune: a mutant that makes it smaller only prunes
  less), the order of the child queries and the tie-breaks of the sort (balance only); in `edges_are_winding_balanced` the
  choice of `min` / `max` for the reference direction (the balance only changes sign); in
  `SplitClosedAndOpenComponents` the two degenerate-triangle tests (each covers the other); in `ConvexPolyhedron.Clip` the
  snap onto axis-aligned planes (lines `Math.Abs(n.x) == 1.0`: the exact boolean gives the same result faces without it);
- not reachable from a valid input: the overflow refusals of `unscale_mesh` and of the world-coordinate check shift (the extent is
  limited to [2^-900, 2^900]), `mesh center is not finite`;
- open (no cheap input): the world-coordinate rounding repair of `Compute` (a new false contact after unscaling; the cancellation
  between its steps), the radial order of non-manifold sectors (shard 4), the corner clipping and apex tests of shard 5, the
  `extreme_world_shift` threshold (clean results pass the check with and without the shift).

First full run on master (run 46990858961, 2 and 3 December 2026, after #2104 set the additional timeout to 30 s), the
thresholds of record by the owner's rule for a first master score (break = score - 3 rounded down, low = break + 2; high stays
80 where the score is below it, as thresholds are never lowered): `mitered-offset-1` 76.16 % (break 73, low 75), `-2` 78.52 %
(75, 77), `-3` 74.15 % (71, 73), `-4` 72.05 % (69, 71), `-5` 83.38 % (80, 82, high 83), `-6` 87.50 % (84, 86, high 87). The
shards below 85 % (1 to 5) have their open survivors above as tasks of the area's next PR.

"Tested" counts killed, timeouts and survivors; "no coverage" mutants are not tested. The survivors are mostly equality,
string (exception and message texts), arithmetic and statement mutants. They are open: tasks for the area's next PR,
not merge blockers, with no new killing tests in this PR (a second round of runs would be needed to measure them).

Known from these runs:
- `UVAtlasTests.Atlas_ClosedSurfaces_NoOverlap_BoundedDistortion` takes about 10.9 s in the container, above the 10 s
  limit of CLAUDE.md for a test without the `Slow` trait. It is pre-existing and is in every shard's filter, so each
  atlas mutant it covers pays its time. It needs its own fix (smaller input or a split) in a separate PR.
