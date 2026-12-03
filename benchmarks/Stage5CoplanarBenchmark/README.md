# Stage5CoplanarBenchmark

Order-balanced A/B benchmark for Stage 5 (`4B-1`, [`docs/design/COPLANAR_REGION_CLIPPING.md`](../../docs/design/COPLANAR_REGION_CLIPPING.md) §10, #1630).

Compares `ExactMeshBoolean` with `ArrangementLinearCoplanarPairs = false` (legacy) vs. `ArrangementLinearCoplanarPairs = true` (Stage 5, both with `RegionClipping = true`) across:

- **Case S (2 ulp shift)** and **Case R (0.25 shift)**: unions of two procedural cylinders with coplanar circular caps (`ring = 61, 121, 241, 481, 961`, where each cap is a radial fan of `ring` triangles).
- **Crossing spheres (`n = 30, 60, 120`)**: non-coplanar fallback overhead check on curved meshes (`20,184` to `339,864` triangles) with no coplanar regions (`UsedLinearCoplanarPairs = false`, exercising the Step 2 flat-edge scan before falling back to legacy pair search).

Every pair compares the full 256-bit (64-hex) SHA-256 hash of the resulting `DMesh3` (vertex IDs, coordinates, triangle IDs, and corner indices; 12-hex prefix printed in the table), records `UsedLinearCoplanarPairs` (`linear` column), and reports median `TotalMs`, `ArrClassMs`, `PairsMs` (`intersections.pairs`), `RoundAsmMs`, `CandidatePairs`, and `IntersectingPairs` after 2 warmups each (with `--reps` capped to 1 at `ring >= 961`, logged per row in the `reps` column).

## Usage

```bash
# Full run (Case S, Case R rings 61..961 with legacy 961 enabled, and crossing spheres)
dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --rings 61,121,241,481,961 --reps 3 --legacy-961

# Crossing spheres only
dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --spheres-only --reps 5
```

## Measured Results — Stage 5 Commit 2

Scope in Commit 2: Region-Proxy 3D BVH, deduplicated exact 2D non-coplanar walks, same-mesh certified-plane skipping, and the parallel chunked Step 2 manifold flat-edge scan. Cross-mesh coplanar pairs remain on the legacy path until Commit 3 (Passes 2A–2C).

Environment: Linux x64, 2 cores, .NET 10.0 (`Release`), command:
```bash
dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --rings 61,121,241,481,961 --reps 3 --legacy-961
```

### Case S (shift of 2 ulps)

| ring | reps | linear | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 61 | 3 | yes | 211 | 250 | x1.19 | - | 207 | 10 -> 23 | 46 | 6128 -> 5776 | 2470 -> 2470 | OK (77BF5C99573E) |
| 121 | 3 | yes | 332 | 323 | x0.97 | x1.29 | 271 | 22 -> 31 | 52 | 23048 -> 22336 | 8530 -> 8530 | OK (B4653D3BB31D) |
| 241 | 3 | yes | 1220 | 1262 | x1.03 | x3.91 | 1126 | 95 -> 90 | 135 | 89288 -> 87856 | 31450 -> 31450 | OK (283352E8DD8F) |
| 481 | 3 | yes | 4046 | 3841 | x0.95 | x3.04 | 3521 | 331 -> 129 | 333 | 351368 -> 348496 | 120490 -> 120490 | OK (CC1C01BF3502) |
| 961 | 1 | yes | 15634 | 14615 | x0.93 | x3.81 | 13832 | 1318 -> 291 | 854 | 1393928 -> 1388176 | 471370 -> 471370 | OK (AEF95B55A3CA) |

### Case R (shift of 0.25)

| ring | reps | linear | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 61 | 3 | yes | 58 | 56 | x0.97 | - | 48 | 4 -> 10 | 8 | 5464 -> 4192 | 2018 -> 2018 | OK (4BD0FD7327D3) |
| 121 | 3 | yes | 208 | 189 | x0.91 | x3.37 | 181 | 20 -> 22 | 10 | 20376 -> 15920 | 6626 -> 6626 | OK (8189F8992529) |
| 241 | 3 | yes | 564 | 489 | x0.87 | x2.59 | 471 | 69 -> 39 | 25 | 77856 -> 61168 | 23614 -> 23614 | OK (E459090016F3) |
| 481 | 3 | yes | 1980 | 1744 | x0.88 | x3.57 | 1683 | 285 -> 85 | 107 | 306336 -> 241488 | 88870 -> 88870 | OK (8BA3094ADC3C) |
| 961 | 1 | yes | 7872 | 6428 | x0.82 | x3.69 | 6284 | 1162 -> 251 | 245 | 1210632 -> 955904 | 344354 -> 344354 | OK (73BBCE6B5297) |

### Crossing spheres (non-coplanar fallback overhead)

| n | triangles | reps | linear | legacy ms | stage5 ms | ratio | arr+cls (leg -> s5) | pairs ms (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 30 | 20184 | 3 | no | 98 | 116 | x1.19 | 50 -> 59 | 15 -> 19 | OK (84BA1A620BBB) |
| 60 | 83544 | 3 | no | 324 | 334 | x1.03 | 166 -> 181 | 59 -> 66 | OK (71875AD8F93C) |
| 120 | 339864 | 3 | no | 1373 | 1415 | x1.03 | 693 -> 798 | 259 -> 321 | OK (5ABE71657CFC) |

Because curved spheres have no coplanar components (`linear = no`), Step 2 scans the mesh edges before falling back to the legacy pair search (`+4 ms` in `pairs` at `n = 30`, `+7 ms` at `n = 60`, `+62 ms` at `n = 120` on 2 cores; total overhead `x1.19` at `n = 30` (`98 -> 116 ms`) and `x1.03` at `n = 60` and `n = 120`). Compared with the initial unsized-`Dictionary<long, int>` Step 2 implementation (`arr+cls 91 -> 126 ms`, `151 -> 201 ms`, and `567 -> 674 ms` (`+107 ms`) for `n = 30, 60, 120`), the parallel chunked `GetEdge` scan cuts the `pairs` overhead substantially; further Step 2 optimization or early skip will be evaluated before flipping the default in Commit 4.

## Measured Results — Stage 5 Commit 3

Scope in Commit 3: adds Passes 2A–2C on active coplanar planes (eliminating cross-mesh `O(n²)` coplanar candidate/intersection pairs for certified embedded planes) and active-plane `coplanar_stack` in `ExactMeshBoolean` (still behind opt-in `LinearCoplanarPairs = false` default).

Environment: Linux x64, 2 cores, .NET 10.0 (`Release`), `DOTNET_TieredPGO=0`, command:
```bash
DOTNET_TieredPGO=0 dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --rings 61,121,241,481,961 --reps 3 --legacy-961
```

### Case S (shift of 2 ulps)

| ring | reps | linear | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 61 | 3 | yes | 257 | 142 | x0.55 | - | 78 | 18 -> 19 | 48 | 6128 -> 376 | 2470 -> 374 | OK (77BF5C99573E) |
| 121 | 3 | yes | 312 | 154 | x0.49 | x1.09 | 108 | 18 -> 19 | 52 | 23048 -> 736 | 8530 -> 734 | OK (B4653D3BB31D) |
| 241 | 3 | yes | 1091 | 264 | x0.24 | x1.71 | 153 | 71 -> 40 | 112 | 89288 -> 1456 | 31450 -> 1454 | OK (283352E8DD8F) |
| 481 | 3 | yes | 3734 | 604 | x0.16 | x2.29 | 319 | 290 -> 77 | 301 | 351368 -> 2896 | 120490 -> 2894 | OK (CC1C01BF3502) |
| 961 | 1 | yes | 13557 | 1515 | x0.11 | x2.51 | 791 | 1196 -> 196 | 782 | 1393928 -> 5776 | 471370 -> 5774 | OK (AEF95B55A3CA) |

### Case R (shift of 0.25)

| ring | reps | linear | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 61 | 3 | yes | 44 | 25 | x0.56 | - | 19 | 0 -> 8 | 4 | 5464 -> 352 | 2018 -> 350 | OK (4BD0FD7327D3) |
| 121 | 3 | yes | 144 | 60 | x0.42 | x2.45 | 50 | 15 -> 10 | 16 | 20376 -> 688 | 6626 -> 686 | OK (8189F8992529) |
| 241 | 3 | yes | 496 | 140 | x0.28 | x2.34 | 118 | 60 -> 32 | 26 | 77856 -> 1352 | 23614 -> 1350 | OK (E459090016F3) |
| 481 | 3 | yes | 1756 | 319 | x0.18 | x2.27 | 275 | 268 -> 71 | 69 | 306336 -> 2680 | 88870 -> 2678 | OK (8BA3094ADC3C) |
| 961 | 1 | yes | 6858 | 820 | x0.12 | x2.57 | 701 | 1047 -> 177 | 212 | 1210632 -> 5344 | 344354 -> 5342 | OK (73BBCE6B5297) |

### Crossing spheres (non-coplanar fallback overhead)

| n | triangles | reps | linear | legacy ms | stage5 ms | ratio | arr+cls (leg -> s5) | pairs ms (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 30 | 20184 | 3 | no | 97 | 103 | x1.06 | 49 -> 47 | 13 -> 16 | OK (84BA1A620BBB) |
| 60 | 83544 | 3 | no | 308 | 334 | x1.09 | 170 -> 171 | 50 -> 65 | OK (71875AD8F93C) |
| 120 | 339864 | 3 | no | 1237 | 1292 | x1.04 | 621 -> 668 | 211 -> 245 | OK (5ABE71657CFC) |

At `ring = 961`, candidate pairs drop **241×** on Case S (`1,393,928 -> 5,776`) and **227×** on Case R (`1,210,632 -> 5,344`), cutting total boolean wall time **9.0×** on Case S (`13,557 -> 1,515 ms`) and **8.4×** on Case R (`6,858 -> 820 ms`) with 100 % bit-identical full 256-bit SHA-256 hashes on every row.

