# Alpha wrap, repair, Reducer and Remesher

Part of the [roadmap](../ROADMAP.md).

- **Scope:** `MeshAlphaWrap` and the wrap fallback of `MeshRobustRepair` (quality pass, raw-wrap fixes, wrap
  resolution), the volume checks of the repair, the envelope (stage 7), the `Reducer` and the remeshers (degenerate
  triangles, self-intersections, thin walls, feature pinning).
- **Status (2026-11-17):** Alpha Wrap 2.0 done (owner 2026-11-09); Reducer / Remesher 2.0 done 2026-11-09; Alpha Wrap
  3.0 done (defaults decided 2026-11-17: lever 6 K and the raw-size budget stay opt-in, see "Open for the future" item 1);
  its targets were set (owner 2026-11-12; phase 1 done, see [ROADMAP.md](../ROADMAP.md#now); PR 0 #651, L4 #670
  and L1 #681 merged, L3, L3b and L2 dropped; the 800 run with a tail report and the CGAL comparison done 2026-11-12;
  lever 6 K merged as opt-in (#736, 2026-11-13); the raw-size budget merged as opt-in (#846, 2026-11-13); (B), the
  round-based parallel carving, is #774 (merged 2026-11-15; owner: `RoundWindow` 256 by default, 0 as the opt-out).
  #747 (wrap simplification not certified) is done: its retries (#763, #840) certify every wrap of the 800 sample, and a first-pass
  guard is a no-go (upper bound 2 of 800 meshes, 2026-11-15). The runtime watch (#726) reports
  wrap pipelines of 21.9-77.7 s on 18 Thingi10K cases (#888). Earlier: wrap quality (#292), wrap resolution (#280), raw-wrap
  fixes (#311, #317), the volume check (#305) and Reducer A (#324) are merged; the envelope stopped (owner 2026-11-01).
  The remesher items of Phase 2 stay open (measured 2026-11-17, #1075, no default changed; see below); the Remesher rim folds (#621) are fixed by #640 (merged 2026-11-12).
- **Related:** [design/ALPHA_WRAP_QUALITY.md](../design/ALPHA_WRAP_QUALITY.md),
  [ALPHA_WRAP_PAPER_NOTES.md](../design/ALPHA_WRAP_PAPER_NOTES.md), [ENVELOPE.md](../design/ENVELOPE.md),
  [VOLUME_CHECK_SAMPLING.md](../design/VOLUME_CHECK_SAMPLING.md),
  [RESEARCH_REDUCER_REMESHER.md](../design/RESEARCH_REDUCER_REMESHER.md),
  [REDUCER_SPECULATIVE_CERTIFICATION.md](../design/REDUCER_SPECULATIVE_CERTIFICATION.md),
  [SELF_INTERSECTION_PATCH_CERTIFICATE.md](../design/SELF_INTERSECTION_PATCH_CERTIFICATE.md),
  [INSIDE_OUTSIDE_OPEN_INPUTS.md](../design/INSIDE_OUTSIDE_OPEN_INPUTS.md); hotspots in [hotspots.md](hotspots.md).

### Open

#### Alpha Wrap 2.0 (milestone)

**Result and close (owner 2026-11-09): Alpha Wrap 2.0 is done.** Final 800 run (master dfc93fdb, seed 2611, 300/3000,
library defaults, quality pass off, one process at a time on a 4-core machine; raw rows on runs/alpha-wrap-2 f800/,
000ae12e) against the pre-2.0 800 run: guarantees 800/800, no timeouts or crashes; contract 1 proven exceedance
(111959, 1.093, #317 stop rule); 0 triangles < 0.5° and 0 > 170° on every mesh (before 7 and 14676); p01 median 11.34°,
min 10.62° (before 7.62° / 3.49°); raw p01 median 20.11° (before 17.41°), raw >= CGAL on the T1 100; F-score 0.1 %
median 0.9914 (before 0.9911), IoU median 0.9805 (0.9803); final triangles +17 % (paired median). Speed: 611 of 800
within max(5 s, 50 µs × raw triangles), 92 of the 189 others within 10 %, 168 within 25 %; pipeline median 5.83 s, p90
11.88 s, max 97.5 s. Owner decision: close 2.0 with this documented; the speed levers go to **Alpha Wrap 3.0**: in the
189 over budget ~60 % of the time is the wrap itself (intersection oracle 14 %, Delaunay insertion 13 %, touch 12 %,
the two pinch passes 18 %), reduction 17 %, certification 7 %; together with parallelism. The Reducer / Remesher 2.0
hand-over is docs/design/PARTITIONED_REDUCTION_HANDOVER.md (#454).
**Reducer / Remesher 2.0 (owner 2026-11-09):** baseline in #457 (benchmarks/ReducerRemesherBaseline,
docs/design/REDUCER_REMESHER_20.md): topology kept and deterministic everywhere; Reducer 3.2 µs/tri, p01 0.6° on real
meshes, self-intersections created in 9 of 19 clean inputs; Remesher 11-23 µs/tri, degenerate triangles in 17 of 20,
self-intersections in 14 of 19, not bit-identical under 2^k in 4 cases. Targets: T1 Reducer quality / target within the
genus limit, T2 Remesher clean with p01 >= 5°, T3 self-intersection check by default at <= 4x / <= 8x (via #432's
slabs), T5 bit-identical 2^k scaling, T6 a fidelity gate; T4 (Remesher speed 1.3-1.5x) later. Opt-in first; the default
flips only after an 800-mesh run shows nowhere worse and the speed target met. Partitioned reduction stays internal
until T3 is measured. Order: T5, T2, T1, T3, T6, one PR each. **Closed 2026-11-09** (REDUCER_REMESHER_20.md section 11: #466 T5, #468 T2,
#469 T1, #470 T3; T4 below).
**Alpha Wrap 3.0 (owner 2026-11-09; starts once Exact Boolean 2.0 is closed):** speed and parallelism on top of 2.0.
Starting point (final 800 run, the 189 meshes over budget): pinch passes 18 %, reduction 17 %, intersection oracle 14 %,
Delaunay insertion 13 %, touch test 12 %, certification 7 %. Levers: (1) intersection oracle and touch test through
batched queries on the input tree (#448), cheap prefilters, per-facet caching; (2) Delaunay insertion in spatial
(BRIO / Hilbert) order with a compact tetrahedron layout and fewer allocations; (3) parallelism: evaluate the carving
candidates' gate tests in parallel batches and apply them serially in a fixed order (deterministic), certification in
parallel batches; (4) pinch passes more local (on #429); (5) reduction via PartitionedReducer (#470) and an incremental
tree (shared with Reducer / Remesher 2.x); (6) sharp features via dual contouring (owner question 2026-11-09): the
library already has manifold DC (mesh_generators/DualContouring.cs, Schaefer et al. 2007, QEF vertex per patch, Hermite
data projected onto the input) and WindingContouring (DC on the winding number, robust to soups, with a
self-intersection check); measure sharp-edge Chamfer and edge F-score (the option-1 metrics) on the 20 T1 meshes for
the wrap, WindingContouring, and a wrap post-pass that moves boundary vertices toward the DC QEF points under exact
validity checks (closed, manifold, no self-intersection, angle bounds). Process: a Sonnet session measures a per-phase profile, an upper bound per
lever, a short literature check (papers only, never CGAL code) and proposes targets (e.g. 95 % of the 800 within budget,
guarantees and angles unchanged, deterministic); the owner sets them; one PR per lever, measured with the 800 harness on
the runner; Opus only for the review of the parallel determinism. Together with the Exact Boolean 3.0 idea (parallel
and memory): both use "evaluate in parallel, apply serially".

**Alpha Wrap 3.0, phase 1 and targets (measured 2026-11-12 on a measurement build; PR 0 adds only the timing keys; owner set the targets 2026-11-12).**
Profile of the 189 over budget in f800 plus 80 of the other 611, master (bit-identical to f800, 16/16 hashes) with the
contact fix's `KeepClearOf`, which the bench left out (f800 misses about 3 %); raw rows, scripts and the report on
`runs/alpha-wrap-3` (`aw3/REPORT-phase1.md`). The 2.0 split overlapped (oracle, touch and insert were totals over the
pinch passes too); separated, on the over-budget set: intersection oracle 15.5 %, touch test 12.1 %, Delaunay
insertion 12.2 %, the manifold-step trials of the pinch passes 15.8 % (about 3 full trials per mesh, only the last
needed; a confirming full trial never found a spot the local one missed, 269/269), carving bookkeeping 9.2 %,
reduction 18.8 % (regions already parallel 13.3 %), certification 6.5 %. Upper bounds (speedup on the 189, M
measured / E estimated): L1 oracle + touch free 1.40x M, 1.07x E; L2 insertion free 1.14x M, 1.02x E (BRIO / Hilbert
order does not apply: the points come online from the carving); L3 gate tests perfect on 4 cores 1.31x M, 1.23x E,
bit-identical (pure tests on stamped cells, applied serially in queue order; deterministic reservations, Blelloch et
al. 2012); L3b parallel certification 1.05x; L4 trials free 1.19x M, 1.12x E; L5 reduction free 1.23x, its serial
parts 1.04x (Reducer 2.0's area); L1+L3+L3b+L4 1.57x E, about 99 % of the 800 within budget; ceiling without parallel
insertion 1.67x. **Targets (owner 2026-11-12):** (a) >= 95 % of the 800 within budget on the reference machine
(stretch 98 %; f800: 76 %); (b) >= 1.4x pipeline speedup on the 189 against master on 4 cores; (c) guarantees, angle
floors, fidelity and determinism unchanged, PRs 1, 3 and 4 bit-identical to master. PR order: 0 bench and phase keys
(this), 1 L3 (independent determinism review), 2 L4 (not guaranteed bit-identical: where its output differs, and the
guarantees there), 3 L1, 4 L3b, 5 L2. Lever 6 re-measured on DC A+B: B clean 20/20 (before 19/20), Chamfer 0.22x, still
no offset and 17870 triangles > 170 deg at 3.3x time; C3 unchanged (+40 % time); not built now (owner 2026-11-12).
**L3 dropped (owner 2026-11-12).** The bit-identical spike (gate tests of the queue's top gates precomputed in parallel,
used only while the stamps of both cells match; output hashes identical) is slower: only 36-40 % of the tests are in the
window before the carving pops them (the priority flood mostly pops gates it just pushed; a deeper window covers less),
which bounds it at <= 1.085x at zero overhead (`runs/alpha-wrap-3`, `aw3/L3-SPIKE.md`, the reference). Decision: (A) go on
with L4, L1, L3b, L2; target (b) lowered to about 1.25x on the 189 against master on 4 cores, (a) and (c) unchanged. (B), a
deterministic round-based parallel carving (independent gates per round, deterministic reservations; serial = parallel and
2^k bit-identical, but not master's output), is a future research item: a guarantee argument first, then a probe, then
an owner decision on (c) for it. (Later built as #774, see the lever choice below.)
**L4 (PR 2):** the manifold step faster, bit-identical (no star search for a vertex whose result facets form
one closed cycle in its link, Jordan; stamp arrays instead of dictionaries in the same order; volumes only when needed;
stars kept between trials without an insertion), and the first pinch pass leaves its confirming full trial to the
second (output different only where that trial would find a spot the local ones missed). Measured (4-core container):
A/B against master alternating on 24 meshes (16 random of the 269, 8 with the most pinch points): 24/24 identical,
trial + manifold step 0.49x (median), pipeline 0.93x (median and sum); the 269 meshes of phase 1: 269/269 identical
output (the confirmation skipped on 126), all closed and free of self-intersections, trial + manifold 0.49x.
**L1 (#681, merged 2026-11-12, 14a27e45):** the intersection oracle and the touch test faster, bit-identical (`AlphaWrapOracle`: the segment query
computes the direction's reciprocals once, no longer repeats the child box test, tests each triangle's vertex balls once;
the tetrahedron query skips BVH nodes that a face plane of the tetrahedron separates, proven without a rounding slack by
monotone rounding and the summation order of `Vector3d.Dot`; nodes as one array of structs). Measured (4-core container):
A/B against master alternating on the 24 meshes: 24/24 identical, pipeline 0.949 (sum; median 0.968), wrap 0.921,
intersection oracle 0.631, touch test 1.040 (the face test is a tail lever: 48367 touch 4.0 -> 0.57 s); the 269 meshes:
269/269 identical. Running product toward target (b): L4 about 1.075x times L1 1.054x, about 1.13x.
**L3b and L2 dropped (coordinator 2026-11-12, bounds measured on master, no PRs).** L3b (certification): `certified_within`
is already parallel (MeshHausdorffDistance: vertex queries, per-triangle bounds and refinement batches); only the 0.1
pass runs; the initial per-triangle bounds are 55-85 % of it (almost all `TriangleDeviationBounds.patch_bound`, about
12 us per call, 2-4x on 4 cores), the AABB tree of the raw wrap 5-16 %, the refinement 5-25 %. Ceiling 1.07x on the 189
(certify 6.4 % at zero cost); an allocation-free `patch_bound` (per-thread stamps, same order, same hashes) changed nothing
measurable (compute, not GC), so <= about 1.02x. L2 (insertion, per insertion): `Delaunay3.Insert` splits into the
cavity search 45 % (about 38 filtered InSphere per insertion, no exact fallback; the filter is exact code), edge linking
16 %, new cells 13 %, star check 11 %, vertex checks 10 %, location 4 %; the edge-link dictionary replaced by per-vertex
chains (same pairing, same hashes) saved 15 % of the linking: <= about 1.02x. Probe patches: `runs/alpha-wrap-3`,
`aw3/l3b_l2/`. With these, target (b) (about 1.25x) is out of reach of the bit-identical levers (about 1.13-1.15x);
the gap and the round-based parallel carving (B) go to the owner.
**Lever 6 K (#736, owner decision 2026-11-12):** the sharp-feature pass of the sharp-feature study (variant K, runs/sharp-features)
as `AlphaWrapFeaturePass`, opt-in (`MeshRobustRepair.AlphaWrapSharpFeatures`) between the wrap and the simplification; every
operation exactly checked (no self-intersection, no contact with the input, no input in the swept tetrahedra, vertices >= 0.9 offset,
angle floors). T1 (20): edge F 0.61 -> 0.875, crease normal 14.7 -> 4.67 deg, concave within 1 offset 0.02 -> 0.75, 20/20 clean, 0
crossings, 0.72x triangles, 3.8 -> 5.1 s; the study's acceptance rows met. Merged 2026-11-13 (#736), opt-in. Default decided 2026-11-17 (owner): stays
opt-in, after the 800 run 43972566855 (features: pipeline 1.33x the time, worst p01 8.92 deg against 10.61 deg;
[ALPHA_DEFAULTS_800.md](../perf/ALPHA_DEFAULTS_800.md)); corners and split retries are follow-ups.
**Owner decision (2026-11-12): focus on the worst case.** The tail (max / slowest times) and a comparison with competitors
come first; parallel approaches are worth it if they cut the tail substantially (eg 90 s -> 10 s). After #681 (merged
2026-11-12), in this order (step (1) started on master 2026-11-12):
(1) the 800 run (runner) with a tail report: every mesh above 20 s (owner rule 2026-11-12, `docs/roadmap/platform.md`:
anything above 20 s is a potential defect and gets a diagnosis: pathological input, algorithmic hotspot or size), at least the 20 slowest, raw / final triangles, time, phase split, the share
already parallel, Amdahl ceilings on 4 and 16 cores, time per raw triangle on the tail against the median (big meshes or
something pathological?); (2) a black-box competitor comparison as for CGAL 5.6 before (no source read, nothing cloned and
built) on the 20 tail meshes plus about 30 random ones at the same alpha / offset: wall time (threads stated), triangles,
min / p01 angle, certified Hausdorff; (3) the (B) probe on the tail meshes: a guarantee note, a round simulation
(independent-set sizes per round, late rounds especially) and a serial-round prototype for quality against master, with the
projected tail time on 4 and 16 cores. No PR for (B) before the owner has the results.
Status 2026-11-12: (1) done (`aw3/f800/TAIL-REPORT.md`: 99.2 % within budget, time linear in the raw size); (2) done
(`aw3/cgal/cmp50.txt`, master 14a27e45, CGAL 5.6 black box, CGAL single-threaded, ours 4 threads on 4 cores): tail 20 raw
wrap median 19.8 s / max 54.9 s vs CGAL 84.7 / 204.7 s (pipeline with simplify + certify 28.5 / 66.5 s), random 30 raw
3.5 / 10.9 s vs 18.8 / 97.3 s; guarantees 50/50 both, certified Hausdorff equal, raw triangles 5-10 % fewer, raw p01
angle 20.9° vs CGAL 21.6° (tail) and 20.1° (random), global min angle 0.72° vs 1.89° (860049). The tail is the resolution
for both; (3) the (B) probe followed (below).
A second black-box competitor (alecjacobson/alpha-wrap, MIT by its README, claims about 2x CGAL): not now (owner
2026-11-12); building and running such a tool is acceptable in principle once its licence is verified as permissive, but
only with a concrete question the CGAL comparison cannot answer.
(B) serial-round probe done (`aw3/B/`, master 14a27e45): round sizes stay ~100 to the end (ceiling 3.9x on 4 cores,
14.8x on 16), quality equal except order-sensitive min angles, not bit-identical with master; but the main carve is only
45-60 % of the time, so 40118 goes 67 s to 40 s (4 cores) / 21 s (16). Not built for now (owner 2026-11-12): the lever
choice (size budget, alpha per component, (B), the serial rest phases) waits for the performance study's ranking.
Lever choice (owner 2026-11-12, after the performance study's final report, `aw3study/REPORT.md` on
runs/alpha-wrap-3-fable, master 1230482): the tail is size, not pathology (unit costs rise with size, 80 % serial). Built:
(B) together with parallel trial passes (pinch / manifold, 18 % of the serial time), projected tail max 69 s to about
10-12 s on 16 cores, output bits change, resolution does not; a raw-size budget (about 300k raw triangles) as an opt-in
parameter, off by default (it closes lattice cavities: 40118 wrap-to-input 0.46 to 20.7 % of the diagonal), which is the
only lever under 20 s on 4 cores (13 s with (B)). (B) is #774 (merged 2026-11-15): the main carving in deterministic
rounds (`Delaunay3.PlanInsert` / `ApplyInsert`, `core/WorkerTeam.cs`, `MeshAlphaWrap.MaxThreads`); the same result for
every thread count; on 4 cores the tail 20 pipeline 760 -> 603 s (1.26x, max 87.9 -> 81.5 s), main carving 1.53x, the
normal 30 1.10x; p01 medians not lower, min angle per mesh both ways (not significant). Owner: `RoundWindow` = 256 is
the default, `RoundWindow` = 0 (master's serial loop, bit for bit) the opt-out.
The raw-size budget, built 2026-11-13 (#846, issue #694, closed): `MeshAlphaWrap.MaxEstimatedTriangles` / `MeshRobustRepair.WrapMaxEstimatedTriangles`, off by default; the size is estimated as 3 area / alpha^2 before the refinement (measured: about twice the size of closed solids, about the size of a zero-volume surface, half that of an open sheet), above the budget alpha and offset are scaled by sqrt(estimate / budget), reported in `AlphaCoarsening` / `AlphaWrapCoarsening`; an optional limit on that factor, `MaxAlphaCoarsening` / `WrapMaxAlphaCoarsening` (0 = none, #1014, after the cliff of mesh 40118 in [ALPHA_DEFAULTS_800.md](../perf/ALPHA_DEFAULTS_800.md)); the corpus "flat" case 10.4 -> 3.5 s per repair at 20k (211,614 -> 20,654 raw triangles). Default decided 2026-11-17 (owner): stays off, no further 800 run ([ALPHA_DEFAULTS_800.md](../perf/ALPHA_DEFAULTS_800.md): budget 300k, pipeline sum 0.78x, but the Hausdorff bound of 40118 0.0044 -> 0.207); turning it on in a test is a separate decision (it changes outcomes). Alpha relative to the largest component is dropped (slower on 3 tail
Open soups (#1113, 2026-11-18): the wrap covers both sides of every sheet of an open input, so two overlapping unwelded spheres with holes (1824 triangles) give 515,716 raw triangles at diagonal / 300 and 20 to 28 s in `MeshRobustRepair` (wrap 40 %, `wrap.simplify` 45 %, about 3 s of fixed costs: the failed solidify attempt 2.1 s, the exact resolve 0.5 s). The size estimate counted one side (259,164, half the raw wrap), so a budget of N gave about 2N on open input. Owner decision 2026-11-18: the estimate counts the area of open components twice (components of the exact-coordinate weld with a boundary chain whose bounding box diagonal is above 4 alpha, `AlphaWrapEstimate`; calibrated on a sphere with a growing hole: one-sided wrap up to 3 alpha, both sides from 5 alpha), so a budget means the same on open and closed input; with no budget nothing changes (hash tests of open and closed input). A default budget stays rejected (2026-11-17). Numbers: [benchmarks/OpenSoupWrapBenchmark](../../benchmarks/OpenSoupWrapBenchmark/README.md).
meshes). #692 (185k raw triangles from 144) is closed: #765 (2026-11-13) runs the tests on a coarser solidify and wrap of the
same defect classes (32 s -> 8.7 s); #703 (2026-11-12) takes a small input's alpha from its edge length (#636, #712).
#693 (fast winding number with far parts, 97.8 % of its time in the volume checks) is fixed in #744 (2026-11-13; the
point-cloud variant #745 in #809) (cause: two absolute thresholds in `DMeshAABBTree3.FastWindingNumber`, the area / normal epsilon and the padded box test, so tiny triangles in the unit frame make every query brute force; owner 2026-11-12: option A, both made scale-relative, 62 s -> 2-2.5 s, FWN bit-identical under 2^k scaling, values on tiny-triangle meshes move to the documented approximation); the
simplification sometimes not applied (175914, 51909 at diag / 245) was a defect check for the AW3 session: closed 2026-11-15, it was the uncertified reduction of #747, fixed by its retries (#763, #840, both merged 2026-11-13). The cases seen since were measured on bases without the retries (#774's 50 runs on 58644af: 78968, 111959, 67121). On master 17f53a47 all seven cases are simplified (wrappipe, certified): 78968, 111959, 67121, 175914 and 51909 at diag / 300, 175914 and 51909 at diag / 245. In the 800 run of #774 no mesh keeps the raw wrap, on base or head (final triangles / raw median 0.25, max 0.96). #747's first-pass guard is a no-go (next paragraph).

**#747 first-pass guard: no-go (2026-11-15).** Upper bound on master d0298ad, all 800 sample meshes (300/3000, slabs 8, KeepClearOf as in the pipeline; raw rows on runs/747-800, `747/`): the first reduction is certified on 798; only 51705 and 78968 reach the retry (the sampled stage certifies both). The 5 meshes of the issue (175914, 42179, 64891, 67121, 69259) now certify in the first pass, at pipelines of 4.4-12.4 s (one run each, alone on the machine; `747/issue5_master.jsonl`): the failure depends on the exact triangulation of the raw wrap, which #774 changed, and stays rare (5 of 800 before, 2 of 800 now). A perfect first-pass guard at no cost would save at most the retry (wrappipe alone on the machine, 3 runs each): 51705 pipeline 15.6-16.5 s, retry 4.7-5.3 s; 78968 pipeline 36.3-38.2 s, retry 11.5-12.2 s, and 78968 stays above 20 s without it (wrap 13.1-13.9 s + first reduction and certification 11.7-12.7 s: a #888 wrap-tail case). That is about 17 s over the whole sample (well under 1 % of its pipeline sum) and nothing on the median mesh. A guard in the first pass runs on all 800 meshes: the sampled guard there cost +24 % of the simplify median (#747, 2026-11-13). Even a guard that only tests collapses with a degenerate quadric pays a degeneracy test per collapse, and its nearest-point queries on the flagged ones. It also changes the output wherever it refuses a collapse. So it cannot meet the never-slower rule for a gain this small, and it brings no mesh under 20 s. The two mechanisms by the raw wrap: 51705 has 2 folded edges (> 175 degrees) in the raw wrap, like 42179 (mechanism 1, fold); 78968 has none, like 64891 (mechanism 2). They were not diagnosed further, since no guard follows from them. The bound holds for the default 300/3000 only (other alphas were not swept). Reopen if a later wrap change raises the retry rate well above 2 of 800 (the 800 run's `simplify.retry` phase shows it).
**Triangle target of the wrap (opt-in, owner request 2026-11-17).** `MeshRobustRepair.WrapTargetTriangles` / `WrapTargetFactor` (a factor of the
input's triangle count) / `WrapTargetMaxDistance`; results `AlphaWrapTarget`, `AlphaWrapTargetReached`, `AlphaWrapTargetLimit`; g3cli `repair`
`--wrap-target-triangles`, `--wrap-target-factor`, `--wrap-target-max-distance`. Off by default and bit for bit master then
(`AlphaWrapTargetTests.Default_Off_BitIdenticalToMaster`). Design (step 1 measured on procedural shapes at alpha = diag / 40, offset = diag / 400, one
wrap each; input / simplified wrap of the pipeline ("L0", `SimplifyWithin` at half an offset) / raw wrap):

| shape | input | raw wrap | L0 | per-collapse deviation (b), target = input, D = 0.5 off | (b), D = 2 off, target half the input (or the floor) | (a) raw budget 2x input |
|---|---:|---:|---:|---:|---:|---|
| sphere | 1452 | 2268 | 2054 | **1452** (reached) | 726 (half the input) | 1390, alpha x1.32, Hausdorff to the input 1.3 -> 1.6 off |
| box | 12 | 3584 | 968 | 640 | 234 | 24, alpha x17, Hausdorff 18.5 off, volume 1.5x |
| thin plate | 12 | 2514 | 692 | 528 | 360 | 36, alpha x13, Hausdorff 16 off, volume 4.7x |
| flat sphere (zero volume) | 1452 | 4304 | 944 | 1452 (L0 already below) | | 764, volume 1.14x |
| open sheet | 786 | 7208 | 4008 | 2042 | 1028 | 2670, volume 1.5x |
| sphere shell with a hole around a ball ("neck") | 2856 | 10340 | 6486 | 3396 | 1468 | 5760, Hausdorff 5.7 off, volume 1.02x |

(b) = a serial `Reducer` from the simplified wrap with `MaxDeviation` (a certified bound on every collapse, `TriangleDeviationBounds`,
[BOUNDED_SIMPLIFICATION.md](../design/BOUNDED_SIMPLIFICATION.md)) measured from the raw wrap, plus the exact checks of the simplification
(`KeepClearOf`, no self-intersection); the certified distance to the wrap was 0.4-0.5 off at D = 0.5. Findings: (1) the simplification stops at its
quadric error, not at what the certificate allows: at the same half offset (b) removes 1.3-2x more triangles (box 968 -> 640, open sheet 4008 -> 2042, neck 6486 ->
3396); (2) a larger certified distance (c) goes further (box 234, sheet 1028), and costs distance to the input of at most that many offsets; (3) the raw
budget (a) cannot reach a target of the input's size on a low-poly input: it coarsens alpha 13-17x, closes cavities and fills volume (the 800 run's cliff of mesh
40118 in [ALPHA_DEFAULTS_800.md](../perf/ALPHA_DEFAULTS_800.md)), so it is not part of the target. The target is the certified reduction (b), with (c) as the
caller's bound: `WrapTargetMaxDistance` (offsets, default 0.5 = the certificate the simplification has anyway, at least 0.5). So no guarantee is weakened by default and no
default changes; a larger distance is the caller's choice and is reported through the option. The raw budget stays a separate opt-in
(`WrapMaxEstimatedTriangles`) and can be combined with the target. The target is an upper bound: a wrap simplified below it is not refined. A floor is
inherent: a wrap that has two layers around a zero-volume surface (flat sphere: 1690 triangles at D = 2 off, 1844 at 0.5, input 1452 at alpha diag / 300:
5360 / 5890 for 210,696 raw) cannot reach the input's count; `AlphaWrapTargetLimit` says "no collapse left within the certified distance" and the count reached is
reported. Other limits: the wrap is not simplified (`SimplifyAlphaWrap` off or not certified), the reduction not certified as a whole (the simplified wrap is kept), and a
quality pass that splits caps above the target.
Cost (honest): the reduction is one serial `Reducer` with a certified deviation per collapse against the raw wrap, so its time grows with the raw size, not
with the count removed (benchmarks/MeshRepairBenchmark README, "Alpha wrap triangle target": 4.8 -> 6.4-7.4 s at 24k raw, 10.4 -> 21.7-39.6 s at 211k raw).
A parallel version (PartitionedReduction has no count target; a bisection on the error budget would need several runs) is the follow-up if the time matters.
Guarantees checked on every shape of `AlphaWrapTargetTests`: closed, manifold, no self-intersection (`NotCleanReason`), no contact with the input (exact
crossing test), every input vertex inside, certified within the distance of the unreduced wrap (one-sided Hausdorff).
**Lever (B) built (2026-11-15).** #774 (round-based carving, merged 2026-11-15) and #898 (trial passes in parallel, bit for bit with #774, merged 2026-11-15); 4 cores, tail 20: pipeline sum / max 760 s / 87.9 s -> 515 s / 68.7 s (1.47x). The 800 run of #774 (its merge gate, run after the merge: base 9790954 vs master 623c901, `aw3/rounds800/README.md` on runs/aw3-rounds-800, 2a81137): 800/800 closed, 0 triangles < 0.5° or > 170° on both; final p01 median 11.34° -> 11.33°, worst 10.63° -> 10.61°; final min angle median 9.49° -> 9.68°, paired per-mesh median difference 0.000°, meshes below 5° 72 -> 61; the worst single mesh 1.29° -> 1.01° (1681122, the raw wrap's own minimum, 3.63° on base). Owner decision 2026-11-15: passed on the distribution, no revert; 1681122 is #919.

**#919 closed (2026-11-15): valid output, not a regression.** On master d0298ad (α = diag / 300, offset = diag / 3000) `RoundWindow = 0` gives the base result again (97330 triangles, min 3.145°), the rounds 97362 triangles and 1.009°. In both runs every result triangle with a circumradius of at most α keeps the angle bound of the class doc, asin(Offset / 2α) = 2.87° (minimum 3.63° serial, 3.09° rounds). Both worst triangles lie outside that class: 3.145° at a circumradius of 1.07 α (serial), 1.009° at 2.96 α (rounds, a near-collinear sliver with a short edge of about one offset, a facet that `make_manifold` exposed when it flipped an outside cell inside). The rounds change the carving order and so the triangulation, which leaves more spots to the final step (pocket cells 0 -> 38, manifold flips 23 -> 31, `pinch_skipped` 234 -> 485); no gate is lost (`Rounds_EachKeptGateAsInTheSerialOrder`). The procedural instance of this mechanism is soup 42 at α = diag / 20 (`AlphaWrapRoundsTests.Rounds_DefaultPath_Soup42_QualityPinned`), and the bound on the carving's triangles is checked by `AlphaWrapTests.AssertSeparationBound`. Every fix (a quality-aware choice of the manifold flips, a quality pass on the facets of flipped cells, a relaxed pinch separation) changes the output on most meshes, so it is a design item with its own 800-run gate: built as the opt-in `PullPinchPoints` (#1045), item 3 of "Open for the future".
**Adaptive alpha spike (owner 2026-11-15; done, no-go, result below).** Upper-bound study (measurement only,
`aw3/adaptive/README.md` on runs/adaptive-alpha-study, 50 meshes, oracle per-triangle alpha levels 2^L diag / 300, L = 0..3):
graded (Lipschitz 0.5) at 1 offset tolerance the wrap gets 3.9x smaller on the normal stratum (median), 2.9x on the tail;
estimated wrap time 3.5x on the normal sum, 2.0x on the tail sum, 1.1x on the tail max (40118: 86 % of its area needs the
full resolution). A distance-only predictor (coarse where the coarse wrap stays near the input) is wrong on 28 % of the
tail's area (median), up to 616 offsets: coarse wraps close cavities the fine wrap enters. So it is a throughput lever for
typical meshes, not a worst-case lever (that stays the size budget and more cores). Spike after 3.0 is complete (about
1-2 days, measurement only): read Dai, Wang, Yan (CAGD 2024, adaptive alpha wrapping; not accessible so far), test a
cavity-aware level predictor with the probe, estimate the saving on the 800-run sum. Proposed go criterion for the owner:
predictor false area below about 1 % on the tail too, and at least about 2x on the corpus sum; then a roadmap phase with a
grading-aware refinement and a weakened angle bound (with proof), otherwise it stays a study.
**Spike result (2026-11-15): no-go, stays a study.** Measurement only (`aw3/adaptive-spike/README.md` on
runs/adaptive-alpha-spike: tables, raw jsonl, probe sources and the probe patch). Dai, Wang, Yan (CAGD 2024,
doi:10.1016/j.cagd.2024.102321) not accessible, from snippets only: its goal is fidelity, not size. Predictors from the input
alone against the study's oracle levels (graded, tau = 1 offset):

| predictor | false area, normal 30 / tail 20 (max) | size gain, normal / tail sum | cost (W0 time) |
|---|---|---:|---:|
| oracle levels (perfect, free) | 0 / 0 | 3.69x / 2.29x | - |
| cavity reach (shrinking ball, exterior sides) | 0 / 41.2 % (224108; 6 of 20 meshes above 0) | 2.36x / 1.72x | 1.2-2.4 |
| + thin parts / curvature (interior ball, or planarity at scale alpha_L) | 0 / 0-6.0 % | 1.0-1.2x | +0.1-0.5 |

The tail needs cavity reach, gap sag and thin parts / convex curvature at once; the cheap tests miss one (unsafe) or keep no
gain. Corpus sum (800 run wrap time, tail 20 = 14.1 %, time about linear in size): perfect levels give 3.39x if free, 2.53x at a
cost of 0.1 W0, 1.84x at 0.25 W0; the measured predictor gives 0.53x (slower). An adaptive wrap with a probe patch (a local
alpha of at least alpha0 in the gate test) kept the guarantees on 10 meshes (Success, clean, vertices at the offset,
separation at least 1.0 offset) but lost fidelity where the predictor is wrong (111959: half of W0's area more than 1 offset
away) and was slower than W0 with its predictor on 6 of 10. Go criterion (false area under 1 % on the tail, 2x on the corpus
sum) missed on both counts. Reopen only with a predictor that is a by-product of the wrap (eg coarse-to-fine refinement where
the next finer level differs), a new design.
**Performance study and watcher (owner 2026-11-12).** A measurement study (as for the Exact Boolean extreme runtimes)
on the 800-run tail, issues #692 / #693, the robust-repair wrap cases (#636, #712, the slow rows of
benchmarks/MeshRepairBenchmark) and a normal stratum of about 30 meshes near the median: per-phase upper bounds, a
diagnosis per tail mesh and levers ranked by benefit; measurement only, probe patches never pushed, every table with its
commit set; the levers are then built one PR each by the AW3 work. Both studies report the shared profile categories
(exact predicates and constructions, AABB / BVH queries, allocation and GC, rounding, rest), merged into
[hotspots.md](hotspots.md). A nightly watcher (tools and workflow only) measures the known extreme cases of both studies
isolated per master commit and reports outliers (regression against the rolling median, or above 20 s); built in #726
(2026-11-13). First report #888 (e741c130, no baseline yet): 28 outliers of 35 cases; alpha wrap pipelines above 20 s
on 18 Thingi10K cases, from 21.9 s (39368) to 77.7 s (40118). Predicate kernels
(InCircle limb kernel, filter tuning) only if the profile shows they matter.
**Sharp-feature study (owner 2026-11-12, the 2026-11-09 wish for a study on the strongest model).** Why variant B
(DC on the winding number) fails (offset, angles, self-intersection, time: inherent or fixable), and hybrids that keep
the wrap's guarantees with DC-like creases: an offset level set with DC crease vertices, DC only in crease regions,
crease-locked flips / angle repair (Kobbelt et al. 2001), a locally smaller alpha (option 4), and a crease-constrained
Remesher pass on the wrap. Each with an upper bound or probe on the lever-6 corpus (option-1 metrics, angles, validity,
time) and a guarantee argument; measurement and prototypes only, the chosen levers are built afterwards; unblocks tet
meshing stage 1 ([research.md](research.md) item 4). The Reducer / Remesher 2.x speed profile (first step: per-operation
profile of the plain Remesher, in the shared profile categories) follows on Sonnet after the AW3 levers are chosen.

**Alpha Wrap 3.0, sharp-feature probe (lever 6, measured 2026-11-09, benchmarks/SharpFeatureProbe, no library change).** 20 T1 meshes + 6 procedural CAD solids, medians vs A (current pipeline):
(B) dual contouring on the winding number at A's triangle count: edge Chamfer 0.22x (19/20 better), edge F 0.1 % 0.61 -> 0.98, crease normal error 14.9 -> 2.8 deg, but min angle 0.09 deg and 17765 triangles > 170 deg over the 20, no offset (it lies on the input), 1 of 20 self-intersecting, 3x time (13.9 s + size search);
(C) vertex post-pass toward the QEF points, all exact checks kept (C1 offset miter, C2 input crease, C3 = C1 before the simplification): Chamfer 0.87x / 0.68x / 0.86x, edge F 0.1 % 0.75-0.76, crease normal 0.58x, 20/20 clean, angle floors and offset band unchanged, +15-35 % time: recovers 17-42 % of B's Chamfer gain, about 40 % of its edge F; (D1) alpha / 2 as the bound of a locally smaller alpha (option 4): Chamfer 0.75x at 1.7x triangles and 2.5x time (9 meshes); the QEF-guided Steiner idea (D2) was not built (needs library changes; C3 is its cheap proxy). Side finding: the simplified wrap grazes the input on 20/20 meshes (the raw wrap never does).
How others solve it: Ju et al. 2002 (DC), Schaefer et al. 2007 (manifold DC), Kobbelt et al. 2001 (feature-sensitive extraction: feature vertex + edge flips), recent mitered offset meshing (arXiv 2412.15564, Feature-Preserving Offset Mesh Generation from Topology-Adapted Octrees, CGF 2023) which keep sharp features by DC / point-to-plane offsets, not by an alpha wrap; the alpha wrap paper itself names sharp features as a limit. Recommendation in the PR / report.

**Wrap contact bugfix (2026-11-09, coordinator decision: the wrap's promise is "input inside").** Audit with exact triangle-triangle tests (benchmarks/SharpFeatureProbe variant G, PR #498), 20 T1 meshes + 6 procedural solids: the raw wrap never touches the input (0 of 2.67M triangles); the simplified wrap (certified within 0.5 offset of the wrap, not of the input) had 247 of 692,674 triangles (all 20 meshes) and 29 of 68.8k (6/6) crossing a convex crease of the input (deepest sample 0.068 offset inside it, 71 triangles with a point inside the solid), the quality pass (off by default) 30 more on 6 of 18 meshes. Fix: `Reducer.KeepClearOf` (an exact test of the new triangles against the input's tree, shared by the PartitionedReduction slabs) and the same check in `AlphaWrapQualityPass.accept`; `SimplifyAlphaWrap` and the quality pass pass the wrap's input. After: 0 crossings everywhere, triangles -0.01 %, vertices unchanged (minimum 0.352 offset, 1 vertex of 346k below 0.5), pipeline time +3.8 % summed over the 20 T1 meshes (paired median +0.8 %). Test: `AlphaWrapNoContactTests`. Follow-up bugfix (2026-11-12, found by the review of #736): `Reducer.TrianglesTouch` skipped degenerate (collinear or point) input triangles, so `KeepClearOf` let a collapse cut a needle of the input; they are now tested as segments and points (`ExactTriangleIntersection`; #746, merged 2026-11-13). Test: `ReducerTrianglesTouchTests`. Follow-up bugfix (2026-11-12, issue #743): `KeepClearOf` tested the end state of a collapse only, so a collapse could jump over a small input part that its new triangles do not touch; the Reducer and `AlphaWrapQualityPass.accept` now also test the region the operation sweeps (`Reducer.TetrahedraMeet`: the tetrahedra (old triangle, new vertex), exact faces plus strict containment of the input corners and centroids; per collapse only the side faces; #760, merged 2026-11-13). Tail 24 + normal 30: 49 / 54 results identical (the 5 others differ by up to 38 triangles, the input enclosed in both), pipeline time +1.9 % median, +3.2 % summed. Tests: `ReducerSweptClearTests`, `AlphaWrapNoContactTests.QualityPass_RejectsAnOperationThatJumpsOverTheInput`. Follow-up bugfix (2026-11-12, issue #747): on 5 of the 800 sample wraps the simplification was not certified (the quadric error does not bound the distance of the triangles; 1.2 to 10.7 times the half offset) and the raw wrap was kept; `SimplifyWithin` now retries with `Reducer.MaxDeviation` (0.8 of the distance, one reference tree for all slabs), which certifies all 5 (2.3 to 2.8 times fewer triangles) at 4 to 41 s more (#763, merged 2026-11-13). Follow-up (#840, merged 2026-11-13): the retry first runs with `Reducer.SampleDeviation` (the new triangles' centroids and edge midpoints within 0.5 of the distance of the wrap: a sampled filter, not a certificate; the certification still decides), the MaxDeviation retry only if that is not certified either; it certified all 5 (pipeline 84.8 -> 29.3 s, 49.2 -> 19.4 s, 14.2 -> 8.8 s, 26.1 -> 8.1 s, 30.3 -> 14.4 s), 30 / 30 certified sample meshes unchanged. #747's first-pass guard: no-go after its upper bound (2026-11-15, see "#747 first-pass guard: no-go"; on master 175914 and 42179 certify in the first pass, 12.4 s and 9.8 s).

**Reducer two-sided deviation bound (coordinator 2026-11-13, #785 study, #791 build):** `Reducer.MaxDeviationTwoSided`
(opt-in, default off) keeps the input within `MaxDeviation` of the result as well, by per-input-triangle dependency sets
([BOUNDED_SIMPLIFICATION.md](../design/BOUNDED_SIMPLIFICATION.md)). `ReducerBenchmark twosided`, 18 cases: 1.41x the
one-sided time at the median (max 1.65x); the one-sided reduction violates the reverse direction in 12 of 18 (up to
0.28 eps), the two-sided one in none. `FastCollapsePass` keeps it too since #818 (issue #792).

**Reducer scale-safe quadrics (owner 2026-11-11: documented, on demand only):** after #614 (flip test scales the edges
outside [1e-70, 1e70]) the `Reducer` reduces a sphere from 1e-300 to 1e307. A residual limit remains (FINDINGS item 6,
#618): a mesh with nonzero coordinates or coordinate differences about 1e-280 of its extent or smaller is not reduced
bit-identically to its 2^k copy (squares and products of such components underflow in one copy and stay subnormal in the
other; 5 of 17 fuzz artifacts, one with a serial-Reducer difference of 25 vs 5 triangles). The result stays valid and
closed; only the 2^k invariance fails, and only for inputs that real data does not produce. Possible fix: per-triangle
scaling in `Reducer.tri_info` / `plane_quadric`, as in #614 (bit-identical inside the window, time measured; about 1-2
days). Do it only if a real input shows the case or if scale-free results become a documented guarantee.

**Reducer / Remesher 2.x, speed (idea, owner asked 2026-11-09; T4 closed 2026-11-09, see below):** measured so far: with
PreventSelfIntersections the Reducer pays the per-collapse self-intersection query (PartitionedReducer #470: 2-3x on
60-100k triangles, nothing below 20k); the Remesher spends 70-73 % in serial edge operations with the move check, the
rest in smoothing / projection (12.6x plain at the median). Levers by expected gain: (1) a local check against an
incrementally updated tree instead of rebuilds (both, core-count independent); (2) the orientation prefilter of #419
(Devillers-Guigue) in front of the triangle-triangle test; (3) the Remesher projection through NearestPointBatch (#448,
3.7-7.2x, bit-identical; the caller switch after Lévy phase 2); (4) slabs for the Remesher's edge operations (<= 2.1x on
4 cores, large meshes only, a big build). First step: a per-operation profile of the plain Remesher (T4). Synergy with
Alpha Wrap 3.0 (an incremental tree helps all three).
**Status 2026-11-09 (T4, [REDUCER_REMESHER_20.md](../design/REDUCER_REMESHER_20.md) section 12):** profiled; the flip test of the plain Remesher was the hotspot (40 % of the run, 256 bytes
allocated per edge, because the closed-mesh hint was never set): fixed in PR 1, plain Remesher 1.49x (x1) / 1.29x (x2), bit-identical, `si` +3-5 %. Levers (1)-(3) measured and not built: the grid for the edge checks was incremental
already, the move check rebuilds because every vertex moves, #419's filter is in place, and `NearestPointBatch` is slower than the parallel loop on coherent vertex order. (4), slabs, not started: the plain profile has no serial share above 25 % left.
**T4 closed 2026-11-09:** the remaining levers were measured and none pays (section 12.4: warm-started projection
1-5 % overall, pair-test order, flip pre-test, guard arrays, `NearestPointBatch`, tree refit <= 2.5 % of `si`); only
PR 1 (#484) is built. The `RejectInvertingPasses` snapshot: closed 2026-11-17, no single equivalent replacement saves
10 % (the copy is at most 8.6 % of the run, about 10 % with its garbage collection; [INVERSION_GUARD_SNAPSHOT.md](../design/INVERSION_GUARD_SNAPSHOT.md)). Crease-sliver probe (#492, docs and harness
only): 87 % of the slivers have two or more pinned vertices at the span ends and junctions of noisy crease networks;
unpinning free ends gives p01 2.54° -> 3.41° (slivers -3 %, fidelity equal); dropping crease fragments shorter than
4-16 edges removes 58 % of the slivers but drops F 0.67 -> 0.5 and doubles the outward Hausdorff (outside the T6 gate).
**Parked (owner 2026-11-09):** feature-curve operators (Wang-style) and merging noisy crease fragments, a research
item; not built until a variant is shown to keep the T6 fidelity gate.

**Owner decision 2026-11-08: quality and speed.** On the 800-mesh Thingi10K sample of MeshRepairBenchmark
(`BENCH_REPAIR=wrap`, 300/3000), the full pipeline (raw `MeshAlphaWrap`, `SimplifyAlphaWrap`, `AlphaWrapQualityPass`):
- guarantees (closed, manifold, free of self-intersections, offset band) and fidelity (F-score, Hausdorff, band) not
  worse than master;
- 0 triangles < 0.5° and 0 > 170° per mesh in the final output; the pinch caps (102793, 118678, 1505037) gone;
  **p01 (owner 2026-11-08):** the raw wrap reaches CGAL's p01 (the ~2° gap of #317; behaviour numbers only, CGAL code
  is never read); the final simplified output has p01 >= 10° as the median over the 800 sample (floor confirmed
  after the full-800 data); the CGAL comparison for the raw target runs on the 100 meshes of the T1 list only
  (median comparison), as a fixed reference that later runs do not repeat (owner 2026-11-08). Q1 (A+B+C, quality
  pass off, 800): final p01 median 11.53° (min 10.79°, master 7.62°), 0 triangles < 0.5° or > 170°, raw p01 median
  20.11°, F-score / IoU medians not worse, triangles +16.5 %; hd_back mixed per mesh (79-81 worse > 5 %, 124-126 better, medians equal), caused by B's Φ gating (paper
  Definition 2; CGAL shows equal or larger input→result distances on the probed meshes), accepted as paper behaviour
  (owner 2026-11-08; the circumradius gates would cost the raw p01 gain); T2 (100 T1 meshes, warm): 4a (#417)
  identical, wrap.manifold 32 → 7 s; 4b (local pinch trials) 94/100 identical, 6 marginal changes, pinch 159 → 68 s;
  speed budget passed by 24 → 27 → 35 of 100 (median 1.14 → 1.06× budget). Owner 2026-11-08: 4b becomes a PR,
  default on; parallel reducer option (A) is built as a deterministic prototype behind a switch, PR decision from
  its T1 measurement; (A) result on T1 100 (4 cores): budget met 46 → 72 of 100, time/budget median 1.02 → 0.84
  (p90 1.44 → 1.27), same guarantees and floors, deterministic across thread counts (fixed 8 slabs), not
  bit-identical to the serial reducer; owner 2026-11-08: PR, default on; target (a) met (CGAL 5.6 black box, same 100 T1 meshes: raw p01 median 18.41° vs ours
  19.45°, ours >= CGAL on 73/100, worst mesh 10.12° vs 15.49°, triangles > 170° 5 vs 0); sharp features (owner 2026-11-08): option 1, the Reducer's feature
  quadrics (FeatureAngle sweep 30/45/60° on 20 T1 meshes, full fidelity): no gain (sharp-edge Chamfer and edge F
  within 0.2 %, +2-4 % triangles, band slightly worse; raw rows on runs/alpha-wrap-features), closed; option 3, crease-aware Steiner points: upper bound on 100 meshes says no (convex creases
  already 0.56δ from the input edges; concave creases 4.7δ, set by the empty α-ball, about 0.45δ better than the
  α limit (α+δ)/sin(θ/2) − α; only a locally smaller α, option 4, could change that), not built; #405 (A, the
  simplification guard), #413 (quality pass off by default) and #422 (bit-identical Reducer speedups, T3:
  reduce 0.906, pipeline 0.975 per mesh) merged 2026-11-08; concave corner recovery is research, not in 2.0;
- speed (owner 2026-11-08, revised after WP1): per mesh, wall time <= max(5 s, 50 µs × raw-wrap triangles), i.e. 5 s
  up to 100k raw triangles and 2x today's per-triangle speed above that; measured in a warm process (after a warm-up
  run; cold times, about 2-2.5 s JIT more, are reported but not gated), alone on the 4-core cloud machine.
A stop rule reports the cases the known levers cannot reach; the owner decides on exceptions. Work packages: (1) baseline,
phase profile, upper bounds; (2) quality (pinch caps, slivers, caps; bug-or-inherent against the paper first); (3) speed;
(4) control run. Session session_01AaGT5CSm6ZjSih3jZRg7HJ (started 2026-11-08), #404 (`BENCH_REPAIR=wrappipe`, merged 2026-11-08). Long benchmark runs go to a runner session on Haiku
(session_01AaGT5AcURraKzWZfZRtW6r, owner 2026-11-08: runs only, no code; raw results on the data branch
`runs/alpha-wrap-2`, never merged).

**WP1 interim (2026-11-08, 55 meshes, serial):** pipeline median 10.8 s, p90 19.4, max 34.4; > 5 s on 53 of 55 (the
target needs about 2.2x at the median, 6-7x at the tail). Shares: simplify 39 % (Reducer 29 %), quality pass 27 %, raw
wrap 34 % (carve loop 23 %). Quality: the raw wrap is good (p01 median 17.3°); the bad angles come from the
simplification (976 triangles > 170° on 52 of 55; p01 median 7.8°), whose Reducer guard `MinCollapseTriangleQuality`
0.05 allows caps up to about 175°. Upper bound on 12 meshes: guard 0.3 gives 0 triangles > 170°, p01 median 10.8°,
+4 % triangles, 0.92x time, guarantees and band unchanged (F-score pending).

**WP1 report (2026-11-08):** raw wrap alone median 3.7 s, > 5 s on 13 of 55 (about 100 µs per raw triangle, up to
330k); known levers bring the warm median to about 7 s, the tail needs 3-7x, hence the size-dependent budget. Guard sweep
on 30 meshes: 0.3 gives 0 triangles > 170°, p01 median 10.7°, +16 % triangles, F-score within 0.1 %, 30/30 guarantees.
Raw wrap vs CGAL (12 meshes, behaviour only): p01 17.8 vs 19.6; prototypes: the paper's Phi(f) traversal (Def. 2)
18.3, Phi plus a Chew / Boissonnat-Oudot quality refinement 20.9 (+4 % triangles, +12 % time). Pinch caps: inherent to
our manifold extension (large outside cells), not a bug; lever: a two-sided manifold step. Plan, one PR each: A guard
0.3 + needle handling; B Phi + refinement; C two-sided manifold step (prototype, stop rule); WP3 constant factors.

**Serial Reducer profile (2026-11-08, owner request before any parallel reducer).** `SimplifyWithin` on 5 raw wraps
(26k-327k triangles: Thingi10K 789071, 102793, 100331, 497978, 65584; the `wrappipe` mode of MeshRepairBenchmark from
#404 on the unmerged bench branch with A, B and C, plus temporary timers that were not committed; warm, alone): 56-70 µs per collapse; the reduction is about 33 % of the
pipeline. Two methods: timers per section with counters, and ablations (one component off; the self-intersection check
refused no collapse on these wraps, so every ablation gave the same mesh, hashes checked). Shares of the reduction:

| part | share | notes |
|---|---|---|
| self-intersection check, total | 56-63 % | grid traversal + grid update + new triangles 33-40 %, candidates 22-28 % (exact tri-tri tests 9-17 %), pairs of new triangles 2-9 %; ~45 candidates and ~75 exact tests per collapse, 0 hits |
| bowtie check | 4-9 % | the raw wraps have no bowties |
| core: fold/quality guards, quadrics, queue, edit, setup | 35-38 % | ~27 µs per collapse; fold/quality 10-14 %, queue 6-8 % (stale pops 2 %) |
| GC pauses | ~7 % | 1.2 GB allocated on the 327k wrap |

79 % of the evaluated edges are refused by the fold/quality guard, which already runs before the self-intersection
check. 55-60 % of the evaluations are re-evaluations after a neighbour's collapse; 89 % of those are refused again
for the same reason (6-13 %; skipping them is not bit-identical). No published per-collapse figure of meshoptimizer
or another QEM code could be verified (GitHub returned 504), so none is quoted.

| lever | upper bound | status |
|---|---|---|
| 1 grid: cells hold (id, box), reference-cell rule instead of stamps, no key arrays | ~30-35 % | built bit-identical, **slower** (1.02-1.15x): not used. The cost is the cell lookups; base cells of 3 instead of 1.5 mean edge lengths take that lever (bit-identical) |
| 2 bowtie states per vertex | 4-9 % | built (#422) |
| 3 self-intersection check without allocations per collapse | ~5 % | built (#422) |
| 4 cheaper pre-reject before the exact tri-tri test | 9-17 %, realistic ≤ 5-8 % | not built (owner 2026-11-08: ≤ 2 % of the pipeline for a new error bound and an exact-code review) |
| 5 lazy / version-stamped queue | 2 % (the queue updates in place) | not built |
| 6 quadrics as struct of arrays | 3-5 % | not built |
| 7 early-out of the self-intersection query | 0 % (no hits) | n/a |
| 8 repeated certification | n/a: no per-collapse certification in this path; the final certify (5-10 % of the simplification) runs once | n/a |

Levers 2 + 3 + cells of 3 edge lengths (same setup, old and new binary alternating, median of 4 runs each; the
output hashes compared): the reduction 0.87-0.91x on the 4 larger wraps (102793 0.87, 100331 0.91,
497978 0.88, 65584 0.89), allocations -30 %, the same meshes bit for bit. Cells of 4.5 and 6 edge lengths are not
better; 0.75 is 1.09-1.22x.

#### Other open items

- **`external/cgal_wrap.cpp`** (behaviour comparison with CGAL's alpha wrap; links CGAL, GPL; never distributed
  compiled): stays while we compare against CGAL; remove it in its own PR once no comparison needs it (owner
  2026-11-08).

- **Raw alpha wrap** (done in Alpha Wrap 2.0: the final 800 run has no triangle < 0.5° or > 170°, and the raw p01 is
  >= CGAL's on the T1 100): the remaining pinch caps (102793, 118678, 1505037) and the p01 angle gap to CGAL's
  alpha wrap (about 2°); the ideas are recorded under [item 2](#wrap-resolution-raw-wrap-and-volume-checks-slot-order-item-2).
- **Quality pass after `SimplifyAlphaWrap`:** the Phase 2 checkbox is still open, but stage 7b merged the quality
  pass in #292 (2026-11-02), ON by default in the wrap fallback; the goal (the min angle after the simplification) is met by Alpha Wrap 2.0
  (the #405 guard among its changes; final 800 run: p01 median 11.34°, before 2.0 7.62°), so the item is done; #413
  (2026-11-08) turned it off by default (`MeshRobustRepair.AlphaWrapQualityPass = false`).
- **Reducer / Remesher 2.0: done 2026-11-09** (baseline, T5, T2, T1, T3, T6; results, measured limits and open items T4 / feature-curve operators in
  [design/REDUCER_REMESHER_20.md](../design/REDUCER_REMESHER_20.md) sections 6 to 11; no default changed). The milestone idea as first written (owner 2026-11-08, upper bounds first):
  (1) bring the parallel slab reduction of (A) (#432; deterministic, independent of the core count) and the #405
  quality guard (compare with the worst triangle around the edge) to the general `Reducer` as options, since today
  both act only inside `SimplifyWithin`; (2) check the slab partition for the Remesher, above all with
  `PreventSelfIntersections` (6-10x cost today); (3) make `PreventSelfIntersections` cheaper with the batch queries
  and the mesh memory-layout results of the spatial-structure profile; (4) re-evaluate the defaults
  (`MinTriangleQuality` 0, `PreventSelfIntersections` off; the flip guard is moot: the owner kept the Remesher defaults upstream's, November 2026); (5) settle the
  "status unclear" items below (the Remesher session, shared BVH queries per collapse; settled 2026-11-12: #298, #275). The Alpha Wrap session writes a
  hand-over note on (A) for this before it is archived; the #422 speedups already apply to every Reducer user.
- **Remeshers, opt-in safe preset (owner 2026-11-17):** `Remesher.ApplySafePreset()` / `g3cli remesh --safe` = `MinTriangleQuality` 0.2
  + `PreventSelfIntersections`, the only measured combination with no new pairs and few flat triangles (`si` alone: no new pairs, 42x, 7x the flat triangles; about 19x the default on Thingi10K, 1108 pairs left, all
  from 5 inputs that had them; [measurement](../perf/REMESHER_PHASE2_MEASURED.md)); defaults unchanged.
- **Remeshers, open Phase 2 items:** degenerate triangles (`MinTriangleQuality` is opt-in, library default 0);
  self-intersections (`PreventSelfIntersections` is opt-in, about 6-10x the time; what is left is the number of
  candidate pairs); walls folding through each other far above the wall thickness (135363 with the sizing: 1.1M
  triangles, 22613 pairs; with the check as well more than 90 minutes). Done: the new self-intersections that
  `MinTriangleQuality` created at the bottom rim of cones and tapers (#621, fixed by #640; 1.16-1.22x on Thingi10K,
  accepted by the owner; [REDUCER_REMESHER_20.md](../design/REDUCER_REMESHER_20.md) section 13). Leads in
  [hotspots.md](hotspots.md#open-tasks-and-where-their-answer-may-already-be).
  Closed as not planned (#790, decision 2026-11-13): adjacent folds under `MinTriangleQuality`. The flip tests compare a
  changed triangle only with its own old normal, so collapses fold neighbours and the projection pushes them through (a
  clean torus: 6 pairs). Lever measured, not merged: a dihedral fold check on collapses (reject a new fold between edge
  neighbours) gives the torus 0 pairs and cuts Thingi10K pairs by 12 % (2079 -> 1836, RemeshQualityBenchmark, q 0.2)
  at 1.28x the time with the option (about 11 % the check, the rest a changed path), but breaks 4 fixtures of the
  inversion-guard tests (their tubes no longer invert) and 3 rim tests. Code on `wip/remesher-fold-check-790` (no PR).
  Reopen only with a caller that needs it; `PreventSelfIntersections` is the guarantee (documented on the option).
  **Measured 2026-11-17** (owner approved; no default changed): [perf/REMESHER_PHASE2_MEASURED.md](../perf/REMESHER_PHASE2_MEASURED.md): `q` 0.2 + `PreventSelfIntersections` is 19x the default on Thingi10K and the only combination with no new pairs; a CCD sweep per move pass costs 4x the guarded run; 4 % of guarded move passes contain a mid-step contact the end check cannot see; recommendation in the doc.
- **Reducer / Remesher upper bounds** (2026-11-02): B (the union-box query in the Remesher, 4-6 %) not built; D (the
  permission-grid accept filter) not built (owner 2026-11-02). Shared BVH queries per collapse were "being tried in
  the envelope session" (done: #275, merged 2026-11-01, shares the MaxDeviation check's tree queries within a
  collapse, 1.03-1.12x, bit-identical).
- **Remesher session** on the cost of `PreventSelfIntersections` (started 2026-11-02) (done: #298, merged 2026-11-02, profile and
  upper bounds; the coplanar 2D shortcut and the clearance filter were measured and closed).
- **Envelope** (Phase 5 #2): stopped (owner decision 2026-11-01); the code is an internal tool. Open in Phase 5: the
  paper's algorithm ([research.md](research.md#phase-5-candidates-from-recent-research)).
- **Issue-tracker follow-ups** ([platform.md](platform.md#quality-bar-when-its-done)): P2 (Disk iteration, parked as
  research), S2 and S3 open, pinned and documented. Closed: the P1 collapse (a limitation, [ISSUE_CASE_FINDINGS.md](../ISSUE_CASE_FINDINGS.md); the real fix is research); the regressions a remesher flip-guard default
  would cause (the Remesher defaults stay upstream's, owner November 2026).
- **Inside / outside for open inputs** (Phase 5 #5): stopped (#331); the wrap fallback stays the answer.
- The slow `exact.resolve` on small inputs (67709, 42327) went to the boolean-performance session
  ([exact-boolean.md](exact-boolean.md#other-open-items)).

### Done / history

#### Alpha wrap: opt-in snap back onto the input (#1478, 2026-11-30)

`MeshAlphaWrap.SnapToInput` (default off, bit-identical off): the safe snap of the accuracy spikes ([ALPHA_WRAP_ACCURACY_2026-11.md](../research/ALPHA_WRAP_ACCURACY_2026-11.md),
option A1) with a certified two-sided Hausdorff report (`SnapReport`). Owner decisions: go (2026-11-26); without angle floors (2026-11-30): the feature pass's floors moved a median of
86 % of the vertices onto the input on 66 procedural configurations (go criterion 95 %), without them 98 %; the triangle quality is measured and reported instead (slivers at sharp
convex edges: below 5 degrees 0.5 % -> 4.2 %, above 170 degrees 0.2 % -> 2.9 %, medians). The Hausdorff report's subdivisions are capped at min(64 T, 2^19) for T triangles (a ceiling: time bounded, the bound loosens on large wraps):
at most 8.7 s on the 66 configurations, 49 converged, the others a looser certified upper bound. Guide: [repair-and-wrapping.md](../guides/repair-and-wrapping.md), "Snap back
onto the input"; numbers: `benchmarks/WrapAccuracyProbe` README. Not done: an 800-mesh Thingi10K run (criterion a of the note: clean on 99 %; 283 of 283 in the spikes).

#### Stage 7: envelope containment

Phase 5 #2 (Wang et al. 2020; `fast-envelope` is MIT; `MeshEnvelope` is the prototype). One piece of work serves four tasks: quality passes that stay near the input, the alpha-wrap simplification, the `Reducer` `MaxDeviation` check (92-97 % of its time) and the envelope-guaranteed pipeline. It was planned before the alpha-wrap stage (7b), which keeps failing on the trade-off between quality and fidelity; since the stop, 7b uses `IsWithin` for that (see 7b). **Stopped 2026-11-01 (owner decision)** after its stop criterion was met; the code merges as an internal tool (#263, #268), see the hotspot row on `MaxDeviation`.

Started 2026-11-01 in the indirect-predicates session: design [design/ENVELOPE.md](../design/ENVELOPE.md) (#258), approved by the owner: double inputs by a filter plus exponent alignment, polyhedra after the paper's Prop. 3.1 (eps/sqrt(3); `MeshEnvelope`'s 0.8/0.6 shape only as a proven option), an internal class first (`MeshEnvelope` replaced in its own PR once the BigInteger-clipping oracle agrees and it is within 5x of `IsWithin`), one PR per step. The envelope does not replace the per-operation self-intersection checks

Tier: L. Parallel: 1 large session, after stage 5

#### Stage 7b: alpha wrap quality

Owner decision on #199. (History: #199's branch passed no gate and was not merged.)

**Done 2026-11-02: merged in #292** (34 wrap cases on master with #311: p01 3.75 → 8.08°, holdout 3.34 → 7.59°; share > 170° 0.64 → 0.05 %; time 1.21× / 1.07×; G1 accepted by the owner with its documented misses).

Then in the same session the bundled Reducer + Remesher upper bounds (2026-11-02): C, speculative parallel `MaxDeviation` certification, built bit-identical but slower than master (bumpy 0.001: 31 → 46 s; the queue reorders after each collapse, window hits 53-95 %, and the existing inner parallelism already uses about 2.2 cores): measured and closed (#323 docs); A, one union-box query per collapse, about 21 % of `SimplifyWithin`, bit-identical; B (the same in the Remesher) 4-6 %, not built; D, a permission-grid accept filter, sound but not bit-identical by guarantee, pays only at coarse tolerances (0.01: about 40 % of the total; 0.001: a loss): not built (owner 2026-11-02).

Then, in the same session, the upper bound and literature step of Phase 5 #5 (inside / outside for open and broken inputs).

**Earlier status:** the new quality pass (#292, G1: D0.1 + cap-flip exemption + guarded cap split) is ON by default in the wrap fallback (`AlphaWrapQualityPass`); 34 wrap cases: p01 3.66 → 7.94° (holdout 3.35 → 7.62°), share > 170° 0.63 → 0.05 %, (c1)/(c2) 18/18, noise gate 4/18 (holdout 1/16) as documented misses; time ratio being re-measured after the rejection cache (projected 1.22).

**Owner decision 2026-11-01:** 7b no longer waits for stage 7. The fidelity bound that the envelope was to provide comes from the existing `IsWithin` / `MaxDeviation` check (certified, conservative, 46-213 µs per query; exactness changes no decision there), not from the exact envelope: its ε/√3 polyhedra accept only 8-17 % of what `IsWithin` certifies (#268), so they would block exactly the quality operations 7b needs.

Order: (1) the MeshRepair wrap-resolution session first, since it changes 7b's input; (2) then 7b as a bounded diagnosis of the failing local patches of the hard-feature policy, no threshold tuning, starting with whether the trials on `fix/alpha-wrap-simplification-quality` already guarded their operations by a deviation check; (3) only then a quality pass with every operation guarded by `IsWithin` against the wrap tolerance. The exact envelope serves tests only as a sufficient check

Tier: L. Parallel: 1 large session, after the wrap-resolution session **Owner 2026-11-02:** acceptance (c) replaced by per-mesh floors (no triangle < 0.5°, global min / max not worse than the simplified wrap, share > 170° ≤ 0.1 %) plus relative improvement and the reported distribution (literature: Shewchuk 2002, Babuška–Aziz 1976, Morvan–Thibert 2004, Hu et al. 2017); G1 (D0.1 + cap-flip exemption + guarded cap split) accepted after one last variant, (d) misses documented, ON by default in the wrap fallback with a switch. Follow-up: degenerate triangles of the raw alpha wrap itself (eg 59196, where the simplification falls back to the unsimplified wrap).

**Owner decision 2026-11-08 (Alpha Wrap 2.0):** the quality pass is off by default (`MeshRobustRepair.AlphaWrapQualityPass
= false`, #413, after the simplification's quality guard #405): with the guard it adds little (p01 about 0.15° better,
no triangle below 0.5° or above 170° either way) at about 30 % of the pipeline's time.

#### Remesher (slot order item 1)

1. Remesher done (medium): not replaced.

#### Wrap resolution, raw wrap and volume checks (slot order item 2)

2. **MeshRepair wrap-resolution session** (medium, owner 2026-11-01; owner 2026-11-01 later: it starts when the slot of #256 frees, without waiting for the rest of stage R, whose 1b and UTM tolerance touch only SafeRounding): in the MeshRepair-400 worst case, `wrap.simplify` takes 24 % of the time on 17 meshes, because tiny inputs (450-650 triangles) are wrapped at 180k-415k triangles (resolution from the bounding box, not the input); couple alpha / offset to the input, start coarser, or speed up the simplifier, under the F-score and fidelity gates (data: `benchmarks/MeshRepairBenchmark/cases/robust_phases_2026-11-01.csv`). It precedes stage 7b (alpha wrap quality). The volume checks (20 % of the time, all 400 meshes): the redundant check before an exact resolve is gone (#273, bit-identical, −21 % on the 20 measured meshes).

Owner decision 2026-11-01, low priority, after stage R and the wrap session: a tighter sample region for the IoU check (only 16 % of samples hit the union; upper bound about 10 % of the 400-set time; measurement and options in [design/VOLUME_CHECK_SAMPLING.md](../design/VOLUME_CHECK_SAMPLING.md), parked 2026-11-02). It must provably contain the union of both solids, so the estimator stays unbiased with lower variance; results are no longer bit-identical, the quality thresholds stay; its own PR with an A/B; **merged 2026-11-02 in #305 (option A, cells for closed meshes with exact winding, B as the fallback): 400 set 0 verdict flips, repair path identical, volume phases −7.8 %, cell checks −31 % (38 % instead of 17 % of samples in the union).

Follow-up (owner 2026-11-02): one octree per component box measured and closed (upper bound 1.7 %; [design/VOLUME_CHECK_SAMPLING.md](../design/VOLUME_CHECK_SAMPLING.md) §5); the 42327 classification split done (diagnosis: coplanar_stack 72 %)**; **started 2026-11-02 (owner, ahead of 7b's merge, file-disjoint: MeshAlphaWrap / Delaunay3 only):** degenerate triangles of the raw alpha wrap (eg 59196): diagnosis done (needles from rule-2 projection of the clamped dual-edge point, all 21 triangles < 0.5° in 59196/163738; caps > 170° from make_manifold); fix A (project the unclamped circumcentre, exact guard) merged in #311; then B (owner): B3, refinement at the non-manifold sites, as a prototype with a stop rule (≥ 50 % of the caps gone on the 800 sample, otherwise docs only; B1/B2 dropped after the probe); the manifold-step caps (12–15 triangles > 170° on 4–6 of 19 meshes), measured on a large Thingi10K subset, bug-or-inherent verdict against the paper first, fix in its own PR; B3 met its stop rule (800 sample, 300/3000: caps −86 %, band max 8.76 → 1.11, 0 guarantee failures, time ×1.22 median) and is merged in #317 (2026-11-02), `RefineNonManifold` default on (owner 2026-11-02); the raw-wrap session is archived; first look against CGAL's alpha wrap (30 meshes + 19 wrap cases, 300/3000): guarantees, band and Hausdorff equal, CGAL +10–15 % triangles at about 4–6× our time; CGAL has 0 triangles < 0.5° / > 170° (ours 1/2 with B3, master 1/7) and a p01 angle about 2° higher; parked: the remaining pinch caps (102793, 118678, 1505037; all on cells the manifold step moves after B3 found no separation-preserving candidate, exposing facets up to 40 α where CGAL's output stays at 2–4 α; ideas: a third candidate on the segment to the nearest input point, refining the inner neighbours, the smallest-radius candidate in the manifold step) and the p01 gap; the slow `exact.resolve` on small inputs (67709, 42327) goes to the boolean-performance session as a diagnosis.

Owner decision 2026-11-08 (far-part bug, Boolean session, branched from #420): when an input's parts lie far apart compared to their size, `MeshRobustRepair` uses the largest component's diagonal for its internal scales (opt-in reference diagonal for `MeshPostRepairCleanup`, public default unchanged), and when the exact result is degenerate only by the all-triangles diagonal, `Apply()` returns **false** with the exact mesh and the reason instead of accepting an 8-triangle wrap blob (IoU 0.039). Separately, **measure first, no code**: count on the thingi cohort how often the wrap / solidify fallbacks are accepted with a poor volume IoU (they have no volume check by design); a guard is decided from that data.

#### Wrap resolution, 7b, Reducer and Remesher sessions (slot order item 4)

4.

**Started 2026-11-02:** the wrap-resolution session (#280 merged: C1 patch bound, wrap.simplify −69 %, results identical) continues with **stage 7b** (owner); **CLI / MCP docs** (stage 8, medium) run in their own session in the slot of the envelope session (stack #250-#268 merged, session archived). After 7b, in the same session (owner 2026-11-02): one bundled Reducer measurement, upper bounds only, from [design/RESEARCH_REDUCER_REMESHER.md](../design/RESEARCH_REDUCER_REMESHER.md) (#286): `MaxDeviation` by speculative parallel certification (bit-identical) and an adaptive permission-grid accept filter; the self-intersection check (73 % in `TriangleHashGrid.Query` on the wrap meshes) by one union-box query per collapse.

Owner 2026-11-02: the same union-box lever is measured for `Remesher.PreventSelfIntersections` too (6-10x after #298; every other lever closed there). Building needs the owner's go. The research session reads the full texts now (hosts allowed by the owner).

Reducer A merged in #324 (2026-11-02): −11 to −37 % on the reducer cases, `SimplifyWithin` −10.6 %. Also started 2026-11-02, above the session limit by owner exception: a medium **Remesher session** for the cost of `PreventSelfIntersections` (about 17x; levers: the coplanar 2D shortcut, unblocked since #249/#256, and a clearance filter), profile and upper bounds first. A review-only session only when the stacks and the meshing PRs wait for review at the same time.

#### Phase 2 items: alpha wrap, remeshers, feature detection, NotCleanReason

- [x] Alpha wrapping (`MeshAlphaWrap`, Portaneri et al. 2022): closed, manifold, intersection-free wrap with an offset
  around any input (soups, open meshes, point clouds), on an own exact 3D Delaunay triangulation (`Delaunay3`).
  Benchmark on Thingi10K: `BENCH_REPAIR=wrap`, `analyze_wrap.py` (comparison with the solidify fallback).
  - [x] Quality pass after `MeshRobustRepair.SimplifyAlphaWrap`: the simplification keeps the fidelity (F-score, edges,
    normals equal at a quarter of the triangles) but the 1%-worst min angle drops from 16.2 to 3.8 degrees (17 wrap
    results of Thingi10K, benchmarks/MeshRepairBenchmark README, re-evaluation); eg a short remesh pass with
    `Remesher.MinTriangleQuality` on the simplified wrap, or a min angle bound in the simplification. Trials so far: `fix/alpha-wrap-simplification-quality`, none passes every gate (unverified, see Next, stage 7).
    Met by Alpha Wrap 2.0 (the #405 guard among its changes; final 800 run p01 median 11.34°), see [Alpha Wrap 2.0](#alpha-wrap-20-milestone).
- [ ] Remeshers must not leave degenerate triangles. `Remesher` and `RemesherPro` (`g3cli remesh` settings) leave
  degenerate triangles or self-intersections on 18 of 20 clean Thingi10K meshes, 99% of the triangles with q < 0.1 at
  feature constraints (`benchmarks/RemeshBenchmark`). `RemesherPro` (8 x `RemeshIteration` and a full pass without
  smoothing) leaves a zero-area triangle in the band of `TerrainSafetyTests.SafetyLine_AlongSurface_BandIsOneCleanPiece`,
  where `Remesher` leaves none. Opt-in: `Remesher.MinTriangleQuality` (also `RemesherPro`; curve vertices smoothed
  along their curve, guarded vertex moves, flips of poor pairs, no splits or collapses that create flat triangles or
  flip normals; `benchmarks/RemeshQualityBenchmark`). Default decided with the fidelity metrics: `g3cli remesh` uses 0.2 (on
  Thingi10K all fidelity means equal or better, single meshes and coarse primitives worse in places, zero-area triangles in 0 instead of 17 results, 1.5x the time), the
  library default stays 0 (upstream behaviour; thin walls far below the edge length get worse with it). Open: the
  self-intersections (next item).
- [ ] Remeshers produce self-intersections: with the `g3cli remesh` settings without `--min-quality` 19 of 20 Thingi10K
  results have self-intersecting triangle pairs (19768 pairs, the inputs 1522), mostly from valence flips and collapses
  (no geometric check by default). `MinTriangleQuality` (0.2, the `g3cli` default now) reduces them (17 of 20 results,
  3105 pairs; far fewer are created during the passes)
  but does not prevent them. Before #640 (fold check, merged 2026-11-12) 9 of 150 procedural primitives ended with a few
  more pairs than without it, all at the bottom rim where the flat cap meets the side (folds onto the cap, no normal
  flips); with #640 the primitives have 129 pairs (from 281; only the flattened cones cone12_x0.6, cone16_x0.6 left) and
  the 20 Thingi10K meshes 1186 new pairs at x1 (from 2113), most of them not local (no shared vertex), so the fold check
  cannot see them ([REDUCER_REMESHER_20.md](../design/REDUCER_REMESHER_20.md) section 13). The repro cases of #621 in
  `benchmarks/RemeshQualityBenchmark`: taper10_x0.15 (12 -> 16 pairs), taper16_x0.1 (0 -> 12), taper32_x0.1 (0 -> 12),
  taper32_x0.6 (0 -> 8), cone16_x0.45 (0 -> 10), cone24_x0.15 (0 -> 6), cone24_x0.3 (0 -> 10), cone24_x0.6 (0 -> 31),
  cone32_x0.6 (0 -> 8) (and cone12_x0.6, cone16_x0.6, flattened to zero volume without `RejectInvertingPasses`).
  Opt-in: `Remesher.PreventSelfIntersections` (also `RemesherPro`): an exact check of every collapse, flip, split and
  smoothing / projection move against a triangle grid. Every result whose input is free of self-intersections is
  free of them (all 192 procedural cases, 15 of 20 Thingi10K meshes; the other 5 inputs intersect themselves), at
  about 6-10x the time after #261 (measured on master b7fbc52); the axis-plane case of `TriangleTriangleFilter` takes
  the gears 15 % and the primitives 5 % lower, bit-identical (`benchmarks/SelfIntersectionBenchmark`). The 2D shortcut for coplanar neighbours (#261 took it, under 0.2 % left) and
  a clearance filter (at most 5-10 %) were measured and closed there; what is left is the number of candidate pairs.
  Open: the thin walls, where the check blocks the folds but the result
  ends far from the input (next item).
- [ ] Remeshing far above the wall thickness folds walls through each other and can turn a mesh inside out, with
  and without `MinTriangleQuality`: Thingi10K 135363 (a 0.8 plate with thin-walled tubes, walls 0.75, target = mean
  edge 11.6) ends inside-out in both variants (signed volume 4448 -> -4706 without, -4021 with the option; the sign
  changes at pass 10 / 8); the thin-walled tubes of `benchmarks/RemeshQualityBenchmark` (wall 0.05 / 0.1, targets
  0.5..1.6) end with dozens to hundreds of self-intersecting pairs in every case and 2%..700% of the input volume,
  some inside-out (`Remesher`: 3 of 24 without the option, none with it; `RemesherPro`: tube16_w0.05_t1.6 only
  without, tube32_w0.05_t1.6 only with it), the sign of the volume changing back and forth over the passes.
  Done: `Remesher.RejectInvertingPasses` (default on, also `RemesherPro`) rolls back a pass that turns a closed
  component inside out and counts it (`InvertingPassesRejected`); `g3cli remesh` reports the rolled-back passes and
  warns when the edge length is more than 4 times the estimated wall thickness. Done (opt-in):
  `Remesher.TargetEdgeLengthF` with `RemeshSizing.FromWallThickness` (target edge length the local wall thickness;
  `g3cli remesh --thickness-sizing 1`): the 24 tubes keep their volume (0.99..1.00 instead of 0.16..7.04) and surface
  (F 0.1 % 0.94..1.00 instead of 0.01..0.13); with `PreventSelfIntersections` as well all 24 are clean, at 12k..50k
  triangles and 6..550 s each. `PreventSelfIntersections` alone gives no pairs but keeps 0.54..4.8 of the volume
  (`benchmarks/RemeshQualityBenchmark`, Thin walls). Open: 135363 with the sizing has volume 1.00 and F 0.98 but 1.1M
  triangles, 22613 pairs (in a diagnostic run nearly all flat slivers in axis planes; whether stage R false
  positives are among them is not checked) and 146k near-degenerate triangles; with the check as well it ran for more
  than 90 minutes; the check alone is clean but keeps 1.31 of the volume. Depends on stage R and the
  faster self-intersection check (the shared triangle-triangle prefilter session), then possibly envelope
  containment (stage 7).
- [x] Feature detection misses vertex features: the apex of a smooth cone (no crease edges) is not pinned and is rounded
  off by the remeshers: cones with 12 or more slices (their side edges are no creases) 1.4..2.8 target edge lengths
  from the input; with `MinTriangleQuality` 1.4..3.2, more in 12 of these 24 cases of `benchmarks/RemeshQualityBenchmark`
  (its guards keep a few vertices near the apex up to an edge off the surface). Cones with up to 10 slices keep the
  apex as a junction of creases. Done: `MeshConstraintUtil.PinSharpVertices` (opt-in, after
  `PreserveBoundaryAndFeatures`) pins interior vertices with an absolute angle deficit of at least 75 degrees that
  have no curve constraint; `g3cli remesh` uses it by default (`--sharp-vertex-angle 75`, 0 = off). The cones end 0.20..0.66 instead of 1.37..3.15
  target from the input (mean Hausdorff of the 150 primitives 0.341 -> 0.115); on Thingi10K it pins 1 vertex in 20
  meshes (39460: Hausdorff 0.78 -> 0.33 target), the other 19 are unchanged (`benchmarks/RemeshQualityBenchmark`,
  PinSharpVertices).
- [ ] Self-intersecting pairs near a pinned cone apex (known, owner 2026-11-23, #1451): with `PinSharpVertices` and
  `MinTriangleQuality` a few cones of `benchmarks/RemeshQualityBenchmark` (`pin=30`) end with self-intersecting pairs
  (cone12_x0.15: about one edge below the pinned apex, where the triangles face apart by the shape of the input; the
  place was not checked in the other cases). Before the ring check
  of issue #1441: 9 pairs in 2 of 150 primitives (cone24_x0.15, cone24_x0.2); with it 8 pairs in 3 (cone12_x0.15,
  cone12_x0.6, cone32_x0.2). Which case is hit is chance; leaving out the operations at fixed vertices moved the pairs
  to other cases. `RemesherRimFoldTests.Rim_Pinned_NoSelfIntersections_UnderTranslations` checks the rim and bounds
  these pairs to two edges below the apex. `PreventSelfIntersections` prevents them.
- [x] `MeshRobustRepair.NotCleanReason` reported only the first failed check: "degenerate triangles" hid the
  self-intersections of most remeshed meshes, and the inside-out result of 135363 without `MinTriangleQuality`. Done in
  #159: `MeshRobustRepair.FindDefects` / `NotCleanReasons` report every failed check (`NotCleanReason` keeps the first),
  and the benchmarks write them (eg RemeshBenchmark `not_clean`).

- **Done: procedural coverage of `WindingContouring.FinishHoles` (2026-11-17, #1069, hand-built fallback).** All 488 natural uniform-grid probes reported zero dropped triangles. An exhaustive 256-pattern local topology check explains why the face-vertex construction prevents the missing-quad state on ordinary normalized uniform grids when actual face/edge placement succeeds, with consistent signs and valid ids. The allowed hand-built fallback (box with a missing quad, with and without a crossing tetrahedron) checks the exact count and both verdicts across `Similarity.All()`, bit for bit at exact scales. Supplemental real grid contours use the existing face-refusal seam: ThinPlates seeds 1 and 3 at resolution 24 report 4 / 8 dropped triangles and 0 / 41 fill intersections; tests cover topology, finiteness, exact output checks, similarities, determinism and reuse. All three requested hand mutants fail. Search inputs/counts, the bounded unreachability explanation and its limits: [coverage report](../design/FINISH_HOLES_COVERAGE.md).

### Open for the future (2026-11-15)

- **Tet meshing of enclosed cavities (#2081 follow-up, option b).** `MeshTetrahedralization` refuses a hollow solid (`TetStatus.CavityInput`, #2081): the wrap's carving starts from outside and never reaches a cavity, so its tets would fill it. Real support: seed the wrap's carving from inside each cavity as well (its outside region then includes the cavity, and the boundary gets one shell per cavity), with the tests of #2081 turned from the refusal to a result with a hole. Needs a design note (the wrap's guarantees with more than one outside seed, the nesting by parity, cavities with islands) before code.

List as of 2026-11-17. Done and removed from this list: Alpha Wrap 3.0 (B) (#774, #898, its 800 run passed, owner 2026-11-15), #747 (first-pass
guard no-go, #937), #919 (closed as valid output, #927), the adaptive alpha spike (no-go, stays a study, #924), the procedural
coverage of `WindingContouring.FinishHoles` (#1069, 2026-11-17, see above), item 5,
the `RejectInvertingPasses` snapshot (2026-11-17, [INVERSION_GUARD_SNAPSHOT.md](../design/INVERSION_GUARD_SNAPSHOT.md):
the copy is at most 8.6 % of the run, about 10 % with the garbage collection it causes, so no realistic replacement of
it reaches the 10 % bar; a parallel bit-identical sign count gains nothing; an incremental volume is not
decision-identical near the tolerance, where the rollbacks happen, 206 of 7700 passes, cones and thin tubes; parked as
owner options: component labels plus an undo log in `DMesh3` or reused snapshot buffers, ceiling above 10 % in only 4
of 9 configurations, 3 of them `RemesherPro` on two procedural inputs of up to about 75k triangles, 9.9-10.6 % for
`Remesher` on the fourth).

1. ~~Default decisions (owner) for the opt-in levers~~ decided 2026-11-17 after the 800 run
   ([ALPHA_DEFAULTS_800.md](../perf/ALPHA_DEFAULTS_800.md), run 43972566855 and the cap run 44013288852): lever 6 K (`AlphaWrapFeaturePass`,
   #736) stays opt-in; the raw-size budget (#846) stays off by default, with `MaxAlphaCoarsening` (#1014) opt-in; recipe for a
   bounded tail: budget 300,000 with `MaxAlphaCoarsening = 1.2` (mesh 40118: a coarsening above about 1.2 fills a hollow behind a narrow
   neck). Owner 2026-11-22: the budget stays off by default (plan #1248 closed); turning it on would need one 800 run of that recipe first.
2. The wrap tail above 20 s: 18 Thingi10K wrap pipelines of 21.9-77.7 s in the first runtime-watch report (#888),
   judged by the regression rule once the watch has a baseline.
3. A quality-aware manifold step: an angle bound for the facets that `make_manifold` exposes (diagnosis in #919).
   Output-changing, gated by an 800 run. Built in #1045 as the opt-in `MeshAlphaWrap.PullPinchPoints`, default off
   (design: [ALPHA_WRAP_MANIFOLD_QUALITY.md](../design/ALPHA_WRAP_MANIFOLD_QUALITY.md)). Where no point on the offset surface
   keeps the separation, the pinch refinement uses the projected circumcenter pulled back to the separation depth, at most 2
   offsets out, so the spots become manifold by carving. Relaxed promise: vertices in [offset, 2 offset]. 800-run table in
   #1045 (merged). Stays opt-in, default unchanged (owner 2026-11-17, made with the merge of #1045; 800 run 44064241725).
4. Remeshers, Phase 2: degenerate triangles and self-intersections by default, and walls folding far above the wall
   thickness (135363). Measured 2026-11-17 (#1075, [REMESHER_PHASE2_MEASURED.md](../perf/REMESHER_PHASE2_MEASURED.md)), defaults
   unchanged (upstream's, owner). The opt-in safe preset `Remesher.ApplySafePreset()` / `g3cli remesh --safe` (`MinTriangleQuality`
   0.2 + `PreventSelfIntersections`, 19x the plain default on Thingi10K) is merged (#1085; owner go, defaults unchanged).
   Alpha wrap, done (owner 2026-11-17): an opt-in target triangle count that keeps the guarantees, defaults unchanged, the budget
   default stays off (merged #1106); the additive final-result volume IoU diagnostic of boolean result class E (`MeshRobustRepair`, `Apply()` unchanged) is done with #1096 (below).
   **Final-result volume IoU and the answer to #1096** (owner decision 2026-11-17, class E option (a); option (b), a guard that rejects a
   result, is not taken: an open sheet has almost no reference volume, so a volume guard would reject every thin open sheet).
   `MeshRobustRepair.MeasureResultVolumeIoU` (opt-in, default off) sets `ResultVolumeIoU`, the volume IoU of the final result in `Mesh`
   against the input as given to `Apply()`, on every path (pass-through, repair, exact resolve, solidify, alpha wrap): the same
   reference (the input's winding number solid), sampling and estimate as the volume checks (`MeshRepairMetrics.VolumeIoUAtLeast` at
   `MinVolumeIoU`, 0.99 if the checks are off), so it equals `RepairVolumeIoU` where the repair result is the final one. NaN where it
   is not computed (off, `Apply()` false, an input that encloses no volume, eg a single open sheet). `ResultPath` (always set) names the
   stage that produced the result (`PassThrough`, `Repair`, `ExactResolve`, `Solidify`, `AlphaWrap`; with passed-through parts the
   stage of the rest). Nothing else changes: `Apply()`, `ResultReason`, `NotCleanReason` and every other output are the same with and
   without it (a hash of the mesh bit for bit and of the outputs, `ResultVolumeIoUTests`). `g3cli repair` reports `result_path` and,
   with `--measure-result-iou`, `result_volume_iou`. `ResultVolumeIoU` is an estimate that stops early where the sampling interval lies clearly on one side of `MinVolumeIoU`: a value far from it is good to a few hundredths only, so the IoU numbers below are approximate (author's runs, not all pinned by tests; the tests pin ranges). Cost, measured by the author (Release, median of 5, net10.0, cloud container): opt-in, because it
   adds a copy of the input, the input's oriented copy and winding number tree, and one more IoU estimate: 14 % on a clean sphere
   of 19k triangles (164 -> 187 ms), 24 % on one of 1.4k (139 -> 172 ms), 18 % on the exact resolve of two spheres (76 -> 90 ms),
   within noise on a wrap (3.4 s, the wrap dominates). Always on would be cheap in absolute terms and would not change a result, but
   measurable on the fast paths: not the default.
   **Lost-area report** (#1479, owner decision: built as the first step): `MeasureLostArea` (opt-in, default off; 40 % of the repair's time on a 99k-triangle
   sphere with a hole, `benchmarks/LostAreaBenchmark`) sets `LostArea`, `LostAreaShare`, `LostTriangleIds` and `LostAreaMaxDistance`: the input's surface (sampled, both sides of a sheet) farther than a tolerance
   from the result (twice the solidify cell, twice the wrap offset, else `RoundingMaxDisplacement` times the diagonal; `LostAreaTolerance` overrides). It reports and does not
   judge: an interior wall removed by design and a damaged result read the same (guide `repair-and-wrapping.md`, "Lost-area report"). The share of lost area outside the
   result's solid (O1 of the diagnosis note, `LostOutsideArea` / `LostOutsideShare`, 2026-11-30) is built: it separates the by-design cases (at most about 1.3 %) from the damaged ones
   (6.8 % fin, 72 % 100040). The mechanism of the damaged mesh (a volume check against an input reference without a solid, then `Solidify`) was fixed by #1579 (#1548, the
   oriented, welded reference): its procedural reproducers now end in the repair stage with nothing lost (pinned in `MeshRobustRepairLostOutsideTests`); 100040 itself was not
   re-measured. Open: the acceptance option O2 (an owner decision); O3 (reference guard) is superseded by #1579 for this mechanism.
   *#1096, is the wrap or the reference wrong? Neither: the two solids differ, for two reasons the IoU cannot tell apart.* Procedural
   reproducers of open, not winding-closed, self-intersecting inputs that end in the wrap (default `MeshRobustRepair`; the exact resolve
   fails with "not closed (winding number)", the solidify with self-intersections), each with the IoU against the input
   (`ResultVolumeIoU`), the IoU against its outer faces (`OuterVolumeIoU`, `MeshFidelityMetrics`), and the wrap contract:
   (1) *thin open walls*: two crossing flat ellipsoids with a hole, wall 0.004 against a diagonal of about 2.8: IoU 0.33 to 0.57 (the
   value depends on the wrap's alpha and offset), extra above missing (0.67 / 0.16 at the defaults), wall 0.001: IoU 0.18. The wrap
   encloses the surface at an offset of diagonal / 3000 on both sides (and alpha is diagonal / 300), so a wall thinner than a few
   offsets comes back as a layer several times as thick: volume far above the input's solid, with the result within the wrap's bound
   (alpha + offset) of the input and the input within it of the result. This is consistent with the three Thingi10K cases of #1096 (extra
   0.69 to 3.5 of the input's volume, missing 0.1 to 0.69, result to input at most 0.44 % and input to result 2.5 to 6.3 % of the diagonal), but
   not shown on them (see below).
   (2) *open surface with holes far larger than alpha* (two overlapping unwelded spheres, holes of 60 degrees): the winding number solid
   is the inside, but the wrap passes through the holes and is a layer around the surface: IoU 0.07, missing 0.94, extra 0.04. The repair
   result before the exact stage (self-intersecting, not used) had IoU 0.98.
   (3) *a single open sheet or no solid at all*: IoU NaN (the reference has no inside), the wrap is a slab; no number to compare.
   In (1) and (2) the IoU against the outer faces agrees with the whole reference (0.5 against 0.57, 0.06 against 0.07), so interior
   faces and nested shells are not what distorts the reference here (they do elsewhere, which is what `OuterVolumeIoU` is for). Reading
   for the user: for an open or self-intersecting input the wrap result is a closed surface near the input's surface, not the input's
   inside, and a low `ResultVolumeIoU` with a small Hausdorff distance in both directions means a wall thinner than the offset or a
   hole far larger than alpha, not a defect of the reference; the diagnostic makes it visible, a result is not rejected on it.
   Thingi10K (77958, 79136, 87345) was not run for this (no mesh in the repository, no network in a PR test); `BENCH_REPAIR=robust
   BENCH_FIDELITY=0` on a runner can add `ResultVolumeIoU` and `fm_oviou` for them if the owner wants the numbers on the real meshes (plan #1246). **Owner 2026-11-22: closed without the run (option A):** the procedural
   explanation stands.
   Also seen while building the reproducers: a 2.3k-triangle open soup of two spheres (holes of 60 degrees) took 21.9 s at the
   defaults (wrap 543k triangles before the simplification): above the 20 s line of CLAUDE.md for one input; filed as #1113 (no test reproduces it; closed 2026-11-18).
5. ~~Remesher `RejectInvertingPasses` snapshot~~: closed 2026-11-17, see the "Done and removed" line above (plan #1273).
6. Reducer scale-safe quadrics below about 1e-280 of the extent (#618, FINDINGS item 6): only on demand.
7. Remove `external/cgal_wrap.cpp` once no comparison needs it ([plan #1260](../plans/alphawrap-remove-cgal-wrap-and-second-ref.md)).
8. Local self-intersection untangling before the wrap (SIGGRAPH 2025 / 2026): spike done 2026-11-22
   ([research/SELF_INTERSECTION_UNTANGLING_2026-11.md](../research/SELF_INTERSECTION_UNTANGLING_2026-11.md)), no-go for
   untangling the input: the repair ends in the exact resolve on 84 of 84 procedural runs, and a prototype (40 of 42 clean)
   deviates more than the wrap. The real-mesh run on the solidify contours that lead to the wrap is done (2026-11-22, #1391,
   run 45021072749): of 36 Thingi10K meshes 7 still wrap, 5 with a raw self-intersecting contour; the prototype makes 3
   finish clean, but that solidify lies 1.5 to 16 % of the diagonal from the input against 0.25 to 0.27 % for the wrap:
   leaning no-go for a step before the wrap as well (owner's decision). Left as an owner option only: a standalone
   connectivity-preserving operation.
