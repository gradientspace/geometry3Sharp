# 2D meshing: the failure catalogue

The F cases of [MESHING2D_SPEC.md](MESHING2D_SPEC.md), section 2, as procedural fixtures, one state per row. Rows now: 124 covered, 0 pending, 3 deferred by the owner's scope, 2 blocked.
The table is generated from `benchmarks/Meshing2Benchmark/Oracle/Catalogue.cs` by `dotnet run --project benchmarks/Meshing2Benchmark -c Release -f net10.0 -- catalogue` (it prints the table only: replace the table below the legend with it, never redirect over this file); a test keeps it in sync.

- **covered**: runs now through the oracle (or the named test), on the registered production mesher.
- **pending**: the fixture exists and its input is checked now, including its area against the specification's value. `Meshing2CatalogueTests.Row_IsInItsState`
  fails as soon as the row's feature is registered in `Candidates/CandidateRegistry.cs` while the row still says pending, and another test fails when the production type
  appears without its feature. So nothing stays silently skipped.
- **deferred**: out of the first version by a numbered decision of the owner (section 5 of the specification).
- **blocked**: cannot run here, for the stated reason.

Inputs are integer or dyadic, without trigonometry, so many fixtures are dyadic analogs of the spec's decimal values; the note says where the difference matters. The
`m4.*` rows (grid, wedge and Steiner post-processing, which #200's stage list calls M4) are covered, and so is `m3.refine-again`; no row is pending.

| Case | Title | State | Waits for or run by | Note |
|---|---|---|---|---|
| F-1/a | Three crossing segments | covered | f-1/a |  |
| F-1/b | Three crossing segments | covered | f-1/b |  |
| F-1/c | Three crossing segments | covered | f-1/c |  |
| F-1/random | Random crossing segments, one seed of many | covered | f-1/random |  |
| F-2 | Five crossing segments, formerly a stack overflow | covered | f-2 |  |
| F-3/a | Crossing segments, exception | covered | f-3/a |  |
| F-3/b | Near-duplicate point (14th digit) on a segment, hull domain | covered | f-3/b | dyadic analog of the spec's coordinates |
| F-3/c | The same at 20 degrees | covered | f-3/c |  |
| F-4/a | 40 random segments at 25 degrees | covered | f-4/a | the spec runs 20 seeds; the benchmark sweeps them |
| F-4/b | 100 segments in a 20 x 20 square at 20 degrees | covered | f-4/b |  |
| F-4/c | 200 segments on a 50-grid at 20 degrees | covered | f-4/c |  |
| F-5 | 40 random segments at 30 degrees | covered | f-5 | the spec's seeds belong to another generator: this seed does not reproduce them |
| F-6/a | Segment through input points | covered | f-6/a |  |
| F-6/b | Two diagonals and a point just off them, 20 degrees | covered | f-6/b | epsilon is a power of two here |
| F-6/c | Two diagonals and a point just off them, 20 degrees | covered | f-6/c | epsilon is a power of two here |
| F-6/d | Two diagonals and a point just off them, 20 degrees | covered | f-6/d | epsilon is a power of two here |
| F-7/a | Overlapping collinear segments | covered | f-7/a |  |
| F-7/b | A contour running back along itself | covered | f-7/b |  |
| F-7/c | A spike | covered | f-7/c |  |
| F-7/d | Duplicate and reversed duplicate segments | covered | f-7/d |  |
| F-7/e | Bowtie contour | covered | f-7/e |  |
| F-7/f | All of F-7 at 20 degrees | covered | f-7/f |  |
| F-8 | Zero-length segments mixed with crossings | covered | f-8 |  |
| F-9 | Noding off must fail with a status | covered | f-9 |  |
| F-10/a | Vertex nearly on a segment, 20 degrees | covered | f-10/a |  |
| F-10/b | Vertex nearly on a segment, 20 degrees | covered | f-10/b |  |
| F-10/c | Vertex nearly on a segment, 20 degrees | covered | f-10/c |  |
| F-11/a | Nearly duplicate vertices, 20 degrees | covered | f-11/a |  |
| F-11/b | Nearly duplicate vertices, 20 degrees | covered | f-11/b |  |
| F-11/c | Nearly duplicate vertices, 20 degrees | covered | f-11/c |  |
| F-11/d | Nearly duplicate vertices, 20 degrees | covered | f-11/d |  |
| F-12/a | Double-digitised border, 2^-40 | covered | f-12/a | the wavy border is a fixed table, not sin(i) |
| F-12/b | Double-digitised border, 2^-20: the limit stops it | covered | f-12/b |  |
| F-13 | Micro-rings with coordinate noise | covered | f-13 |  |
| F-14/a | 40 stacked nearly identical squares | covered | f-14/a |  |
| F-14/b | 40 stacked nearly identical squares | covered | f-14/b |  |
| F-14/c | 40 stacked nearly identical squares | covered | f-14/c |  |
| F-14/d | 40 stacked nearly identical squares | covered | f-14/d |  |
| F-14/e | 40 stacked nearly identical squares | covered | f-14/e |  |
| F-15 | Snap cycle, tolerance 11/1024 | covered | f-15 | shifted from the origin into a frame of area 4; dyadic analog; band case (D14, w = tol): the ends are 0.91 tol apart, merged or not both pass |
| F-16 | Near-collinear pair with a third segment close to the shared end | covered | f-16 | dyadic analog at UTM scale |
| F-17 | Snap tolerance larger than a hole | covered | f-17 | the hole's four corners merge into one point: at most 5 vertices (today 8: no explicit tolerance yet) |
| F-17/b | A hole marker inside a hole smaller than the tolerance | covered | f-17/b | the contour collapses into one pixel; its marker must not empty the domain (area 100, at most 5 vertices); from the clean-room Q&A, MESHING2D_SNAP_QA.md answer 6 |
| F-18/a | Building wall 4 mm along a parcel border, tolerance merges it | covered | f-18/a | dyadic analog: 2^-8 instead of 5 mm; band case (D14, w = tol): the wall at exactly tol/2, merged or not both pass |
| F-18/b | Wall 62 mm away is kept | covered | f-18/b |  |
| F-19 | Thin wedges, wedge tolerance | covered | f-19 | O13: dyadic analog (o=1/32, snap=1/128, wedge=5/128); the fixture is the first of the spec's five |
| F-20 | Long edges cross a dense polyline at tiny angles, procedural analog | covered | f-20 | the public input CDT issue-211 is not fetched here; this is an analog built from its description |
| F-21 | Long parallel stripes: scaling check | covered | f-21 | the time target needs 20 000 stripes, run by the benchmark, not in the oracle's quadratic segment check |
| F-22/a | Back-and-forth border, no snapping: limit stops it | covered | f-22/a |  |
| F-22/b | The same with tolerance 2^-29: sliver gone | covered | f-22/b | at most 1000 vertices once the sliver is merged (the merged geometry meshes to about 220; today 20 007 at the Steiner limit, as F-22/a) |
| F-23/angle-0 | Max area 1/2, min angle 0 | covered | f-23/angle-0 |  |
| F-23/angle-20 | Max area 1/2, min angle 20 | covered | f-23/angle-20 |  |
| F-23/angle-30 | Max area 1/2, min angle 30 | covered | f-23/angle-30 |  |
| F-24/a | Region area limits on two sides of a diagonal | covered | f-24/a |  |
| F-24/b | Inner square as a second region | covered | f-24/b |  |
| F-25/a | No segment splitting: rectangle 10 x 20 | covered | f-25/a |  |
| F-25/b | No segment splitting: rectangle 10 x 30 | covered | f-25/b |  |
| F-26 | Precision limit at needle regions | covered | f-26 |  |
| F-27 | Needle refinement scaling (performance row) | covered | f-27 | time target: over 50 000 vertices in about 2 s; the time is measured by the benchmark |
| F-28 | A max angle alone refines | covered | f-28 | Q3: MinAngle 0 and MaxAngle 100, nothing else asks for refinement; every triangle ends at most 100 degrees |
| F-29 | Refining again with a max angle | covered | QualityMesh2MaxAngleTests.MaxAngle_ChainedRefine_AddsTheBound | Q3: Refine of a mesh with MaxAngle set refines for it |
| F-30/a | Invalid minimum angle next to a max area | covered | QualityMesh2Tests.InvalidMinAngle_IsAnArgumentError | D12: an angle below 0 or at 60 and above is an argument error, so it cannot disable the area limit (until M3 this row expected a mesh) |
| F-30/b | Invalid maximum angle | covered | QualityMesh2MaxAngleTests.MaxAngle_OutsideTheRange_Throws | Q3: a maximum angle of 60 or below, above 180 or NaN is an argument error |
| F-31/a | Min angle and area with locked outer boundary | covered | f-31/a |  |
| F-31/b | The same with a max angle | covered | f-31/b | Q3: the area exemption on a locked edge is the joint floor of both angle bounds |
| F-32 | Extreme edge lengths in refinement | covered | f-32 |  |
| F-33 | Per-triangle area limits on a point-set mesh | covered | f-33 | I8. Per-triangle area limits 1/4 on three unique Delaunay triangles around vertices 1 and 6 of the point-set mesh |
| F-34 | Area-only refinement (performance row) | covered | f-34 | time target about 14 ms; the time is measured by the benchmark |
| F-35 | Refining a point-set mesh keeps the hull | covered | f-35 |  |
| F-36 | Crossing locked breaklines: no vertex outside | covered | f-36 |  |
| F-37 | Parallel breaklines 2^-13 apart must terminate | covered | f-37 |  |
| F-38/a | Triangle with a small input angle, 30 degrees | covered | f-38/a | the spec asks for termination and validity here |
| F-38/b | Triangle with a small input angle, 30 degrees | covered | f-38/b | the spec asks for termination and validity here |
| F-38/c | Triangle with a small input angle, 30 degrees | covered | f-38/c | the spec asks for termination and validity here |
| F-38/d | Fan of 20 segments at 1/1024 rad | covered | f-38/d |  |
| F-38/e | Star spikes down to 2^-50 rad | covered | f-38/e |  |
| F-39 | High-degree input vertex | covered | f-39 | 1105 gives 108 lattice points; 32045 gives 324 for the spec's size |
| F-40/angle-33.75 | High minimum angle | covered | f-40/angle-33.75 |  |
| F-40/angle-34.5 | High minimum angle | covered | f-40/angle-34.5 |  |
| F-40/angle-40 | High minimum angle | covered | f-40/angle-40 |  |
| F-41/a | Thin rectangle, 20 degrees | covered | f-41/a |  |
| F-41/b | The same with a max angle | covered | f-41/b |  |
| F-42 | Bounded memory in refinement | covered | f-42 | bounded by the limit; memory is measured by the benchmark |
| F-43/a | Touching holes, 25 degrees | covered | f-43/a |  |
| F-43/b | A hole on the outer boundary with a seed | covered | f-43/b |  |
| F-43/c | A hole with its seed on its own boundary | covered | f-43/c | ring semantics (Q7): the ring removes it, the seed changes nothing |
| F-43/d | A thin hole | covered | f-43/d |  |
| F-44/island | An island in a lake is meshed (D5, owner 2026-11-01) | covered | f-44/island |  |
| F-44/pond | A lake in an island in a lake is removed again (D5) | covered | f-44/pond |  |
| F-44 | Hole in a hole, seeds outside and inside holes | covered | f-44 |  |
| F-45 | Two seeds in one region: the last wins | covered | f-45 |  |
| F-46/a | A segment inside a hole does not stop the removal (Q7) | covered | f-46/a |  |
| F-46/b | A crossing breakline opens no leak | covered | f-46/b |  |
| F-47/a | Concentric circles, inner a hole | covered | f-47/a |  |
| F-47/b | Concentric circles, inner a constraint | covered | f-47/b |  |
| F-48/a | Degenerate hole ring, three collinear points | covered | f-48/a |  |
| F-48/b | Degenerate hole ring, back and forth | covered | f-48/b |  |
| F-48/c | Degenerate hole ring, folded | covered | f-48/c |  |
| F-49 | Triangular hole at UTM scale | covered | f-49 | with ring semantics there is no seed to misplace; the helper of I4 is F-50 |
| F-50 | Interior point of thin or small contours | covered | RingInterior2Tests.F50_ThinObtuseAndStarContours_FindStrictInterior | I4 / D10: ConstrainedDelaunayMesh2.TryGetInteriorPoint |
| F-51/a | Tiny coordinates | covered | m1/tiny-64 |  |
| F-51/b | Huge coordinates | covered | m1/huge-64 |  |
| F-51/c | Mixed magnitudes | covered | m1/mixed-48 |  |
| F-51/d | Subnormal coordinates | covered | m1/subnormal-32 |  |
| F-51/e | Signs of the production predicates against the oracle, 1e-300 to 1e60 | covered | Meshing2PredicateTests.PredicateSigns_MatchTheOracle |  |
| F-52/a | Non-finite and out-of-range coordinates are argument errors | covered | Meshing2CandidateTests.InvalidCoordinates_AreArgumentErrors |  |
| F-52/b | Nearly collinear points | covered | m1/near-collinear-64 |  |
| F-53 | 1 000 published near-degenerate cases each | blocked |  | public fixtures are not committed and not fetched here (CLAUDE.md, licence check open); PredicateDifferentialTests and F-51/e and F-54 cover the same kind of input |
| F-54 | Near-cocircular signs at UTM scale and near zero | covered | Meshing2PredicateTests.NearCocircular_MatchesTheOracle | 20 000 cases, not the spec's 200 000, to keep the suite short |
| F-55/a | Millimetre features at 2^17 | covered | f-55/a |  |
| F-55/b | Millimetre features at 2^23 | covered | f-55/b |  |
| F-55/c | Millimetre features at 2^30 | covered | f-55/c |  |
| F-56/a | Exact Delaunay on a circle | covered | m1/lattice-circle-1105 | lattice points instead of random points: exactly cocircular |
| F-56/b | The same, one ulp off | covered | m1/near-cocircular |  |
| F-57 | Identical points | covered | m1/identical-5 |  |
| F-58/a | Parallel runs equal sequential runs (point sets) | covered | Meshing2CandidateTests.ParallelRuns_EqualSerial |  |
| F-58/b | 4 threads of near-cocircular predicates | covered | Meshing2PredicateTests.Predicates_InParallel_MatchTheOracle |  |
| F-58/c | 200 parallel quality runs | covered | f-58/c | the test harness runs it in parallel when the feature exists |
| F-59/a | Crossings create vertices, input ids stay | covered | f-59/a | Q8: input i stays vertex i, new vertices at n or above. Caller ids: decision D2 |
| F-59/b | Duplicate inputs map to one vertex | covered | m1/duplicates-signed-zero |  |
| F-60 | Results are independent of each other and of the input array | covered | Meshing2CandidateTests.Results_AreIndependentOfTheInput | the API has no vertex objects to share, so only this remains of the case |
| F-61 | +0 and -0 are one point | covered | m1/duplicates-signed-zero |  |
| F-62 | Point location on interior edges | covered | f-62 | the oracle probes vertices, edge midpoints and centroids through the location of the result |
| F-63 | Terrain simplification bound | deferred |  | Q5: it belongs to TerrainGreedyTIN (roadmap C2(D)) |
| F-64/a | Smoothing a finished mesh | deferred |  | Q4: O16 is out of the first version |
| F-64/b | Bounded Voronoi after smoothing | deferred |  | Q1: Voronoi output is out of the first version |
| F-64/c | Steiner point smoothing stays valid at 2^20 | covered | f-64/c | O15: 5 smoothing passes at 2^20 offset |
| F-65 | Grid: rounding flips nothing | covered | f-65 | O12: dyadic analog (grid 1/128) of the spec's 0.01 decimal grid; SnapRounding2TestsDecimalGrid checks the exact decimal 0.01 case |
| F-66 | Public polygon fixtures (earcut, delaunator, poly2tri) | blocked |  | no mesh files in the repository; needs a fetch script pinned by URL and hash and a licence check per fixture. GOLDEN_FORMAT section 2 has the slot for them |
