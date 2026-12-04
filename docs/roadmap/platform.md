# Platform layer (Phase 4)

Part of the [roadmap](../ROADMAP.md).

- **Scope:** the CLI / MCP server `g3cli`, analysis building blocks and evaluation metrics, verifiable agent work
  (machine checks, mutation shards, property tests), the CLI / MCP docs for the new operations, the Clipper2 adapter,
  the DAP audit and the test suite on other locales. No public package is planned (owner 2026-11-16).
- **Status (2026-11-17):** the CLI / MCP and its docs for the new operations are done (#284, #291, #299; the update
  closed with #707; `tpms` #879 merged, `offset --method mesh_offset` #868 merged); the issue-tracker fix list is complete
  (2026-11-03). QA 2.0 rollout continuing (status table [QA20_STATUS.md](../design/QA20_STATUS.md), #635); the
  mutation 3.0 process is on master (#615 closed, #913 and #958 merged 2026-11-16). Determinism stage 0 (#871) and the exact fallback
  monomial kernels (#769) are merged; stage 1 is merged (#1076). The Clipper2 vendoring line is done (#751, #826, #851, #874, #914; the final precision work #955 closed with #1059, 2026-11-17); Clipper2's
  triangulation is not offered (owner decision). The net48 hang #824 is closed (2026-11-16, no recurrence after #883), the fuzz
  campaigns #623 and #624 are closed (2026-11-15). Open: a few small items; the list is at the [end of this page](#open-for-the-future-2026-11-15).
- **Mutation tooling follow-ups (owner 2026-11-08, for the analyst's follow-up PR):** (1) make the coverage pass
  visible: check whether `--verbosity debug` / `trace` logs one line per test during capture and let the ticker count
  it (today the pass is silent for up to ~200 min); (2) upload the Stryker logs as an artifact with `if: always()`,
  so a shard cancelled at the time limit still shows which mutants ran and how long each took; (3) stop a shard early
  when the ticker's projection after the capture is clearly over the limit, and report it; (4) test whether the
  `dots` reporter prints without a terminal (a cheap per-mutant stream next to the ticker). Done in PR #445 (measured 8 November 2026, merged 2026-11-09 as 9c76be0a): (1) `--verbosity debug` / `trace` log no line per test during capture
  (a 51-test filter: the capture test host logs `InProgressTests is null` / `Sending test run statistics` lines in batches,
  20 and 6 of them after 10 min), so the ticker shows elapsed time only; (2) the Stryker logs are uploaded with `if: always()`
  (`mutation-logs-mesh-<shard>`, 7 days); (3) `run_stryker.sh` stops a shard early when the projection after the capture
  exceeds the limit by 15 % on two ticks in a row (exit 3, `StrykerOutput/stopped-early`, step summary); (4) `dots` prints
  nothing without a terminal. Open from the analysis: per-part reduced test filters (`exclusive_kills.py`), a `gate` mode
  that fingerprints without thresholds, a two-tier test split, a timeout A/B (`timeout-ratio`), tests for the envelope
  survivors that look real, baseline import through a data branch.
- **#403 merged (2026-11-09, 1fad195d):** its last run was green on all 14 shards within 350 min (rounding parts
  145-294 min, margin >= 56 min). Master baselines dispatched for the 14 non-rounding shards; the rounding baselines are
  seeded after the integration PR (it changes the rounding code, so earlier baselines would be stale at once).
- **JOB-1 on the owner's machine (2026-11-09, runs/mutation-local e4137017):** label A (part 4, 174 tests) is not a kill
  measurement: all 282 mutants Timeout in about 5 s of mutant phase (the Windows test runner most likely failed; the log
  was overwritten). Its capture took 6 h 34 min, about 2x CI. F1 has 171 tests, so a reduced filter barely shortens
  capture; B2 dropped. Decision: no kill measurements on the owner's machine; kills only in CI.
- **CI speed (owner 2026-11-09; Sonnet session, branch claude/ci-test-tiers):** master suite 8133 tests, 23 min wall,
  5296 s summed; tests >= 5 s are 171 tests and 67 % of the time; xunit runs one class serially, so the 753 s
  `TagCheck_HoldsOnTheCoveredCatalogueRows` was the critical path. Plan: split the long tests into classes (same checks,
  a test proves the partition), remove a duplicated oracle run in `ExtremeScales` (-48 %), a `Slow` trait with a fast
  draft tier (~6-8 min) and the full suite on ready-for-review and master, path-based CI for tools/benchmark/docs PRs;
  then #434 (coverage gate) as its own job over the fast tier. Follow-up candidate: catalogue row F-37 takes ~300 s in
  the tag check alone (a test-oracle cost, like the conformity sweep in #392); profile before deciding.
- **Test time limit (owner 2026-11-09, CLAUDE.md):** <= 5 s per test, exceptions up to 10 s with Slow and a reason,
  nothing above. Backlog on master before #447: 113 tests at 5-10 s, 44 at 10-30 s, 14 above 30 s (68 classes).
  Same Sonnet session after #447: a ratchet in tools/trx_durations.py with a shrinking backlog list, then one PR per
  area (the 14 tests > 30 s, Terrain, Meshing2 oracle, Alpha Wrap / Robust Repair, rest), same power shown by mutants;
  borderline cases (the run is the check) go to the owner. Budget approved: ~20-30 Sonnet hours. In progress: a Sonnet
  session started 2026-11-12 on the 173-line SLOW_BACKLOG.txt (areas of running sessions excluded for now). Split (owner 2026-11-12): the backlog session keeps the test side (Meshing2 oracle, the rest, the Nightly splits #706 / #714 / #717); #696 (TerrainSlope frame cost) goes to the terrain close-out session; #694 and the Alpha Wrap / Robust Repair rows go to the AW3 build session; the repair rows are re-measured after #744 and the exact rows after the filter-term fix (backlog session). #700 cuts the list to 61 entries by isolated times. Backlog at 171 after TerrainSafety (2 fixed). `trx_durations.py --flag-filter/--isolated` judges flagged tests on a re-run alone (contention-free); CI step: see docs/QA.md.
  Measured 2026-11-12 (4 cores, net10.0, 2 runs each): the full run oversubscribes (about 4 test classes at once, each with a
  4-thread `Parallel.For`), so many tests are slow only in the full run (`RemeshReduceCampaignTests.Reducer` 3-95 s, about
  6 s alone). `SetMinThreads` and one collection for heavy classes do not help; xunit `maxParallelThreads=2` halves the tests
  >= 5 s but costs about 30 % wall. **Owner 2026-11-12:** a solution so the run does not overload the machine and slow tests
  artificially. A harness-only scheduler does not work: `Parallel.For` uses `TaskScheduler.Default`, not the current
  one, and a thread-pool cap starved the `Timed` workers (9 failures, 21 min wall). Plan (coordinator, 2026-11-12):
  (A) now, `tools/trx_durations.py` re-runs the flagged tests alone and judges the 5 s / 10 s rule on those times (the
  CI-speed session adds the workflow step); (D) was tried and dropped
  (measured and dropped, 2026-11-12: every library `Parallel.For` / `ForEach` through an internal `gParallel.Options` hook,
  9 direct sites plus gParallel, no exact-code file touched, the test assembly sets one limited-concurrency scheduler at the
  core count, a scan test; full suite, 4 cores, net10.0: wall 16:37 against 15:32 / 15:28, tests >= 5 s 114 against
  128 / 129, >= 10 s 31 against 38 / 39, sum of durations 3657 s against 3643 / 3529 s. The long parallel-loop tests become serial while all
  cores are busy and form the tail, e.g. `RobustRepairFarPartTests.FarPart_NotABlob` 260-280 s against 56-68 s in the
  full run and 52 s alone; the work does not shrink, only who waits. Two findings: `Parallel.For` waits for its queued
  extra tasks, which sit behind whole tests in a saturated FIFO scheduler, so a `Timed` thread stalled until any thread
  was allowed to inline a task it waits for; tests that assert real parallelism (eg
  `MeshRoundingRepairFilterTests.Grid_SerialEqualsParallel_OnSeveralThreads`) would need an opt-out
  `ThreadBudget.RealParallel()`. Not worth it; the seam is dropped as dead code), then Terrain Slope (one scenario per PR,
  with counters and mutants; reducing coverage only via the owner). In progress: the backlog session. **Owner 2026-11-12:** anything above 20 s is a potential defect and gets a
  diagnosis (starvation, hang, pathological input or algorithm): a library operation on one input in a benchmark or
  reference run (first the Alpha Wrap 800 tail, see alpha-wrap-and-repair.md), and a test in any run (the full run
  included; an issue, not only a backlog line; the ratchet lists such tests separately, #685). **Owner 2026-11-12:** the 5 s / 10 s rule is judged on the
  isolated re-run time of the flagged tests (#685 changes CLAUDE.md and docs/QA.md with it); the 20 s rule above
  covers what hides behind load in the full run.
  **Owner 2026-11-12/13, runtime watch (#726):** `runtime-watch.yml` times a fixed list of known extreme Exact Boolean and Alpha Wrap
  cases in isolation (`tools/runtime-watch/cases.json`, docs/QA.md 3.3) and reports regressions (> 1.3x the rolling median and > 1 s) and
  anything over 20 s in one tracking issue; daily at 01:17 UTC from the merge (owner 2026-11-13), about 1 h typical, about 4 h worst case.
  Peers add cases as `cases.json` entries; a regression goes to the owning session.
  **Owner 2026-11-12, Terrain Slope rows in the rotated/1e-3/utm frame:** no library change (a first-δ shortcut was
  approved, then withdrawn: the formula gives no fraction, so it would be a constant tuned on one design; TERRAIN.md
  5.8.1 states the limit, `LocalFrame` is the remedy). Rows of that frame at or under 10 s alone get Slow with the
  reason; ClippedRegion, BandRepair and EarlyRegionCheck move only that frame's row to Nightly ("the frame needs 3 builds by design,
  TERRAIN.md 5.8.1"; #696); the other 7 frames stay in the PR tier.
  **Status 2026-11-15:** of the tests above 20 s, #692, #693, #694, #695 and #697 are closed; #696 (TerrainSlope frame
  rows; `EarlyRegionCheckTests.Similarities` extreme frame to Nightly and `BandMergeTests.Repro` split in three; closed 2026-11-15) is closed too; #698 (full-run-only starvation list) is open, and #866 (`MeshSweepCollision` 41 s on the 1M-triangle frame; closed 2026-11-16 as a documented limit (owner), serial 23.5-24.9 s after #977)
  is new. The runtime watch runs (scheduled run 2026-11-14 green); its tracking issue was #888 (closed 2026-11-16; 28 outliers of 35 cases on
  master e741c130; the cases over 20 s include `boolean-thingi-55928-union` at 481 s and two alpha wrap pipes at 56-78 s).
- **Combined-gate filters (analyst, 2026-11-09):** measured on integration/boolean-2.0 (d087c518), uninstrumented: the
  8-term filter 147 tests / 12 s, the 19-term filter 229 tests / 17-18 s (+56 % tests, +45-50 % time). Scaled from the
  #403 run, the 19-term filter fits the 350-min limit only on rounding-7 (rounding-1 ~430 min, -2/-5 ~340 min). Gate (as of 2026-11-09; since 2026-11-15 there are 13 rounding parts, #843, and the shared filter is the class itself): all
  7 rounding parts with the 8-term filter (known times 145-294 min), the 19-term filter at most on rounding-7, plus the
  touched non-rounding shards. A kill signal of the 19-term tests on all parts would need ~11 rounding parts (owner
  decision, not needed for the gate).
- **CLI / MCP update (owner 2026-11-08; Sonnet session started 2026-11-12; done with #707):** starts after the Meshing2D bundle and the Exact Boolean 2.0 and
  Alpha Wrap 2.0 milestones. A Sonnet session (not Haiku: each command is public surface) first lists the public
  operations `g3cli` does not expose (analysis blocks, fidelity metrics, geodesics, MarchingCubes `LinearEdges` /
  conservative enclosure, 2D booleans via the Clipper2 addon, the new repair / boolean options and result codes) with
  proposed command names, options and result JSON for the owner; then small PRs with `g3cli.Tests` and docs.
  Step 1 (2026-11-12): the list is [design/CLI_MCP_UPDATE.md](../design/CLI_MCP_UPDATE.md), approved by the owner 2026-11-12 (decisions in its
  section 11); PRs A (`repair` options and result fields, #662), B (`query3d` output file, `--inside auto`, JSON lists, `--normalize`, #665), C (`polygon_solids`, #667)
  and D (`polygon2d` line ops, #669) are merged; E (`curvature`, `fidelity` / `geodesic` options, #672) is merged; F (`offset`, #689) and G (`hull2d` #690, Minkowski ops #702) are merged; `query3d --camera` (#707), the last PR, is merged; G is without `voxelize` as in its section 10 (dropped by the owner).
  Later commands: `tpms` (#879, merged 2026-11-14). `offset --method mesh_offset` (#868, merged 2026-11-15): opt-in `MeshOffset`,
  default `sdf_mc` unchanged; owner decision: the default cell for `mesh_offset` is |d| / 4, `max_cells` is unchanged.
- **Related:** [OPERATIONS.md](../OPERATIONS.md), [QA.md](../QA.md), [UPSTREAM_CHANGES.md](../UPSTREAM_CHANGES.md),
  [ISSUE_CASE_FINDINGS.md](../ISSUE_CASE_FINDINGS.md), [design/DAP_BUGFIX_AUDIT.md](../design/DAP_BUGFIX_AUDIT.md),
  [tools/g3cli](../../tools/g3cli/README.md).

### Open

- **Tiny `gParallel` loops starve on a busy thread pool (#1502, issue).** The slow-tests diagnosis ([note](../research/SLOW_TESTS_2026-11.md),
  merged #1503) found loops whose work is smaller than the cost of the hand-off to the pool; a loop below a size threshold should run
  serially. Benchmark first (an upper bound before any change); `MeshRobustRepair` with `SerialOnThisThread` also stays slow.
- **`narrow_tests.py` duration lookup misses theory rows (#1517, issue).** The estimated saving of a narrowed filter is too
  optimistic; the lookup of durations has to include the theory rows.

- **.NET 11 (investigated 2026-12-04; compatibility policy under review).** Today the library targets net10.0 (LTS) plus
  netstandard2.0, and the tests target net10.0 plus net48. .NET 11 is a standard-term release. Proposed scope when it is
  scheduled: build and test on the .NET 11 SDK in CI (a test matrix leg); add a net11.0 library target only if it brings
  measurable gains (eg new intrinsics or runtime improvements, backed by a benchmark); keep net10.0 and netstandard2.0, and
  keep API compatibility with 1.0.324 (`dotnet pack` validation). Check the analyzers (BannedSymbols, G3E0001-3), the
  Stryker and coverage tooling, and the bit-identical results of the exact code and the 2^k invariance tests on the new
  runtime (JIT changes must not change results: FMA contraction stays banned there). The [2026-12-04 probe](../research/DOTNET11_COMPATIBILITY_2026-12.md) found that .NET 11 correctly rounds BigInteger conversions and changes intermediate approximation bits. The owner initially prefers retaining the improved rounding; the cross-runtime contract and plane-path error bounds need review before migration. Existing checks remain in force.
- **PR mutation gate narrowed (owner 2026-11-13):** PR mutation shards no longer block a merge, except for PRs that
  touch exact arithmetic (`math/Exact*`, `math/AdaptivePredicates.cs`, implicit points) or add or change an error bound,
  where the incremental run stays mandatory. Other PRs merge on green CI and review; their shards run nightly on master
  (dispatch tasks), survivors become tasks of the area's next PR. The time rule stays a hard CI gate. Rule in CLAUDE.md.
- **Scheduled workflows do not fire reliably** (found 2026-11-12; fix 2026-11-13: dispatch path plus guard, see
  [QA.md 2.12](../QA.md#212-scheduled-runs-dispatch-path-and-guard-2026-11-13); the dispatch is on time to about a minute since 2026-11-14, the cron lines stay 6.7 to 7.8 h late, measured in [QA.md 2.12](../QA.md#212-scheduled-runs-dispatch-path-and-guard-2026-11-13); done): `coverage.yml` (cron `41 3 * * *`, on master since #434, 2026-11-11)
  has no scheduled run yet, none on 2026-11-12; `nightly.yml` (cron `23 2 * * *`) has one scheduled run, created
  2026-11-11 09:36 UTC instead of 02:23, and none on 2026-11-12 (GitHub Actions run list). The nightly mutation
  runs of the 3.0 process (#615) would depend on the same mechanism. Later on 2026-11-12 both fired, hours late:
  `nightly.yml` started 09:57 UTC (green), `coverage.yml` its first scheduled run at 11:48 UTC (failed).
  **Status 2026-11-15:** the dispatch path runs (GitHub Actions run list): `nightly.yml` was dispatched on 2026-11-14
  and 2026-11-15, both green, and the cron runs still come about 7 h late; `coverage.yml` was dispatched on both days;
  its runs of 2026-11-13 and 2026-11-14 (scheduled and dispatched) failed (cause unverified), the 2026-11-15 run was still
  running. The firing problem is
  solved. **Status 2026-11-17 (Actions run list):** `coverage.yml` was red on 2026-11-15, green on 2026-11-16 (dispatch 03:45 failed,
  then the 06:52 dispatch and the 12:01 cron run passed, after #959), and red again on 2026-11-17 (dispatch 03:47 UTC and cron 12:25 UTC, both in the
  job `gate`, step "Changed-line coverage"); `nightly.yml` ran green on every day 2026-11-14 to 2026-11-17 (dispatch and cron).
- **Clipper2 C# sources: integrate or keep the NuGet package? Done (vendored, package removed; status lines below).** (owner 2026-11-12: option (b), vendor the C# 2.0.0
  sources and fix item 5; own session; in work: PR 1 #751 vendors the sources behaviour-identical, PR 2 fixes item 5
  (`bugfix`; cause: `DoSplitOp` dropped a hole touching its path; one rarer Intersection case open, FINDINGS item 5); all done, see the status lines below) AngusJohnson/Clipper2 was
  archived on 2026-10-28: the author retired, Clipper2 becomes a C++ only library maintained by Seth Hillibrand at
  PolyClipping/Clipper2, and translations to C# are left to third parties. `geometry3Sharp.Clipper2` references the
  frozen NuGet package Clipper2 2.0.0, so the known Union limitation (FINDINGS item 5, wrong area on degenerate
  self-intersecting rings) will not be fixed upstream; no upstream report (owner 2026-11-11). Options: (a) keep 2.0.0
  as is and document the limitation (current state); (b) vendor the C# 2.0.0 sources into the addon (Boost-1.0, allowed;
  listed in `docs/SOURCES.md`, license file kept) and fix item 5 ourselves; (c) follow a third-party C# port of the new
  C++ line, if one appears. Decide before the next addon change that needs Clipper2 itself.
  PR 1 (2026-11-12): the sources are in `addons/geometry3Sharp.Clipper2/Clipper2Lib/` (tag `Clipper2_2.0.1`, the
  2.0.0 library files; internal, namespace `g3.Clipper2.Vendored`); the NuGet package stays a dependency for the
  public API's types (`Point64`, `Path64`, `Paths64`, the enums), since dropping it would break that API.
  Follow-ups (owner 2026-11-13): remove the Clipper2 NuGet package from the addon (an addon API break, accepted:
  the four enums move to `g3.Clipper2` with the same names and values, the integer `ClipperFrame` conversions become
  internal, addon version 2.0.0; the test project keeps the package for the differential test); the remaining
  Intersection case #756 gets option (c), an own narrower fix of the "micro self-intersection" branch (prior-art check
  first). Order: #751, the item 5 PR, the package removal, #756 (c) (all done, see below).
  Status 2026-11-13: #751 (vendoring) and #826 (item 5) merged; the package removal is #851 (addon 2.0.0, no
  dependency on the Clipper2 package); #756: the orientation guard of the micro branch (owner 2026-11-13, option
  "c-guard"; 4da1564 not adopted). Status 2026-11-15: the rest of that class (about 3 per 100 000 results on degenerate
  lattices) is fixed by a distance test in the same branch, and the adapter's tree conversion by three nesting rules (41 of
  160 000 adapter results wrong before, 0 after; FINDINGS item 5). Status 2026-11-15 (owner): three fixes of the C++
  Clipper2 (PolyClipping/Clipper2) ported to the vendored sources (`f774daf`, `ec5f2d4`, `f97d65d`; `4a3bf64` not reached in
  C#), closing #756; the differential test now allows differences within the rounding or exact. The offset fix
  `6c7d083` (per-path state of `ClipperOffset`) affected the adapter (`OffsetPolyLines` with `EndType.Joined` depended on
  the order of the lines) and is ported too. Status 2026-11-15 (coordinator): the rounding of `f774daf` is no regression
  (on near-degenerate lattices it fixes more results than it breaks; FINDINGS item 5), so no revert; `4a3bf64` stays
  unported (no input tells the two apart, so no test could fail without it). The frame keeps its grid no finer than the
  doubles of the coordinates (rotated millimetre designs at UTM coordinates: 2824 of 8000 results with wrongly oriented
  rings before, 0 after). Addon API
  baseline: the first published addon version (owner 2026-11-13); until then a PR lists its breaks by hand.
  **Status 2026-11-15:** #851 (package removal, addon 2.0.0) and #874 (the c-guard: the micro branch is undone when it
  flips the ring's orientation) are merged; the remaining class (insertions that lose area without flipping the ring) was
  fixed in #914, and #756 is closed by the ports above.
  **Owner decision: Clipper2's triangulation is not offered** through the `geometry3Sharp.Clipper2` adapter.
  `Clipper.Triangulation.cs` is vendored only because `Clipper.cs` refers to it and stays unused; upstream's later
  triangulation fixes (`6a36be1`) are not included (`Clipper2Lib/README.md`).
  **Status 2026-11-17:** the final precision work, #955 (remaining failures after #949), is closed with #1059 (merged 2026-11-17): 73 grid-rounding
  losses (oracle allowance), 1 resolution-dependent engine error, 8 zero-area rings at the 40-bit default; no engine port or frame change.
- **Mutation-run cost analysis** (owner 2026-11-08, done; Sonnet session session_01AaGT59x9M1JVRLVyu3UVMh): a full run is
  >= 29 runner-hours; timeouts are ~55-75 % of testing time on the arrangement shards (a timeout pays 1.5 x the sum of
  its covering tests + 10 s); coverage capture costs 56-71 min per shard and is repeated per shard; every mutation.yml
  edit reruns all shards because select_shards.py forces full mode; rounding and envelope never had a master baseline.
  Owner decision: after #403 merges, (1) region-based full-run selection in select_shards.py + a BASELINE_FORMAT
  constant in the cache key, (3) suggest_split.py (offsets from baseline weights, shards <= ~150 min), (4) a progress
  line; seed master baselines for the new / never-seeded shards by workflow_dispatch right after #403. Later, with
  per-mutant data: two-tier tests / dropping test classes without exclusive kills; timeout ratio 1.1 / 5 s only after
  an A/B with identical survivor sets; larger runners are the owner's cost call.
- **Smaller test sets per mutation shard (owner go 2026-11-13, measured; #777 merged 2026-11-13):** from the stored Stryker reports
  (`killedBy`, `coveredBy`; newest full report per shard, 2026-11-09 to 12) and the test durations of the master full run
  of 2026-11-13 (trx, contended run, so a proxy). **Stryker records no killer for a Timeout mutant** (`killedBy` is empty for
  all 1216 in these reports; only `coveredBy`), and timeouts are 20-60 % of the mutants of the rounding / envelope shards.
  So there are two covers (capture / mutant-run saving; mutant run = sum of the covering tests, timeouts x 1.5):
  `--timeouts all` (default, cannot lose a timeout: every covering test of a timed-out mutant stays): arithmetic 2 of 148
  tests, 84 / 66 %; terrain-arith 16 of 46, 86 / 40 %; terrain-kernel 15 of 29, 85 / 85 %; envelope-4 26 / 1 %; every other
  measured shard (envelope-1..3, fixed, rounding-1..8) 0-10 % (rounding-8 60 / 0 %), i.e. no filter. `--timeouts one`
  (one covering test per timed-out mutant; usually still hangs, not guaranteed): envelope-1 9 of 21, 92 / 93 %; -2 86 / 85 %;
  -3 59 / 52 %; -4 50 / 8 %; fixed 20 of 49, 35 / 35 %; rounding-1..8 3 to 19 of 156 (193), 80-99 / 76-100 %; terrain-arith
  4 of 46, 100 / 100 %. No full report with tested mutants exists on master for arrangement-1..4, boolean-1/2, planar and
  terrain-overlay (cancelled or empty runs; boolean was re-split by #615). Built: `tests/mutation/narrow_tests.py` (`make`
  from a report, `apply` with the staleness guard), wired into `full()` of `run_stryker.sh`; a stale filter (changed config,
  mutated file, test file, or a new test file naming the filter's classes) falls back to the full filter. Owner
  2026-11-13: `--timeouts one` is the default; the scheduled run of every Sunday (UTC) is unfiltered and checks it. Open: making the filter
  files in CI (a step after the nightly full run, stored like the baseline; touches the cache lines of the workflow), (filters for envelope-1..3 and terrain-arith are checked in since
  2026-11-15; renewals and the shards without a current full master report are open).
- **`Vector2d` / `Vector3d.IsFinite` (owner 2026-11-12): done (#705).** A component-wise check; before, it tested the
  sum of the components, which overflows to infinity for large finite components.
- **Determinism proof, option A ([design/DETERMINISM_PROOF.md](../design/DETERMINISM_PROOF.md)):** stage 0 is merged
  (#871, task brief #859: the closed-world analyzer rules G3D0001-9 over the exact kernel, with a generated ledger
  checked by `DeterminismScopeAnalyzerTests`). Stage 1 (owner 2026-11-17: `ExactTriangulation2`, `ExactPlanarSimplify`,
  `SnapRounding2`, the class `TriangleBoxTree`; section 5.4 of the note) is merged (#1076, 2026-11-17): type-level scope, tuples, counted
  delegate calls, argument forms with their tests on every sort, enumeration and parallel site; open items O1 to O5 there
  (O1: done 2026-11-17, #1092, the `SnapRounding2.Diagnostics` text is culture-invariant). Stage 2 (`ExactMeshArrangement`,
  `ExactMeshBoolean`) waited for Exact Boolean 3.0 (complete 2026-11-18). The exact fallback monomial kernels (#769, for #711) are merged. Closed:
  #891 (saturating double-to-int casts in the grid indexers) and #892 (sign-of-zero consistent Min / Max in
  `AxisAlignedBox3d`), both 2026-11-15, and #789 (the shard-choice test, #934). Fixed: the guard-limit int overflow in
  `ExactTriangulation2` (#1086, found in stage 1, merged 2026-11-17).
- **CI: net48 intermittent hang (#824): closed 2026-11-16.** Shard b of the net48 tests hung until the job timeout. #828 (and #844) run
  the net48 test steps under blame-hang, so a hang names its test. The hang seen was the `patch_winding` race
  #882 (`ExactMeshBoolean`, coordinates near 1e308), fixed by #883 (merged 2026-11-15); no recurrence was reported when it was closed (the closing comment
  counts 194 CI runs). Reopen if one hangs again. #823 (FastWinding 800 ms bound on net48) is closed, fixed by #831.
- **Mutation shards (status 2026-11-17):** #615 (the 3.0 process and the coverage-pass fix) is closed, merged in #913 and #958
  (2026-11-16). #884 (the `hausdorff` shard) is merged. #843 (merged 2026-11-15) narrowed the shared test filter to the class itself
  (`ExactMeshBooleanTests.`: `~` is a substring match, so it also selected other classes whose names contain it) and split the rounding
  shards; `tests/mutation` has 45 mesh configs now (`rounding-1` .. `-13`, `boolean-1` .. `-7`, `arrangement-1` .. `-4`, `envelope-1` .. `-4`, uv, terrain, geodesic and others)
  next to the arithmetic job. Exact Boolean 3.0 gate (owner 2026-11-11: a full run of every touched shard above its threshold on master): master run 44013112256
  (dispatched 2026-11-17) had 35 shards green and 5 red (`envelope-3`, `geodesic-1`, `rounding-4`, `rounding-7`, `terrain-overlay`); the fix for three of them
  (`rounding-4`, `rounding-7`, `terrain-overlay`) is merged (#1077) and `envelope-3` / `geodesic-1` got tests (#1051); the reruns passed and the gate is met (Exact Boolean 3.0 complete 2026-11-18, [ROADMAP.md](../ROADMAP.md#now)).
- **Gate-change check (owner 2026-11-17):** #1087 (observe mode) flags a PR that changes a file of `tools/gate_files.txt`; the label `gate-change` is set by the coordinator
  for a change that keeps or tightens a check, after it reviewed the gate-file diff, and by the owner for a loosening or a change to the gate check or the rule files; workers
  never set it; a push after the label needs a fresh review (#1094, [QA.md](../QA.md) 2.8a). #1088: diff triggers for the review checklist (`tools/review_triggers.py`).
  Also merged 2026-11-17: the changed-line coverage fix (#1089), the `DoNotAllocate` diagnostics of the flaky test #1074 (#1090).
- **Public package:** none planned (owner 2026-11-16); `dotnet pack`, the API check against 1.0.324 and the package
  smoke tests stay in CI.
- **Hard cases from issue trackers:** the fix list is complete (2026-11-03). Open, pinned and documented as decided:
  P2 (Disk iteration, parked as research), S2 and S3 (upstream defaults kept). Follow-ups: the ray batch API
  ([research.md](research.md#later)). Closed: the P1 collapse (a documented limitation, the real fix is research) and the regressions a remesher flip-guard default would cause
  (the Remesher defaults stay upstream's, owner November 2026; S2 stays pinned).
- **Verifiable agent work** (QA.md 4a): the parent item is still open; the remaining items are carried by the QA 2.0
  milestone (owner 2026-11-09; status in [QA20_STATUS.md](../design/QA20_STATUS.md)).
- **Two wall-clock tests** (`QualityMesh2CollapsedPartsReportTests.Oracle_ManyCollapsedPointsAreCheap`,
  `Predicates_MatchTheOracle_AtAllSizes`): closed 2026-11-08, not reproduced (owner, local): on current master the full
  suite passed all 7866 tests and ten isolated runs of both passed. The oracle test already sits in the
  `Meshing2OracleTiming` collection (parallelization disabled, guarded by `RobustnessSweepRemainingTests`); the
  predicate test has no time budget. Reopen only with the exact failing assertion and invocation.
- **Parked:** the `.poly` reader keeps crossing / touching / overlapping segment groups as constraints only (the d² exact
  tests at a hub and the area underflow of the mesh2d report are done, 2026-11-12: [meshing2d.md](meshing2d.md)).

### Done / history

#### Stage 8: planned follow-ups

Boolean property tests, DAP audit and honest terrain metrics, next to any stage from 4 on. Terrain phase 1 after stage 5. After this wave: **CLI / MCP and docs for the new operations** (quadtree, mesher, n-ary and SafeRounding booleans in `g3cli`, examples in OPERATIONS.md), so that agents can use what was built (Direction, points 2 and 3). Candidate: a **Clipper2 adapter** as an optional package (`geometry3Sharp.Clipper2`; Clipper2 is Boost-licensed): robust integer 2D polygon booleans and offsets for terrain / GIS footprints and slicing, written against Clipper2's public API, not taken from the DAP fork; the core stays dependency-free and API compatible. Decide after the DAP audit's provenance list.

Done: property tests, DAP audit (nothing to adopt), Clipper2 adapter (#243). The CLI / MCP docs session waits until quadtree, mesher M2 / M3, n-ary and SafeRounding are merged, so that it documents the finished state in one pass. **CLI / MCP done 2026-11-02** (#284, #291, #299: mesh2d, query2d, xor, Triangle .poly/.node/.ele, snap and SafeRounding options, Meshing2Benchmark `mesh`). Parked: the `.poly` reader keeps crossing / touching / overlapping segment groups as constraints only (Triangle nodes them first), and a vertex with d segments costs about d² comparisons (20k: about 6 s); mesh2d report areas underflow to 0 below coordinates of about 1e-160

Tier: S, M. Parallel: up to 2 sessions

#### Phase 4 items: CLI / MCP, analysis building blocks, evaluation metrics

- [x] CLI / MCP server over the operations: `tools/g3cli` (measure, repair, boolean, resolve, remesh, simplify, uv,
  convert; JSON results with result codes; `g3cli mcp` over stdio)
- [x] Analysis building blocks: wall thickness (`MeshWallThickness`: ray, shape diameter function, inscribed ball /
  medial axis), deviation maps (`MeshDeviation`, statistics in `DeviationStatistics`), primitive fitting
  (`PrimitiveFit3`: plane, sphere, cylinder, cone; RANSAC + least squares)
- [x] Evaluation metrics, so that optimization decisions do not rest on Hausdorff distance and volume IoU alone (they
  miss lost features, reversed patches and topology changes): `MeshFidelityMetrics` (F-score at relative thresholds,
  Chamfer distance, normal consistency and the share of reversed normals, Edge Chamfer distance and edge
  precision / recall on sharp edges), `TriangleQualityStatistics` (Verdict metrics as distributions),
  `MeshTopologySummary` (components, Euler characteristic, genus, boundary loops, changes).
  - [x] In the benchmarks: MeshRepairBenchmark (`fm_*` fields, `analyze_fidelity.py` columns and flags, baseline on
    Thingi10K and Objaverse with the outer surface measures), RemeshBenchmark, UVAtlasBenchmark (UV quality, charts
    that are not discs)
  - [x] Volume IoU restricted to the outer surface: `MeshFidelityMetrics.OuterVolumeIoU` (solid of the reference's outer
    faces, classified in rounds, innermost interior faces first), next to `VolumeIoU`; `fm_oviou` in the benchmarks.
    Result on Objaverse (300 objects): the repaired count stays 65, and under the outer surface Hausdorff criterion it
    drops 121 → 115; the IoU misses are real volume losses, not interior faces (benchmarks/MeshRepairBenchmark README).
    The winding number IoU stays the criterion
  - [x] Curvature fidelity: `MeshCurvature` (Meyer et al. 2003: mixed areas, mean curvature normal, angle deficit;
    degenerate, boundary and bowtie vertices handled) and in `MeshFidelityMetrics` the curvature errors at corresponding
    points, the 1-Wasserstein distance of the distributions and the total absolute curvatures (`fm_h_*`, `fm_k_*`), in
    MeshRepairBenchmark, RemeshBenchmark and TerrainBenchmark (Hambach DGM1: the F-score is 1 for every TerrainGreedyTIN
    result, the curvature measures order them by MaxError)

#### Verifiable agent work

- [ ] Verifiable agent work ([QA.md 4a](../QA.md#4a-making-agent-work-verifiable)): first the machine checks (new tests fail
  on old code, package validation against 1.0.324, banned APIs in exact code), together with a mutation shard per new
  robustness-critical module (the runs on PRs are incremental: tests/mutation/README.md). Acceptance
  against references for the 2D meshing ([strategy](../design/ACCEPTANCE_STRATEGY.md)). The other items go with the modules they touch.
  - [x] Boolean metamorphic and property tests ([implementation plan](../design/BOOLEAN_PROPERTY_TESTS.md), QA §4a
    items 9 and 10): volume identities, partition reconstruction, commutativity, vertex/triangle permutation and
    conforming subdivision; CsCheck campaigns with shrinking and replay on net10.0, the fixed corpus also on net48;
    analytic box oracle. Finding: `SafeRounding` moves exact vertices of pieces below its degenerate threshold
    (`ExactBooleanPropertyFindings`, skipped until fixed in its own tier-L PR).
  - [ ] CsCheck property campaigns beyond the boolean (owner 2026-11-08; after the exact-boolean merge queue; one
    bounded Sonnet task per area, test-only, findings go as bugfixes to the owning session), in this order:
    1. Repair and rounding (`MeshRobustRepair`, `MeshRoundingRepair`; done 2026-11-09 as QA 2.0 T3:
       `RepairCampaignTests`, findings F1-F3 in `RepairCampaignFindings`): a generator of multi-component inputs with
       very different sizes and distances (it would have found #420 and #425); properties: no defect the input does
       not have, `Apply() == true` implies clean by `NotCleanReason`, every vertex displacement <= MaxDrift, 2^k
       scale invariance.
    2. 2D mesher (`QualityMesh2`) against the independent oracle (fast since #411 / #427): random polygons with
       holes, near-parallel and near-touching segments; properties: input segments are unions of output edges,
       angle bounds, conformity. **Done 2026-11-10 (QA 2.0 T5):** `QualityMesh2PropertyCampaign.CsCheck.cs` (seven families: polygon with
       holes, touching, wedge, soup, near contact, grid, extreme scales; 8 to 50 seeded samples each in CI, category `Campaign`), cases and
       properties in `QualityMesh2PropertyCase.cs`, fixed examples in `QualityMesh2PropertyExamplesTests.cs`. Large runs:
       `G3_PROPERTY_SAMPLES=10000` (about 60 000 samples). Findings: #496 (input angles below 60 degrees are small pairs), #499
       (oracle rule O-G, the grid tube); `TrianglesOnDegenerate` was fixed by #512; fine-grid `AngleBelowBound` was an oracle gap (hull edges taken whole on the grid, #534); the spike case (`VertexUnused` / `SegmentMissing`, a lobe of 5.5 px²) was settled by owner decision B (the reference is the rounded input, the oracle's lobe bounds are gone). The 10k strict grid run has no finding left; the filter for open grid classes (`G3_PROPERTY_STRICT=1` turns it off) stays for new ones.
    3. Alpha wrap on random soups: closed, manifold, no self-intersection, encloses the input, distance band,
       deterministic; shrinking to minimal pinch / cap cases. **Campaign done 2026-11-10 (QA 2.0 T6):**
       `AlphaWrapCampaignTests.CsCheck.cs` (nine scene kinds: points, box, sphere, sheet, two boxes, coplanar points, collinear points,
       clustered duplicates, sliver tetrahedron; sizes 2^-30 .. 2^6, moved up to 2^14 sizes, relative alpha 5 .. 40, relative offset 100 ..
       2000; the guarantees of `AlphaWrapTests.CheckWrap`, repeat on the same and on a new instance and the 2^k scaled input bit-identical;
       20 seeded samples in CI, category `Campaign`). First run, 1 500 samples: one finding, `Status = Failed` ('result box corners on
       the result') for flat input at relative alpha 5 to 8 (13 % of 299 seeds of 30 coplanar points at 5, 11 % at 6, 4 % at 8, none at
       10 and at the default 20). **Fixed** (bugfix PR): a flat input gives huge cells with box corners above and below a plane of Steiner points;
       a pinch at such a point made the manifold step move them inside. The refinement at non-manifold spots could not place a point for
       them (its depth guard), and with `RefineNonManifold` off nothing refined at all. On the retry, a pinched cell with a box corner gets the
       projected circumcenter if it lies strictly inside the circumsphere (without the depth), and the retry of `Compute` after box corners on
       the result refines at non-manifold spots whatever `RefineNonManifold` says. 150 seeds at relative alpha 5 and 8, both settings: 0 failed (before: 17 and 7 of 150 with the setting off, 3 and 0 on).
    4. Smaller: `MarchingCubes` `LinearEdges` enclosure on random SDF compositions (QA 2.0 T11, done 2026-11-10,
       `MarchingCubesCampaignTests.CsCheck.cs`: random unions and subtractions of 1-Lipschitz sphere, box, torus and capsule SDFs;
       LinearEdges at the normalized recipe of CONSERVATIVE_MC_AUDIT.md: no exception, closed, valid, every sampled point of {f <= 0}
       enclosed (winding > 0.99); all four root modes of `MarchingCubes`: parallel equals serial, a repeated run agrees, and `MarchingCubesPro` (LinearEdges only) has the same vertices and triangles by coordinates; the
       field, bounds, cell size and level scaled by 2^-9 and 2^11 give the same mesh bit for bit; 20 samples in CI. 4 000 samples: no
       finding; scenes whose shape reaches the extraction boundary (6 of 4 000) are outside the recipe and keep only the determinism and
       scale checks). Terrain metamorphic relations (never steeper, cut + fill consistent) are still open.
    5. Reducer and Remesher (QA 2.0 T7, done 2026-11-10): `RemeshReduceCampaignTests.CsCheck.cs` (sphere, noisy sphere, torus, noisy torus,
       two spheres, open terrain; sizes 2^-30 .. 2^6; Reducer: valid, finite, closed stays closed, Euler characteristic and components,
       no bowtie, positive volume, MaxDeviation on vertices and centroids also over a second call on the same instance, `PreventFoldOver`
       on terrain, repeated run and 2^-9 / 2^11 scaled input bit-identical; Remesher: the same topology checks, parallel smoothing equals
       serial, repeated and scaled bit-identical; 12 (Reducer) and 20 (Remesher) samples in CI; scaling by 2^k only, the other similarities are covered by the invariance tests). Known deferred item R13 (`MeshIterativeSmooth`, non-finite input) is out of scope by construction (finite meshes); R14 (Reducer below scale 2^-25) was fixed by #549, so the sizes reach 2^-30 (and 2^-39 scaled). 1 500 Reducer (terrain noise as above) and 4 000 Remesher samples: Remesher
       no finding; Reducer one open finding (partial effect known from S1): on a noisy terrain (input a height field) `PreventFoldOver` still leaves a triangle slightly past vertical (normal z -0.01 .. -0.13). 200 seeds, 17 x 17 cells, 35 % kept, with the guard (without): vertical noise step 0: 0 (0), 1: 7 (46), 2: 6 (66), 3: 6 (71), 4: 29 (104); the guard needs only a positive dot with the absorbed reference normal. Counted by the campaign, `G3_PROPERTY_STRICT=1` fails on it.
    6. Terrain slope design (QA 2.0 T11, terrain relations, done 2026-11-10): `TerrainSlopeCampaignTests.CsCheck.cs` (a closed polygonal
       toe with cut, fill or Auto, on the outside or inside, ratios 1 to 3, wavy terrains with jitter, flipped grids, 0 to 3 no-data
       triangles at a corner; after a result: `MaxSlopeRatio` at most 1, the catch-line and composite oracles of `TerrainSlopeCatchLineTests`,
       the design's cut and fill volumes against `TerrainVolumeDifference` of terrain and composite, a second Compute on the same instance
       and a new instance equal bit for bit, 2^-9 and 2^11 scaled equal bit for bit, translated to UTM the same status and catch lines
       and close volumes; 5 samples in CI, 4 s). 1 800 samples: one open finding: a closed toe with the slope on its inside (a cone to an apex
       of needle triangles) is certified only after retries of the exact check (4 attempts, slope margin from 1e-6 to 5e-4) and ended once
       in about 500 such designs with `SlopeViolation` (a safe failure: fill, 4-gon r 13, 1:1, jitter, grid 24x18, seed 70671); the same
       design on the outside is certified at once. Second open finding: `Direction.Auto` on a terrain that tilts through the toe plane ends, with the failing catch point at a toe edge, with `SlopeViolation` ("the composite is not certified: its catch points moved ... changed the surface by up to 0.23, where at most 0.0127 fits into Tolerance", a safe failure; 1 of 700 designs, tilt 0 and 1 certified). Both counted by the campaign (`G3_PROPERTY_STRICT=1` fails on them) and pinned as fixed examples; not fixed.
    7. Clipper2 addon (QA 2.0 T10, done 2026-11-10): `Clipper2CampaignTests.CsCheck.cs` in `tests/geometry3Sharp.Clipper2.Tests` (CsCheck added
       there for net10.0, with its own small runner and the same environment variables): random sets of stars, rectangles, stars with holes,
       disjoint pairs and finely sampled circles, placed freely, as an identical copy, nested at 0.3 size, with a shared rectangle edge, or apart, at scales 2^-10 .. 2^10 and far from the origin,
       against `Oracle.cs`: union, intersection, difference and xor well formed and equal to the Boolean operation on the memberships of the
       inputs away from the boundaries, the area identities, round offsets both ways by the distance to the input, `Simplify` within epsilon,
       `Simplify` also the other way (every input vertex within 3 epsilon of the result: SimplifyPaths measures against the neighbours' line, so removals drift, 1.04 epsilon seen), `ClipPolyLines` (intersection and difference: the pieces lie on the input lines on the kept side, no kept part missing), a repeated call and the 2^-9 / 2^11 scaled input bit-identical; 20 samples in CI. 8 000 samples: no finding. (Minkowski sums
       and polyline offsets are not covered yet.)
    8. Fuzz targets, second wave (QA 2.0 T13; targets done 2026-11-10; the libFuzzer campaigns are #624, groups (a) and (b)
       done 2026-11-12, see the rollout status below; the third wave #686 is merged, 2026-11-15): `tools/MeshFuzzPilot` got `remesher`, `reducer`,
       `quality-mesh2` (judged by the acceptance oracle of the mesher) and `clipper2` (Boolean on raw rings against a winding check, offset,
       simplify), each with self-test contradictions (the branch each check takes), seeds, the replay tests, option bytes after the queries, and a
       `random <n> <seed>` smoke command that needs no libFuzzer; `run.sh` also instruments the Clipper2 dlls. Smoke runs after the independent
       review (about 10 000 inputs per target): remesher and reducer no finding, clipper2 one open class (a self-intersecting input ring gives an outer ring of
       negative area), quality-mesh2 two open classes (`AngleBelowBound` in every quality mode, about 1 in 700; `VertexUnused` / `SegmentMissing` at far or tiny coordinates). All pinned in
       FINDINGS.md and gated in the targets (`MESH_FUZZ_STRICT=1`), none fixed.
    9. Fuzz targets, third wave (QA 2.0 gap list, 2026-11-12): `tools/MeshFuzzPilot` got `marching-cubes`, `terrain-tin`, `mesh-cut`, `insert-polygon` and `trim-loop`
       (`Targets3.cs`, README "Third wave"), each with self-test contradictions, seeds and the `random` smoke command. Smoke runs (2 500 to 4 000 inputs per target and seed):
       marching cubes and terrain no finding; the editing operations gave classes that are domains now or one gate (FINDINGS.md, third wave). The libFuzzer campaigns ran
       (2026-11-13/15): bugfix issues #854 and #855 (terrain, fixed in #889 and #890) and #856 (`MeshMeshCut` contact, `RefuseContact` in #867); the 1 947 `insert-polygon`
       artifacts are untriaged.
    Rules: campaigns get their own test category that the Stryker test filters exclude (no extra time per mutant);
    CI runs a small seeded campaign, large campaigns run locally or on a Haiku runner; every failing seed becomes a
    fixed example test (QA.md 2.4).
  - [ ] Further test tools (owner 2026-11-08; one bounded task each):
    - [x] Changed-line coverage gate (QA.md item 8) with coverlet (MIT): core, Clipper2 and CLI changed executable
      lines require 100% coverage across the Linux test runs, checked weekly on master (since 2026-12-03; nightly before) and on demand (`coverage.yml`, not on PRs: runner cost), each uncovered line named with its PR; missing evidence fails closed. No global
      threshold or extra test campaign. See [QA.md 2.6](../QA.md#26-coverage-in-ci).
    - FPTaylor (MIT, QA.md item 12): new floating-point filter bounds also derived by the tool and compared with
      the hand derivation (complements Z3, which checks logical rules).
    - Coverage-guided fuzzing of the readers with SharpFuzz (MIT) + libFuzzer, beyond the blind `ReaderFuzzTests`;
      long runs on a runner or the owner's machine, not in CI; every crash becomes a fixed example test. An initial
      STL pilot and replay workflow are in [ReaderFuzzPilot](../../tools/ReaderFuzzPilot/README.md); the campaigns for the
      other readers were the `local` issue #623 (closed 2026-11-15).
    - Coverage-guided fuzzing of the mesh operations (owner 2026-11-09): [MeshFuzzPilot](../../tools/MeshFuzzPilot/README.md)
      decodes bytes into small closed meshes at every binary scale and runs ExactMeshBoolean, MeshRobustRepair and
      MeshRoundingRepair; a finding is an exception, a timeout or a result that contradicts its own claim, and becomes
      a procedural regression test in its own bugfix PR.

#### QA 2.0 milestone

**QA 2.0 (owner 2026-11-09):** the new test tools go from pilots to broad use across the library. They are:
SharpFuzz + libFuzzer (STL reader pilot #442; mesh-ops pilot after #449), FPTaylor (#436), Z3 (#400, #407, #443),
CsCheck property campaigns (the list above), changed-line coverage with coverlet (#434), mutation shards (#403, #445)
and the test tiers and time limit (#447, the backlog program).
- **Step 1, inventory (Sonnet session started 2026-11-09):** a matrix tool x area (readers, repair / rounding, exact boolean, alpha wrap, 2D mesher and
  oracle, Clipper2 addon, MarchingCubes / contouring, terrain, remesher / reducer, spatial queries), each cell with
  what exists, what the tool would check there, the expected finds and the cost. Then a rollout order by ROI for the
  owner.
- **Rollout:** one bounded Sonnet task per (tool, area), test-only. Findings become procedural regression tests in
  bugfix PRs of the owning area. Long campaigns run on a runner or the owner's machine, CI runs small seeded ones.
  Every addition respects the test time limit and the test tiers.
- **Done when:**
  - every reader and every public operation that takes untrusted geometry has a coverage-guided fuzz harness with
    a replay corpus;
  - every floating-point filter has a tool-checked bound (FPTaylor) and every filter or termination rule a Z3 lemma;
  - every robustness-critical module has a property campaign and a mutation shard;
  - the changed-line coverage gate runs weekly (owner 2026-12-03) and its findings are worked off.
- **First results (mesh-ops fuzz pilot, Boolean session, 2026-11-09, 45 min, 3 workers):** two real defects, each
  in a bugfix PR: #451 (`DMeshAABBTree3` top-down build: stack overflow / IndexOutOfRange when extreme centroids are
  adjacent doubles, and every triangle dropped above ~1e154 by an overflowing `LengthSquared`), #452
  (`MeshRoundingRepair.fix_degenerate` hang for components below ~1e-154). Sweep list, not fixed yet:
  `DMeshAABBTree3` ray and inside queries fail on a sphere of radius 1e100 (`FindNearestHitTriangle` -1,
  `IsInside(centre)` false; probably absolute tolerances in the ray code); `MeshRobustRepair` takes 4-11 s on 4-12
  triangle inputs through the wrap / solidify fallbacks (performance, not a hang). Later state (QA20_STATUS.md): the
  ray / inside failure is fixed (#493); the repair time was bugfix issue #636 (closed, fixed by #703).
- **Step 1 done (2026-11-09, analysis session):** [design/QA20_INVENTORY.md](../design/QA20_INVENTORY.md) has the matrix
  tool x area, the gap list of public operations without a fuzz harness or property campaign, and the rollout order
  (T1-T15, each with its "done when"). Top of the order: sweep table extension, mesh-ops fuzz harness on master, CsCheck repair / rounding.
- **Supported input range (owner 2026-11-09, [QA.md 2.5a](../QA.md#25a-supported-input-range-correct-inside-fail-gracefully-outside-owner-2026-11-09)):**
  findings are judged against a documented range per module: inside, a wrong result is a bug; outside, only a crash,
  a hang or a false success is fixed (cheaply, by a range check), anything else is a documented limit. Task (Sonnet,
  docs and tests): set the range per module (coordinate magnitude, scale disparity, size), write it in the class docs
  and the QA.md table, move the generators to sample inside it plus a small out-of-range sample, and re-classify the
  open sweep / fuzz findings (radius-1e100 ray queries, the 4-12 triangle repair times) under the two properties.
  **Ranges set (2026-11-10):** QA.md 2.5a has the table (per module magnitude, disparity, measured limits) and the class docs the
  "Supported input range" paragraphs; range-check bugfix PRs per module and the generator / fuzz domain changes follow.
- **Timing:** the inventory after the Exact Boolean 2.0 and Alpha Wrap 2.0 milestones; the rollout next to the
  CLI / MCP update. The mesh-ops fuzz pilot (Boolean session, after #449) is its first piece.
- **Rollout status (2026-11-12):** step 0, the status of T1-T15 against their done-when, is
  [design/QA20_STATUS.md](../design/QA20_STATUS.md) (#635). Merged 2026-11-12: #639 (spatial structures, inventory cell K),
  #641 and #642 (T14 Z3 termination lemmas), #643 (T10 Z3 frame lemma), #646 and #648 (gap-list operations), and the three bugfix PRs they led to: #655 (#647,
  `VoxelSurfaceGenerator` honours `MaxMeshElementCount`), #656 (#644, `ConvexHull2` is scale free: it works on a copy scaled by a power of
  two, also for an overflowing extent) and #657 (#645, only `QT_DOUBLE` and `QT_INT64` are supported, said in the comment and the
  message), and #682 (37ee4a57, `Similarity.All2D()`: the 2D tests use the similarities of the plane, see QA.md,
  "Similarities"). #627 (T12 FPTaylor) is merged; #686 (MeshFuzzPilot third wave) was merged on 2026-11-15.
  The `local` issues #636 (repair time, F2), #637 (F5) and #638 (F7) are closed, fixed by #703, #687 and #688. #628 was fixed by #634 (merged).
  MeshFuzzPilot overnight campaigns (#624, `local`, owner's machine): groups (a) boolean and (b) repair done
  2026-11-12 (raw output on branch `runs/mesh-fuzz`); filed #710 and #711 (Exact Boolean 3.0 queue, exact-boolean.md) and
  #712 (`MeshRobustRepair` 5-52 s on 4-20 vertex inputs inside its range; same cause as #636, fixed by #703: 50.6 -> 2.9 s and
  6.5 -> 1.0 s; optional lever: the remaining 2.5 s of the soup case are the solidify contour of a 1e-23 input, not profiled).
  #624 is closed (2026-11-15); #710, #711 and #712 are closed (#711 on 2026-11-15, after #769), so a
  second round of (a)/(b) is now up to the owner.
  Tests above 20 s (#692-#698): #692 and #693 in the AW3 tail report; #694, #695, #696 (#691, #704, #706), #697 and #698
  with the backlog session (#694 split into 13 parts, #715; #695 Nightly plus a reduced PR test, #714; #697 FoldedCluster
  row Nightly, base plus one frame in the PR tier); CoreMath coverage round 2 (#716) found #718 (`CoreMath.Exp(2^-53)`
  returns 1.0, port error in the tiny-argument check; closed 2026-11-12); the flaky net48 tests #671 and #676 are
  closed (#683, #684). Status 2026-11-17: #692-#697 closed (#696 on 2026-11-15), #698 open.

#### Test suite on German Windows

**Test suite on German Windows (2026-11-04):** merged in #383 (test fixtures and pinned messages formatted invariantly, CRLF-normalized generated-file check, de-DE / en-US regression tests; the production .poly/.node/.ele writers were already invariant). CI shards rebalanced in #381 (envelope tests to net48 shard b: a 39 min, b 30 min; the mesher tests are the bulk of a). Open, small: `QualityMesh2CollapsedPartsReportTests.Oracle_ManyCollapsedPointsAreCheap` and `Predicates_MatchTheOracle_AtAllSizes` fail only in a full local run (pass in isolation): wall-clock budgets under CPU contention, the same class as the oracle timing test fixed with a DisableParallelization collection; check whether they belong there. Closed 2026-11-08, not reproduced (see "Two wall-clock tests" under Open).

#### Plans fact-checked 2026-10-30

Plans, fact-checked on 2026-10-30; each states the owner decisions it still needs. The implementation or audit work remains open.
Tasks 4 to 6 can start independently once those are made; for task 4 they are made.

- [x] **4. DAP bug fixes (E.2):** [audit and adoption plan](../design/DAP_BUGFIX_AUDIT.md). Audited 2026-11-01: the
  delta from `8f185f1` to `a2a4b9f` (and on to `158507b`) has no bug fix that applies here; it has formatting, API
  breaks, behavior changes and features, plus defects of its own that the [audit result](../design/DAP_BUGFIX_AUDIT.md#audit-result-2026-11-01)
  lists so later feature ports avoid them. New features remain blocked on individual provenance.

Task 5 (honest terrain metrics) is on [terrain.md](terrain.md#task-5-honest-terrain-metrics).

- **6. Upstream deviation ledger (E.5): dropped (owner 2026-11-11).** The fork differs too much for a per-file
  inventory to stay useful, and there is no package or upstream contact to serve. What users of 1.0.324 need stays in
  [UPSTREAM_CHANGES.md](../UPSTREAM_CHANGES.md): every changed semantics of an inherited class gets a row there, and
  `dotnet pack` validates the API against 1.0.324. If a public package or upstream contact comes, write only a short list of
  separable fixes.

#### Quality bar: when it's done

No public package is planned (owner 2026-11-16). The quality bar stays: the library "just works", that is, the operations give correct, documented results on hard inputs
without tuning, and it compares with the leading geometry processing libraries (eg the top of
[github.com/topics/geometry-processing](https://github.com/topics/geometry-processing): libigl, geogram, PMP,
cinolib, geometry-central, Manifold) on the operations it shares with them.

- [ ] Hard cases from the issue trackers of those libraries reproduced as tests here (docs/QA.md 2.11), and passing. Booleans done (`ExactBooleanIssueCasesTests`); repair and alpha wrap merged in #326 (24 failure modes, MinimalHoleFill fix); groups 2-4 merged in #330 (2026-11-02); P3 by design (#349); Q2/Q3 (watertight exact ray-triangle: repair CPU +0.9 %, tree queries +2-29 %, single Intersects 4.2x, 260/260 boolean hashes) in #341 G3 (relative path-trace tolerance) in #343 and P1 (FlippedTriangles status, degenerate-UV rule relative to the surface triangle; UVAtlas A/B identical) in #346 and G2 in #347 (2026-11-03). **The fix list is complete** (2026-11-03): fixed R1, S1, G1-G3, P1, P4, Q1-Q3 and the Reducer and constraint bowties; P3 by design; R2 a limitation; P2 (Disk iteration, parked as research), S2 and S3 (upstream defaults kept, OPERATIONS.md recommends the guards) open, pinned and documented as decided. Follow-ups: the ray batch API (Later), the P1 collapse itself (closed 2026-11-12 as a limitation; the real fix, virtual fan vertices or spectral conformal, is research); the flip-guard follow-up (the regressions a remesher flip-guard default would cause) is closed: the Remesher defaults stay upstream's (owner November 2026); the other operations started 2026-11-02 in a QA session (repair and alpha wrap, Reducer / Remesher, geodesics and parameterization, queries; mesher and terrain failure modes collected only). Findings in [ISSUE_CASE_FINDINGS.md](../ISSUE_CASE_FINDINGS.md); owner 2026-11-02: every finding is fixed (correct first, then fast), distributed: QA session Q2+Q3 (exact ray/triangle crossings, IsInside), G3, P1, then G2, P2, S2, S3, P3; 7b session R1 (orientation rule for crossing components; merged in #333 on 2026-11-03: crossing components keep their orientation, A/B 3 inputs now accepted exactly instead of falling back, controls 1.008×), then S1 merged in #336 (2026-11-03; Reducer fold-over guard from area-weighted original normals plus a boundary ear rule, owner: PreventFoldOver default on, UPSTREAM_CHANGES row; noisy terrains 20/110 → 7/0 folds/walls, time on/off 1.00-1.14x, with MaxDeviation 1.01-1.02x)

### Open for the future (2026-11-15)

List updated 2026-11-17 (the heading keeps its date because ROADMAP.md links to it).
Done and removed from this list: #824 (closed 2026-11-16), #858 (closed 2026-11-17, answered by the owner's thread A/B of #962), #866, #888 and #947 (closed 2026-11-16), #883 and #891 / #892 / #942 / #951 (determinism and casts), #789 (#934), #884
(hausdorff shard), #868 (`g3cli offset --method mesh_offset`), the fuzz campaigns #623 / #624 and wave 3 #686, #756,
#696 (closed, owner 2026-11-15: extreme frame in Nightly), #952 (no automatic CI on drafts), #954 (faster suite).

1. Coverage gate (`coverage.yml`): red in every scheduled and dispatched run 2026-11-12 to 2026-11-15 (uncovered lines of #774 and #867), green on 2026-11-16 after #959, red again on 2026-11-17 in the step "Changed-line coverage" (dispatch and cron run; last 4 runs through 2026-11-21 green — plan #1239).
2. Scheduled mutation runs: diagnosed 2026-11-17 ([QA.md 2.12](../QA.md)): one run with two job timeouts on since-split shards (11-02), two cancels from coordinator sessions (11-09 most likely, 11-17 approved, to free the runners for the 3.0 gate), and an old concurrency group (`mutation-${{ github.ref }}`, cancel-in-progress) that let late cron runs cancel dispatch runs, fixed in 8f0c5c8e; no current workflow or guard defect. The late-cron proposal is closed: late cron runs stay as they are (owner 2026-11-17). Narrowed mutation filters in CI: [plan #1242](../plans/platform-narrowed-mutation-filters.md).
3. Runtime watch rule (#888, owner 2026-11-15; #888 closed 2026-11-16): the 20 s hard limit is for tests; tail cases are judged by the
   regression rule only, once a baseline exists ([QA.md 3.3](../QA.md#33-runtime-watch-extreme-cases-nightly)).
4. Done: #913 and the rest of #615 (#958) are merged.
5. Tests and CI: #698 (full-run starvation; open; [plan #1243](../plans/platform-tests-above-20s.md)), #947 (slow fuzz units: the oracle, not the library; measured and partly fixed, closed 2026-11-16, [meshing2d.md](meshing2d.md)). A third net48 shard only if the queue wait is
   short and shard b stays the critical path (check 2026-11-16; [plan #1272](../plans/platform-third-net48-shard.md)).
6. Determinism: #804 audited and converted (2026-11-16, [CAST_AUDIT_804.md](../design/CAST_AUDIT_804.md)); #804 closed; the sizes that are still too large after saturation are a documented limit (owner 2026-11-16; the same on every runtime).
7. net48 vs net10 comparison #929 (open): the owner's local run (2026-11-15/16). Thread scaling #858 is closed (2026-11-17).
8. Clipper2: #955 (remaining failures after #949) is closed with #1059 (merged 2026-11-17): 73 grid-rounding losses (oracle allowance), 1 resolution-dependent engine error, 8 zero-area rings at the 40-bit default; all 82 reproduced and pinned. No engine port or frame change.
9. Thingi10K full corpus: the draft PR #385 was closed unmerged on 2026-11-16 (its final results, 10 000 models per mode, are in its description).
10. .NET 11 migration (investigated; compatibility policy under review; [plan #1271](../plans/platform-dotnet-11-migration.md)).
