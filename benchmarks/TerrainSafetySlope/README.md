# TerrainSafetySlope (#2044)

`TerrainSafetyLines` on a ramp of slope k (a 40 x 40 m grid of 1 m, z = k x), a crest polyline from (10, 10) to (30, 25) on it, `SafetyDistance` 5,
default `Tolerance` and `ExcessTolerance`, in Horizontal and Guaranteed mode. It compares the refinement in queue order (before #2044, the internal
`RefineInQueueOrder`) with the longest-first refinement (after), and the certificate's work budget (`MaxCertifyRelaxations`, no budget by default)
at 1e8 with no budget.

```
dotnet run -c Release -- [slopes, eg 1,3,10,30,100] [orders: queue,longest] [budgets: inf,1e8]
```

Columns: wall time of `Compute()`; triangles of `RefinedTerrain`; the smallest angle of the refined triangles (those with an edge below 1 m):
its minimum, first percentile and median; `UsedSteinerPoints` (S); the relaxations of the certificate's Dijkstra passes; `Certified` (Horizontal
has no certificate); line points.

## Results (2026-12-01, one run, the cloud container of the session)

| slope | mode | order | budget | ms | refined triangles | min angle: min / p1 / p50 (deg) | S | relaxations | certified | line points |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | Horizontal | queue | - | 231 | 13374 | 6.7 / 15.8 / 35.3 | 0 | 0 | False | 518 |
| 1 | Horizontal | longest | - | 130 | 11202 | 13.3 / 25.2 / 35.3 | 0 | 0 | False | 521 |
| 1 | Guaranteed | queue | Infinity | 601 | 11978 | 8.0 / 15.8 / 35.3 | 6 | 5.53E+06 | True | 574 |
| 1 | Guaranteed | queue | 1E+08 | 460 | 11978 | 8.0 / 15.8 / 35.3 | 6 | 5.53E+06 | True | 574 |
| 1 | Guaranteed | longest | Infinity | 88 | 10122 | 8.0 / 25.2 / 35.3 | 3 | 1.1E+06 | True | 577 |
| 1 | Guaranteed | longest | 1E+08 | 68 | 10122 | 8.0 / 25.2 / 35.3 | 3 | 1.1E+06 | True | 577 |
| 3 | Horizontal | queue | - | 52 | 35962 | 3.0 / 8.6 / 17.5 | 0 | 0 | False | 1065 |
| 3 | Horizontal | longest | - | 49 | 23602 | 2.6 / 17.5 / 35.1 | 0 | 0 | False | 1030 |
| 3 | Guaranteed | queue | Infinity | 731 | 27322 | 7.8 / 8.6 / 17.5 | 6 | 1.43E+07 | True | 1033 |
| 3 | Guaranteed | queue | 1E+08 | 681 | 27322 | 7.8 / 8.6 / 17.5 | 6 | 1.43E+07 | True | 1033 |
| 3 | Guaranteed | longest | Infinity | 150 | 18338 | 14.2 / 17.5 / 35.1 | 3 | 2.24E+06 | True | 961 |
| 3 | Guaranteed | longest | 1E+08 | 148 | 18338 | 14.2 / 17.5 / 35.1 | 3 | 2.24E+06 | True | 961 |
| 10 | Horizontal | queue | - | 147 | 156162 | 0.8 / 2.8 / 11.3 | 0 | 0 | False | 3054 |
| 10 | Horizontal | longest | - | 145 | 96600 | 1.6 / 5.7 / 20.8 | 0 | 0 | False | 2893 |
| 10 | Guaranteed | queue | Infinity | 10993 | 109748 | 2.8 / 2.8 / 11.3 | 12 | 2.21E+08 | True | 2545 |
| 10 | Guaranteed | queue | 1E+08 | 2624 | 109748 | 2.8 / 2.8 / 11.3 | 6 | 6.15E+07 | False | 2545 |
| 10 | Guaranteed | longest | Infinity | 2287 | 69094 | 5.6 / 5.7 / 20.8 | 6 | 3.77E+07 | True | 2501 |
| 10 | Guaranteed | longest | 1E+08 | 2227 | 69094 | 5.6 / 5.7 / 20.8 | 6 | 3.77E+07 | True | 2501 |
| 30 | Horizontal | queue | - | 1010 | 816272 | 0.3 / 1.0 / 3.8 | 0 | 0 | False | 8400 |
| 30 | Horizontal | longest | - | 1008 | 490970 | 0.3 / 1.9 / 7.6 | 0 | 0 | False | 7575 |
| 30 | Guaranteed | queue | Infinity | 59230 | 569963 | 1.0 / 1.0 / 3.8 | 12 | 1.17E+09 | True | 6866 |
| 30 | Guaranteed | queue | 1E+08 | 6126 | 569963 | 1.0 / 1.0 / 3.8 | 3 | 7.97E+07 | False | 6866 |
| 30 | Guaranteed | longest | Infinity | 12896 | 350887 | 1.9 / 1.9 / 7.6 | 6 | 1.96E+08 | True | 6137 |
| 30 | Guaranteed | longest | 1E+08 | 4895 | 350887 | 1.9 / 1.9 / 7.6 | 3 | 4.82E+07 | False | 6137 |

Slope 100, longest first only (the queue order took 593 s in the spike, 4.95M triangles):

| slope | mode | order | budget | ms | refined triangles | min angle: min / p1 / p50 (deg) | S | relaxations | certified | line points |
|---|---|---|---|---|---|---|---|---|---|---|
| 100 | Horizontal | longest | - | 11942 | 4338744 | 0.1 / 0.6 / 4.6 | 0 | 0 | False | 29628 |
| 100 | Guaranteed | longest | Infinity | 184873 | 3024685 | 0.6 / 0.6 / 4.6 | 6 | 1.71E+09 | True | 22923 |
| 100 | Guaranteed | longest | 1E+08 | 51954 | 3024685 | 0.6 / 0.6 / 4.6 | 3 | 4.21E+08 | False | 22923 |

## Reading

- **Triangles:** longest first refines to 15 % (slope 1) to 38-40 % (slopes 10, 30) fewer triangles in both modes; the rule of which edge is split
  is the same, only the order differs.
- **Shape:** the first percentile of the smallest angle is 1.6 (slope 1) to 2 times larger, the median up to twice (unchanged at slope 1; slope 3 Horizontal: 8.6 / 17.5 degrees before,
  17.5 / 35.1 after; slope 30: 1.0 / 3.8 before, 1.9 / 7.6 after). The minimum is not always better (slope 3 Horizontal 3.0 before, 2.6 after):
  no angle bound is claimed (a split at the border of the refined zone need not be at the triangle's longest edge).
- **Certificate:** fewer and better shaped triangles need fewer Steiner points (slope 10: S 12 -> 6, 2.2e8 -> 3.8e7 relaxations, 11.0 -> 2.3 s;
  slope 30: 59.2 -> 12.9 s, 1.17e9 -> 1.96e8 relaxations).
- **Budget** (`MaxCertifyRelaxations` = 1e8; the default is no budget): slope 30 stops after the pass with S 3 (4.8e7 relaxations; the next pass is bounded by 9 T (1 + S)^2 =
  1.55e8): 4.9 s, `Certified` false, `Success` (with `RequireCertified`: `NotCertified`). Slopes 1 to 10 are not affected after #2044. Before
  #2044 such a budget would have stopped slope 10 (6.2e7 + the bound of S 12 > 1e8): the budget fits the longest-first refinement, not the queue.
- **Not bounded in #2044:** the first pass (and the refinement): slope 100 still took 52 s with the budget (4.2e8 relaxations at S 3, 3.0M
  triangles). Since #2068 the first pass is checked too (see the table below).
  A caller who needs the certificate on such a terrain within a budget raises the budget to what its passes can make (here about 2e8); since
  #2068 the first pass is limited too, so starting at more points does not get around it.
- **Cost per relaxation:** about 6e-8 s here (slope 30, no budget: 1.96e8 relaxations, 12.9 s with the refinement), so a budget of 1e8
  bounds the doublings at about 6 s of certificate work.

## After #2068 (the first pass checked against the budget, one certificate tree per Compute; 2026-12-01, one run)

| slope | mode | order | budget | ms | refined triangles | min angle: min / p1 / p50 (deg) | S | relaxations | certified | line points |
|---|---|---|---|---|---|---|---|---|---|---|
| 30 | Horizontal | longest | - | 1305 | 490970 | 0.3 / 1.9 / 7.6 | 0 | 0 | False | 7575 |
| 30 | Guaranteed | longest | Infinity | 12073 | 350887 | 1.9 / 1.9 / 7.6 | 6 | 1.96E+08 | True | 6137 |
| 30 | Guaranteed | longest | 1E+08 | 3667 | 350887 | 1.9 / 1.9 / 7.6 | 3 | 4.82E+07 | False | 6137 |
| 100 | Horizontal | longest | - | 7777 | 4338744 | 0.1 / 0.6 / 4.6 | 0 | 0 | False | 29628 |
| 100 | Guaranteed | longest | Infinity | 137924 | 3024685 | 0.6 / 0.6 / 4.6 | 6 | 1.71E+09 | True | 22923 |
| 100 | Guaranteed | longest | 1E+08 | 5690 | 3024685 | 0.6 / 0.6 / 4.6 | 0 | 0 | False | 22923 |

Slope 100 with a budget of 1e8: 52.0 s -> 5.7 s (no pass is made: the first could need more than 1e8 relaxations; the time is the refinement and the
lines). Without a budget the result is the same bits, 185 s -> 138 s (one AABB tree instead of one per pass saves about 1.5 s per pass, 3 s here;
the rest is run-to-run noise of single runs); its first pass alone takes about 37 s, the defect that #2068 PR 2 addresses (a well-shaped certificate mesh).

## The certificate mesh (#2068 part 2; 2026-12-01, one run)

`longestR`: the certificate on the refined terrain (as after #2044), `longest`: on the well-shaped certificate mesh M (default since #2068).
Command: `dotnet run -c Release -- 10,30,100 longestR,longest inf`.

| slope | mode | order | budget | ms | refined triangles | certificate triangles | certificate mesh ms | min angle: min / p1 / p50 (deg) | S | relaxations | certified | MaxExcess | line points |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 10 | Horizontal | longestR | - | 596 | 96600 | - | 0 | 1.6 / 5.7 / 20.8 | 0 | 0 | False | 0 | 2893 |
| 10 | Horizontal | longest | - | 210 | 96600 | - | 0 | 1.6 / 5.7 / 20.8 | 0 | 0 | False | 0 | 2893 |
| 10 | Guaranteed | longestR | Infinity | 2341 | 69094 | 69094 | 0 | 5.6 / 5.7 / 20.8 | 6 | 3.77E+07 | True | 0.134 | 2501 |
| 10 | Guaranteed | longest | Infinity | 563 | 69094 | 21216 | 212 | 5.6 / 5.7 / 20.8 | 3 | 2.48E+06 | True | 0.2 | 2501 |
| 30 | Horizontal | longestR | - | 867 | 490970 | - | 0 | 0.3 / 1.9 / 7.6 | 0 | 0 | False | 0 | 7575 |
| 30 | Horizontal | longest | - | 955 | 490970 | - | 0 | 0.3 / 1.9 / 7.6 | 0 | 0 | False | 0 | 7575 |
| 30 | Guaranteed | longestR | Infinity | 12757 | 350887 | 350887 | 0 | 1.9 / 1.9 / 7.6 | 6 | 1.96E+08 | True | 0.182 | 6137 |
| 30 | Guaranteed | longest | Infinity | 1797 | 350887 | 66768 | 452 | 1.9 / 1.9 / 7.6 | 3 | 7.6E+06 | True | 0.188 | 6137 |
| 100 | Horizontal | longestR | - | 8801 | 4338744 | - | 0 | 0.1 / 0.6 / 4.6 | 0 | 0 | False | 0 | 29628 |
| 100 | Horizontal | longest | - | 7725 | 4338744 | - | 0 | 0.1 / 0.6 / 4.6 | 0 | 0 | False | 0 | 29628 |
| 100 | Guaranteed | longestR | Infinity | 142711 | 3024685 | 3024685 | 0 | 0.6 / 0.6 / 4.6 | 6 | 1.71E+09 | True | 0.185 | 22923 |
| 100 | Guaranteed | longest | Infinity | 11692 | 3024685 | 224016 | 604 | 0.6 / 0.6 / 4.6 | 6 | 1.02E+08 | True | 0.101 | 22923 |

Slope 100 (default path, no budget): 142.7 s -> 11.7 s; M (224k triangles, against 3.0M of the refined terrain) is built in 0.6 s, the rest
is the refinement (about 7 s) and two passes on M. MaxExcess changes where M certifies at fewer points (slope 10: 0.134 at 6 points ->
0.200 at 3, still within ExcessTolerance 0.2: the certificate is the check); the lines are the same bits (Horizontal: the same rows).

## The review of #2088: the second run on the refined terrain, the clipped lattice rows (2026-12-01, one run)

Default `ExcessTolerance` 0.2, `longest` (the default path), no budget. Command: `dotnet run -c Release -- 10,30,100 longest inf`.

| slope | mode | order | budget | ms | refined triangles | certificate triangles | certificate mesh ms | min angle: min / p1 / p50 (deg) | S | relaxations | certified | MaxExcess | line points |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 10 | Guaranteed | longest | Infinity | 824 | 69094 | 21216 | 266 | 5.6 / 5.7 / 20.8 | 3 | 2.48E+06 | True | 0.2 | 2501 |
| 30 | Guaranteed | longest | Infinity | 1390 | 350887 | 66768 | 234 | 1.9 / 1.9 / 7.6 | 3 | 7.6E+06 | True | 0.188 | 6137 |
| 100 | Guaranteed | longest | Infinity | 11533 | 3024685 | 224016 | 548 | 0.6 / 0.6 / 4.6 | 6 | 1.02E+08 | True | 0.101 | 22923 |

The certificate mesh and the result are those of the table above (the same triangle counts, S and MaxExcess): the clipped rows test the same
lattice points.

`ExcessTolerance` 0.05. Command: `dotnet run -c Release -- 0,1,10,30 longestR,longest inf 0.05`. "certificate triangles" equal to the refined
triangles in a `longest` row: M did not certify, and the reported result is the second run on the refined terrain (reported if it is certified
or better than M's; the `longest` rows are after that rule of the review).

| slope | mode | order | budget | ms | refined triangles | certificate triangles | certificate mesh ms | min angle: min / p1 / p50 (deg) | S | relaxations | certified | MaxExcess | line points |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 0 | Guaranteed | longestR | Infinity | 1006 | 8394 | 8394 | 0 | 18.4 / 26.6 / 45.0 | 12 | 1.25E+07 | True | 0.0335 | 501 |
| 0 | Guaranteed | longest | Infinity | 1507 | 8394 | 8394 | 139 | 18.4 / 26.6 / 45.0 | 12 | 2.07E+07 | True | 0.0335 | 501 |
| 1 | Guaranteed | longestR | Infinity | 653 | 10122 | 10122 | 0 | 8.0 / 25.2 / 35.3 | 12 | 1.58E+07 | True | 0.0321 | 577 |
| 1 | Guaranteed | longest | Infinity | 583 | 10122 | 4956 | 73 | 8.0 / 25.2 / 35.3 | 12 | 8.4E+06 | True | 0.0375 | 577 |
| 10 | Guaranteed | longestR | Infinity | 5833 | 69094 | 69094 | 0 | 5.6 / 5.7 / 20.8 | 12 | 1.34E+08 | False | 0.0694 | 2501 |
| 10 | Guaranteed | longest | Infinity | 7655 | 69094 | 20536 | 180 | 5.6 / 5.7 / 20.8 | 12 | 1.69E+08 | False | 0.066 | 2501 |
| 30 | Guaranteed | longestR | Infinity | 35919 | 350887 | 350887 | 0 | 1.9 / 1.9 / 7.6 | 12 | 6.95E+08 | False | 0.102 | 6137 |
| 30 | Guaranteed | longest | Infinity | 42016 | 350887 | 64628 | 207 | 1.9 / 1.9 / 7.6 | 12 | 8E+08 | False | 0.0627 | 6137 |

- **Flat (slope 0):** M does not certify at 12 points (the default `MaxSteinerPoints`); the second run on R does, with R's bits (0.0335).
- **Slope 1:** M certifies (0.0375 at 12 points, half of R's relaxations).
- **Slopes 10 and 30:** neither mesh certifies at 12 points; M's result is the better one and stays (MaxExcess 0.066 against R's 0.0694,
  0.0627 against 0.102), at the cost of the second run on R: 5.8 -> 7.7 s and 35.9 -> 42.0 s against R alone. Slope 30 at 0.05 is above the
  20 s rule on either path (R alone took 35.9 s before this change); a budget, `MaxCertifyRelaxations`, bounds it.
