# Stage5CoplanarBenchmark

Order-balanced A/B benchmark for Stage 5 (`4B-1`, [`docs/design/COPLANAR_REGION_CLIPPING.md`](../../docs/design/COPLANAR_REGION_CLIPPING.md) §10, #1630).

Compares `ExactMeshBoolean` with `ArrangementLinearCoplanarPairs = false` (legacy) vs. `ArrangementLinearCoplanarPairs = true` (Stage 5, both with `RegionClipping = true`) across:

- **Case S (2 ulp shift)** and **Case R (0.25 shift)**: unions of two procedural cylinders with coplanar circular caps (`ring = 61, 121, 241, 481, 961`, where each cap is a radial fan of `ring` triangles).
- **Crossing spheres (`n = 30, 60, 120`)**: non-coplanar fallback overhead check on curved meshes (`20,184` to `339,864` triangles) with no coplanar regions (`UsedLinearCoplanarPairs = false`, exercising the Step 2 flat-edge scan before falling back to legacy pair search).
- **Many meshes on one plane (`K × K` touching `FineBox(n = 3)` + 1 slab, `Union`, `K = 4, 16, 22`)**: stresses planes carrying up to `485` certified meshes (`z = 1` plus `2K − 2` touching side planes).
- **Disjoint sheets (`2,048` 4-triangle planar sheets on distinct planes, serial, `SelfIntersections = true`, 0 candidate pairs)**: stresses per-plane memory scaling (`GC.GetAllocatedBytesForCurrentThread`).

Every A/B row compares the full 256-bit (64-hex) SHA-256 hash of the resulting `DMesh3` across **all repetitions** of both legacy and Stage 5 (vertex IDs, coordinates, triangle IDs, and corner indices; 12-hex prefix printed in the table), validates `--reps >= 1` up front, records `UsedLinearCoplanarPairs` (`linear` column), and reports median timings after 2 warmups each (with `--reps` capped to 1 at `ring >= 961`, logged per row in the `reps` column).

## Usage

```bash
# Full run (Case S, Case R rings 61..961 with legacy 961 enabled, crossing spheres, K x K grid, and 2,048 disjoint sheets)
dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --rings 61,121,241,481,961 --reps 3 --legacy-961

# Individual sections
dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --spheres-only --reps 5
dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --grid-only --grid 4,16,22 --reps 3
dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --sheets-only --sheets 2048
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

Scope in Commit 3: adds Passes 2A–2C on active coplanar planes (eliminating cross-mesh `O(n²)` coplanar candidate/intersection pairs for certified embedded planes), active-plane `coplanar_stack` in `ExactMeshBoolean` with conservative grid-box / `TriangleBoxTree` culling, and sparse per-plane storage replacing all dense `[nM, nP]` arrays (still behind opt-in `LinearCoplanarPairs = false` default).

Environment: Linux x64, 2 cores, .NET 10.0 (`Release`), `DOTNET_TieredPGO=0`, command:
```bash
DOTNET_TieredPGO=0 dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- --rings 61,121,241,481,961 --reps 3 --legacy-961
```

### Case S (shift of 2 ulps)

| ring | reps | linear | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 61 | 3 | yes | 195 | 126 | x0.65 | - | 75 | 14 -> 15 | 38 | 6128 -> 376 | 2470 -> 374 | OK (77BF5C99573E) |
| 121 | 3 | yes | 296 | 124 | x0.42 | x0.99 | 76 | 18 -> 12 | 49 | 23048 -> 736 | 8530 -> 734 | OK (B4653D3BB31D) |
| 241 | 3 | yes | 1007 | 294 | x0.29 | x2.36 | 177 | 64 -> 40 | 110 | 89288 -> 1456 | 31450 -> 1454 | OK (283352E8DD8F) |
| 481 | 3 | yes | 3675 | 640 | x0.17 | x2.17 | 330 | 299 -> 75 | 315 | 351368 -> 2896 | 120490 -> 2894 | OK (CC1C01BF3502) |
| 961 | 1 | yes | 14243 | 1527 | x0.11 | x2.39 | 775 | 1151 -> 187 | 807 | 1393928 -> 5776 | 471370 -> 5774 | OK (AEF95B55A3CA) |

### Case R (shift of 0.25)

| ring | reps | linear | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 61 | 3 | yes | 44 | 29 | x0.65 | - | 24 | 4 -> 8 | 5 | 5464 -> 352 | 2018 -> 350 | OK (4BD0FD7327D3) |
| 121 | 3 | yes | 142 | 58 | x0.41 | x2.02 | 52 | 16 -> 12 | 18 | 20376 -> 688 | 6626 -> 686 | OK (8189F8992529) |
| 241 | 3 | yes | 488 | 156 | x0.32 | x2.68 | 142 | 64 -> 32 | 20 | 77856 -> 1352 | 23614 -> 1350 | OK (E459090016F3) |
| 481 | 3 | yes | 1720 | 296 | x0.17 | x1.90 | 253 | 247 -> 60 | 66 | 306336 -> 2680 | 88870 -> 2678 | OK (8BA3094ADC3C) |
| 961 | 1 | yes | 6687 | 782 | x0.12 | x2.64 | 656 | 1066 -> 155 | 224 | 1210632 -> 5344 | 344354 -> 5342 | OK (73BBCE6B5297) |

### Crossing spheres (non-coplanar fallback overhead)

| n | triangles | reps | linear | legacy ms | stage5 ms | ratio | arr+cls (leg -> s5) | pairs ms (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 30 | 20184 | 3 | no | 98 | 89 | x0.91 | 40 -> 48 | 12 -> 16 | OK (84BA1A620BBB) |
| 60 | 83544 | 3 | no | 305 | 326 | x1.07 | 159 -> 164 | 50 -> 58 | OK (71875AD8F93C) |
| 120 | 339864 | 3 | no | 1270 | 1237 | x0.97 | 609 -> 630 | 207 -> 238 | OK (5ABE71657CFC) |

### Many meshes on one plane (`K × K` touching `FineBox(n = 3)` + 1 slab, `Union`)

| K | meshes | reps | linear | legacy ms | stage5 ms | ratio | pairs (leg -> s5) | intersect (leg -> s5) | stacks ms (leg -> s5) | sha256 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 4 | 17 | 3 | yes | 31 | 81 | x2.60 | 6 -> 39 | 12 -> 25 | 2.4 -> 0.0 | OK (7D182BF26820) |
| 16 | 257 | 3 | yes | 642 | 1505 | x2.34 | 92 -> 736 | 315 -> 613 | 40.1 -> 48.1 | OK (6A2A7061F725) |
| 22 | 485 | 3 | yes | 1223 | 2904 | x2.37 | 197 -> 1394 | 615 -> 1199 | 98.8 -> 72.1 | OK (1633F925B85F) |

Before the `#2133` review fixes (`1c778ce4`, single-run `Stage5Diag`, same machine, `DOTNET_TieredPGO=0`), `classification.stacks` scanned all certified meshes on active planes without a box filter (`173 ms` at `K = 16`, `577 ms` at `K = 22`; total `1,776 ms` / `3,583 ms`). Adding `CertifiedGridBoxes` / `CertifiedGridTree` in `QueryActiveCoplanarPartners` and `certInputTree` in Passes 2A/2C drops `stacks` by **3.6× at `K = 16`** (`173 -> 48.1 ms`) and **8.0× at `K = 22`** (`577 -> 72.1 ms`, faster than legacy `98.8 ms`).

The remaining gap on the `K × K` grid splits into two parts:
1. **`intersections.pairs` (`736 ms` at `K = 16`, `1,394 ms` at `K = 22` vs. legacy `92 / 197 ms`):** predates Commit 3 — `master` (Commit 2 `de8e554c`) is already `1,005 ms` at `K = 16` and `1,467 ms` at `K = 22` due to serial Step 4 certification/`TryBuild` across all `6 × (K² + 1)` 18-triangle faces plus serial `walkPlanePlane` walks on touching box faces.
2. **`intersections.intersect` (`613 ms` at `K = 16`, `1,199 ms` at `K = 22` vs. legacy `315 / 615 ms`):** **new in Commit 3** — Passes 2A–2C run serially across all `2K + 1` active planes vs. legacy's parallel `intersect()`. Fine while the flag defaults to `false`, but both this serial active-plane pass cost and the small-face certification overhead must be addressed before the Commit 4 default flip.

### Disjoint sheets (serial, `SelfIntersections = true`, 0 candidate pairs)

| sheets | linear | legacy MiB | master (Commit 2) MiB | Commit 3 before fix MiB | Commit 3 sparse MiB | legacy ms | stage5 ms |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 2048 | yes | 8.08 | 116.65 | 304.69 | **27.72** | 20.4 | 96.8 |

Replacing all four dense `[nM, nP]` arrays (`planeMeshTris`, `planeEmbedded`, `planeIndex`, `planeMeshBox`) with sparse per-plane `PlaneMeshEntry` lists, retaining `ActivePlaneState` only for active planes, and skipping `CoplanarRegionIndex.TryBuild` / proxy BVH construction for isolated single-plane certified meshes cuts 2,048-sheet allocations **11.0× vs. pre-fix `#2133`** (`304.69 -> 27.72 MiB`) and **4.2× vs. `master`** (`116.65 -> 27.72 MiB`).

At `ring = 961`, candidate pairs drop **241×** on Case S (`1,393,928 -> 5,776`) and **227×** on Case R (`1,210,632 -> 5,344`), cutting total boolean wall time **9.3×** on Case S (`14,243 -> 1,527 ms`) and **8.6×** on Case R (`6,687 -> 782 ms`) with 100 % bit-identical full 256-bit SHA-256 hashes across all repetitions on every row.
