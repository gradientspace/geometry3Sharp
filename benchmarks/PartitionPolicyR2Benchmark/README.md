# PartitionPolicyR2Benchmark (`ExactMeshPartition` Policy R2, #2078)

Measured before/after benchmark and phase breakdown for `ExactMeshPartition` Stage 2 Policy R2 (#2078): rounding phase reporting in `PhaseMilliseconds` (`stage1`, `audit`, `policy_r2`, `absorption`), candidate/cap reporting in `Counts` (`partition_r2_candidates`, `partition_r2_work_cap_hits`), single-query per-vertex `TriangleBoxTree` reuse + AABB pre-check + `TriangleTriangleFilter.IntersectsBeyondShared` + exact `shared = 3` lower-bound floor, and optional deterministic counted work cap `MaxRoundingCandidatesPerVertex`.

## Command

```bash
dotnet build benchmarks/PartitionPolicyR2Benchmark/PartitionPolicyR2Benchmark.csproj -c Release -m:1
dotnet run --project benchmarks/PartitionPolicyR2Benchmark/PartitionPolicyR2Benchmark.csproj -c Release --no-build -- 5
```

Each case runs 1 warm-up followed by `reps` runs (default `5`), reporting median total wall time, median rounding phase timings from `PhaseMilliseconds`, R2 candidate & cap counts from `Counts`, `RoundingClean`, `SharedThreeWitnesses.Count`, and a bit-exact 64-bit FNV-1a hash over all complex vertex `DoubleToInt64Bits` coordinates and triangle indices (asserting `a593c76c24fe8217` on the #2078 reproducer).

## Upper-Bound & Candidate Profile (Before, `origin/master` `8199934c`)

Measured on the 3-box UTM slab reproducer (`off = (500000, 5712043.5, 100)`, 54 vertices, 156 triangles, `SafeRounding = true`, `.NET 10.0` Release, 4-core shared cloud VM):

- **Total warm median before:** `225.3 ms` (4 warm runs: `210.8`, `225.3`, `240.2`, `239.2 ms`; `SafeRounding = false`: `8.1 ms`).
- **Upper-bound check:** With `policy_r2` reduced to `0 ms`, arrangement + classification (`~4 ms`) + `stage1` (`4 ms`) + `audit` (`1–12 ms`) + `absorption` (`0–1 ms`) leave `~10–20 ms`, confirming Policy R2 was `> 90%` of total runtime.
- **Per-candidate breakdown (`1,528` candidates, `5` defect vertices, `554,325` pair tests):**
  - `369,308 / 554,325` (`66.6%`) pairs had disjoint triangle AABBs yet still executed exact `ExactTriangleIntersection.IsDegenerate` + `IntersectsBeyondShared`.
  - `154,179 / 554,325` (`27.8%`) remaining pairs were settled by `TriangleTriangleFilter.BeyondShared` without entering the slow exact 3D stage.
  - Only `30,838 / 554,325` (`5.6%`) required the exact 3D fallback.
  - `3` of the `5` defect vertices had `curDef == 1 == defectFloor` (unmovable `shared = 3` face), and the `1` vertex that improved (`5 -> 1` on the very first direction at `sIdx = 0`) still ran all remaining `14` power-of-two scales (`381` wasted candidates) because `bestDef = 1 != 0`.

## Before / After (`2026-12-01`, `.NET 10.0`, Release, shared cloud VM, `reps = 5`)

| case | before total ms | before r2_cand | after total ms | stage1 | audit | policy_r2 | absorb | after r2_cand | caps | clean | w3 | hash (bit-exact) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---|
| `utm_3box_safe (default)` | 225.3 | 1,528 | **24.0** (`9.4×`) | 4 | 1 | **4** | 1 | **383** (`4.0×`) | 0 | no | 1 | `a593c76c24fe8217` |
| `utm_3box_safe (cap=104)` | — | — | **15.5** | 3 | 1 | **3** | 1 | **105** | 1 | no | 1 | `a593c76c24fe8217` |
| `utm_3box_unsafe` | 8.1 | 0 | 7.1 | 0 | 1 | 0 | 0 | 0 | 0 | no | 0 | `2a9c4b50cf4b00b4` |
| `utm_4spheres_safe (default)` | — | — | 247.4 | 53 | 21 | 0 | 0 | 0 | 0 | yes | 0 | `05ee59135d49c651` |

## Reading

- **Bit-identity:** `utm_3box_safe (default)` produces the exact same complex bit-for-bit (`a593c76c24fe8217`) as `origin/master` `8199934c`, with `policy_r2` dropping from `~210 ms` to **`4 ms`** (`~52×` speedup on Policy R2, `9.4×` total speedup) and evaluated candidates dropping from `1,528` to **`383`** (`<= 26 * 5 * 4 = 520`).
- **Counted work cap:** Setting `MaxRoundingCandidatesPerVertex = 104` (4 scales × 26 directions) deterministically caps the single remaining unfixable defect vertex (`1` cap hit, `105` total candidates, `15.5 ms` total) while keeping the same bit-exact result (`a593c76c24fe8217`).
