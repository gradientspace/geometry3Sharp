# Stage5CoplanarBenchmark

Order-balanced A/B benchmark for Stage 5 (`4B-1`, [`docs/design/COPLANAR_REGION_CLIPPING.md`](../../docs/design/COPLANAR_REGION_CLIPPING.md) §10, #1630).

Compares `ExactMeshBoolean` with `ArrangementLinearCoplanarPairs = false` (legacy) vs. `ArrangementLinearCoplanarPairs = true` (Stage 5, both with `RegionClipping = true`) across:

- **Case S (2 ulp shift)** and **Case R (0.25 shift)**: unions of two procedural cylinders with coplanar circular caps (`ring = 61, 121, 241, 481, 961`, where each cap is a radial fan of `ring` triangles).
- **Crossing spheres (`n = 30, 60, 120`)**: zero-regression check on curved meshes (`20,184` to `339,864` triangles) with no coplanar regions.

Every pair checks SHA-256 bit-identity of the resulting `DMesh3` (vertex IDs, coordinates, triangle IDs, and corner indices) and reports median `TotalMs`, `ArrClassMs`, `PairsMs` (`intersections.pairs`), `RoundAsmMs`, `CandidatePairs`, and `IntersectingPairs` after 2 warmups each.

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

| ring | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | hash |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 61 | 358 | 400 | x1.12 | - | 266 | 21 -> 52 | 148 | 6128 -> 5776 | 2470 -> 2470 | OK (77BF5C99573E) |
| 121 | 542 | 532 | x0.98 | x1.33 | 474 | 36 -> 30 | 56 | 23048 -> 22336 | 8530 -> 8530 | OK (B4653D3BB31D) |
| 241 | 1829 | 1764 | x0.96 | x3.31 | 1605 | 158 -> 86 | 127 | 89288 -> 87856 | 31450 -> 31450 | OK (283352E8DD8F) |
| 481 | 6881 | 6344 | x0.92 | x3.60 | 5926 | 541 -> 131 | 410 | 351368 -> 348496 | 120490 -> 120490 | OK (CC1C01BF3502) |
| 961 | 14832 | 12888 | x0.87 | x2.03 | 12122 | 1238 -> 273 | 835 | 1393928 -> 1388176 | 471370 -> 471370 | OK (AEF95B55A3CA) |

### Case R (shift of 0.25)

| ring | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | hash |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 61 | 49 | 48 | x0.99 | - | 42 | 4 -> 8 | 5 | 5464 -> 4192 | 2018 -> 2018 | OK (4BD0FD7327D3) |
| 121 | 149 | 156 | x1.05 | x3.24 | 145 | 17 -> 17 | 11 | 20376 -> 15920 | 6626 -> 6626 | OK (8189F8992529) |
| 241 | 508 | 440 | x0.87 | x2.82 | 423 | 63 -> 35 | 24 | 77856 -> 61168 | 23614 -> 23614 | OK (E459090016F3) |
| 481 | 1855 | 1602 | x0.86 | x3.64 | 1547 | 261 -> 84 | 94 | 306336 -> 241488 | 88870 -> 88870 | OK (8BA3094ADC3C) |
| 961 | 6912 | 5772 | x0.84 | x3.60 | 5652 | 1061 -> 232 | 211 | 1210632 -> 955904 | 344354 -> 344354 | OK (73BBCE6B5297) |

### Crossing spheres (zero-regression check)

| n | triangles | legacy ms | stage5 ms | ratio | arr+cls (leg -> s5) | pairs ms (leg -> s5) | hash |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 30 | 20184 | 83 | 89 | x1.07 | 39 -> 52 | 12 -> 16 | OK (84BA1A620BBB) |
| 60 | 83544 | 285 | 292 | x1.02 | 152 -> 154 | 52 -> 59 | OK (71875AD8F93C) |
| 120 | 339864 | 1135 | 1223 | x1.08 | 595 -> 673 | 222 -> 281 | OK (5ABE71657CFC) |

On 5-rep standalone `--spheres-only --reps 5` runs of the same build, `n = 60` measured `313 -> 309 ms` (`x0.99`, `pairs 56 -> 64 ms`) and `n = 120` measured `1182 -> 1214 ms` (`x1.03`, `pairs 235 -> 247 ms`), compared with the initial unsized-`Dictionary<long, int>` Step 2 implementation (`arr+cls 91 -> 126 ms`, `151 -> 201 ms`, and `567 -> 674 ms` (`+107 ms`) for `n = 30, 60, 120`).
