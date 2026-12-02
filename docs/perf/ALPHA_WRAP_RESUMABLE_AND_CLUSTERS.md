# Alpha Wrap: Resumable Carving (Priority 3b) and Per-Cluster Wrapping (Priority 5) — No-Go Report

Measured on `origin/master` (`1623f0ab`, includes `#2089` `AlphaSizeField` BVH), `net10.0` Release, 2-core Linux x64, 2026-12-02 (Berlin). Zero library code modified; procedural inputs only (no mesh files). Both items are **No-Go** (owner-confirmed 2026-12-02).

---

## 1. Priority 3b — Resumable Carving in `MeshTetrahedralization.RefineAlpha` (No-Go)

### 1.1 Question & Gate
In `MeshTetrahedralization.RefineAlpha` (`MaxSurfaceDeviation > 0`), pass 0 runs a uniform `MeshAlphaWrap` (`W0`) and pass 1 (`W1`) / pass 2 (`W2`) re-wrap from scratch with a monotonically tighter `AlphaSizeField` at the same `UsedOffset`. After `#2089` accelerated `AlphaSizeField.At` via BVH, does the remaining `Delaunay3` re-insertion share clear the **> 10%** bar on both small and large (`10x–100x` vertices) inputs?

### 1.2 Small-Input Measurement (`V0 = 1.3k–3.4k`, median of 3 warm runs)

Settings: `RelativeAlpha = 40`, `RelativeOffset = 600` (matching [TET_MESHING.md §17.13](../design/TET_MESHING.md)), plus `Gear24@60` (`60 / 900`). Command (scratch harness against `bin/Release/net10.0/geometry3Sharp.dll`):
```bash
dotnet run -c Release --project <scratch>/AlphaWrapProbes/AlphaWrapProbes.csproj -- 3b
```

Columns: `At1` = exact time in `AlphaSizeField.At` during `W1`; `D1 = W1 - At1` = non-field (`Delaunay3` + oracle + pinches/manifold/extract) share of `W1`; `D1r/Tot1 = D1 * (V0/V1) / Tot1` (strict re-insertion upper bound); `F1r/Tot1 = W1 * (V0/V1) / Tot1` (full resumable upper bound including `At1` skipped on already-carved `W0` gates); `D2r/Tot2` and `F2r/Tot2` analogously for `LocalAlphaPasses = 2`.

| Case | Tol | `W0` ms (`V0`) | `W1` ms (`V1`) | `At1` ms | `D1` ms | `Tot1` ms | `W1/Tot1` | **`D1r/Tot1`** | `F1r/Tot1` | `Tot2` ms | **`D2r/Tot2`** | `F2r/Tot2` |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `LShape` | `d/150` | 135 (1664) | 167 (1697) | 5.1 | 162 | 518 | 32.3% | **30.7%** | 31.7% | 640 | **37.3%** | 38.7% |
| `LShape` | `d/250` | 77 (1664) | 103 (1765) | 9.4 | 94 | 558 | 18.5% | **15.9%** | 17.5% | 652 | **29.3%** | 31.8% |
| `Slot` | `d/150` | 88 (1985) | 102 (2135) | 12.0 | 90 | 632 | 16.1% | **13.2%** | 15.0% | 757 | **22.9%** | 26.3% |
| `Slot` | `d/250` | 81 (1985) | 128 (2321) | 21.1 | 107 | 700 | 18.3% | **13.1%** | 15.6% | 852 | **23.8%** | 28.3% |
| `VNotch` | `d/150` | 77 (1919) | 96 (2011) | 8.5 | 87 | 594 | 16.2% | **14.1%** | 15.4% | 807 | **21.2%** | 23.4% |
| `VNotch` | `d/250` | 102 (1919) | 117 (2119) | 13.9 | 103 | 705 | 16.6% | **13.3%** | 15.1% | 819 | **23.0%** | 26.1% |
| `Gear12` | `d/150` | 86 (1274) | 110 (1348) | 22.6 | 88 | 376 | 29.4% | **22.1%** | 27.8% | 543 | **31.2%** | 39.9% |
| `Gear12` | `d/250` | 79 (1274) | 184 (1806) | 60.6 | 124 | 519 | 35.5% | **16.8%** | 25.1% | 899 | **24.0%** | 36.0% |
| `Comb` | `d/150` | 92 (1654) | 140 (1887) | 26.3 | 114 | 461 | 30.4% | **21.6%** | 26.6% | 789 | **27.4%** | 34.6% |
| `Comb` | `d/250` | 108 (1654) | 224 (2409) | 58.6 | 165 | 668 | 33.5% | **17.0%** | 23.0% | 1047 | **27.1%** | 36.9% |
| `TwoBox` | `d/150` | 100 (1844) | 172 (2202) | 57.6 | 115 | 780 | 22.1% | **12.3%** | 18.5% | 1091 | **20.3%** | 29.4% |
| `TwoBox` | `d/250` | 97 (1844) | 188 (2392) | 61.4 | 127 | 902 | 20.8% | **10.8%** | 16.1% | 1149 | **19.9%** | 29.2% |
| `Gear24@60` | `d/250` | 212 (3420) | 432 (4521) | 127.5 | 305 | 1340 | 32.3% | **17.2%** | 24.4% | 1906 | **27.8%** | 39.8% |

Summary (12 standard small cases): 1-pass `D1r/Tot1` median **15.9%** (`10.8%–30.7%`), `F1r/Tot1` median **18.5%**; 2-pass `D2r/Tot2` median **24.0%** (`19.9%–37.3%`). Before `#2089`, `W1` was `172–354 ms` (e.g., `Gear12 d/250` `336 -> 184 ms`, `TwoBox d/250` `351 -> 188 ms`), so `#2089` cut `W1` by ~35–48% with zero output change.

### 1.3 Large-Input Scaling (`10x–92x` vertices, absolute times)

Settings: 15:1 `RelativeOffset / RelativeAlpha`, `MaxSurfaceDeviation = diag / (3.75 * RelativeAlpha)`, 1 warm run per case (`local_alpha_retry = 0` on all 8 rows). `Ins1` = `w1.PhaseMilliseconds["wrap.insert"]`.
```bash
dotnet run -c Release --project <scratch>/AlphaWrapProbes/AlphaWrapProbes.csproj -- 3b-large
```

| Case | Scale vs `1.6k` | `V0` | `V1` | `W0` (s) | `W1` (s) | `At1` (s) | `Ins1` (s) | `D1` (s) | **`Tot1` (s)** | `W1/Tot1` | **`D1r/Tot1`** | `F1r/Tot1` | `Gain1` (s) | `Tot2` (s) | **`D2r/Tot2`** |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `LShape@120` | `8x` | 13,988 | 14,047 | 0.98 | 0.66 | 0.02 | 0.07 | 0.64 | **6.86** | 9.7% | **9.4%** | 9.6% | 0.64 | 7.30 | **15.2%** |
| `Gear24@120` | `8x` | 13,031 | 13,603 | 0.80 | 0.97 | 0.18 | 0.06 | 0.79 | **5.53** | 17.6% | **13.8%** | 16.9% | 0.76 | 6.79 | **23.3%** |
| `Comb@120` | `8x` | 12,934 | 13,294 | 0.61 | 0.66 | 0.05 | 0.05 | 0.61 | **5.14** | 12.9% | **11.5%** | 12.5% | 0.59 | 6.14 | **20.8%** |
| `TwoBox@120` | `9x` | 15,639 | 16,405 | 0.64 | 0.80 | 0.09 | 0.05 | 0.71 | **8.11** | 9.9% | **8.3%** | 9.4% | 0.68 | 9.07 | **15.5%** |
| `LShape@200` | `23x` | 38,811 | 38,860 | 1.25 | 1.36 | 0.04 | 0.12 | 1.32 | **23.84** | 5.7% | **5.5%** | 5.7% | 1.32 | 25.11 | **10.5%** |
| `Gear24@200` | `21x` | 34,743 | 35,208 | 2.00 | 2.56 | 0.35 | 0.12 | 2.21 | **18.34** | 14.0% | **11.9%** | 13.8% | 2.18 | 21.33 | **20.7%** |
| `LShape@300` | `52x` | 86,561 | 86,585 | 3.13 | 3.20 | 0.09 | 0.28 | 3.11 | **68.37** | 4.7% | **4.6%** | 4.7% | 3.11 | — | — |
| `LShape@400` | `92x` | 152,908 | 152,939 | 5.67 | 5.78 | 0.15 | 0.46 | 5.63 | **138.46** | 4.2% | **4.1%** | 4.2% | 5.63 | — | — |

The re-insertion share **shrinks monotonically** with input size: wrapping grows roughly linearly in surface vertices `O(V)`, while total `MeshTetrahedralization` time grows as `O(V^1.27)` (`120 -> 400`, driven by Stage-1 Delaunay refinement at `O(V^1.31)` — `84–95%` of total time — even though `Tets` itself grows as `O(V^1.01)`; tracked in issue `#2120`). Across the 8 large cases, 5 of 8 sit below 10% (median **8.9%** on default `LocalAlphaPasses = 1`), dropping to **4.1%** (`5.63 s` out of `138.46 s`, where `91.5%` is Stage-1 tet refinement) at `153k` vertices.

### 1.4 Short Design Note (Bit-Identity, Guarantees, and Why No-Go)

- **Not bit-identical to a fresh wrap:** In a fresh `W1`, `AlphaField` governs gate traversability from the initial bounding box onward, refining `AlphaField(f) < Phi(f) <= a0` facets immediately in heap order. Resuming from `W0`'s `Delaunay3` keeps `W0`'s uniform-`a0` Steiner points (and `refine_non_manifold` pinch points) before `AlphaField` is tightened, producing a different insertion order, triangulation, and local surface facets — an output change for `MeshTetrahedralization` when `MaxSurfaceDeviation > 0` (defaults `MaxSurfaceDeviation = 0` untouched).
- **Guarantees still hold on resume:** Keeping `W0`'s `dt`, `oracle`, `label[]`, `vertexDistance[]`, and fixed `offset = W0.UsedOffset` (already constant across `RefineAlpha` passes), installing `AlphaField <= a0` (clamped `>= AlphaFieldFloorOffsets * offset`), pushing every `(Inside c, Outside n)` facet with `Phi(c, i) > alpha_at(c, i)`, and running the existing pipeline (`refine_and_carve` -> `refine_non_manifold` -> `remove_pockets` -> `make_manifold` -> `extract` -> line-597 checks) preserves all three invariants:
  - *No contact & strict enclosure:* Every `Outside` cell from `W0` passed `!rule_intersection` and exact `!cell_touches_input` at margin `contact = 1e-6 * offset`; `remove_pockets` / `make_manifold` only flip `Outside -> Inside`. On resume, `insert_steiner` marks every new cavity cell `Inside` conservatively, and any new `Outside` cell must pass the same exact tests at the same `offset` and `contact`.
  - *Closed:* `extract()` emits the boundary of the finite `Inside` 3-chain inside `dt` (infinite cells `Outside`), which has zero boundary edges, checked by `Result.IsClosed()`.
  - *2-manifold:* `remove_pockets()` + `make_manifold()` run on the final labels (flipping `Outside -> Inside` only until every edge has `<= 2` surface facets and every vertex link is one disk), checked by `!MeshIterators.BowtieVertices(Result).Any()`.
- **Why No-Go:** Below the 10% bar on large inputs (median **8.9%**, down to **4.1%** at `153k` vertices) while paying Tier L complexity (output change, `Delaunay3` lifetime/fallback state management, bounds review, alpha-wrap mutation shards). `#2089` already captured the clean, bit-identical Tier M speedup.

---

## 2. Priority 5 — Per-Cluster Wrapping for `WrapTooCoarse` / `WrapPartNotKept` (No-Go)

### 2.1 Paper-Only Check
- **Portaneri et al. 2022** (*Alpha Wrapping with an Offset*, ACM TOG 41(4)): single global `alpha` and `offset`; small/far components are strictly enclosed as `alpha`-sized blobs, with no per-component or multi-frame wrapping.
- **Hu et al. 2018 / 2020** (*TetWild* / *fTetWild*, ACM TOG 37(4), 39(4)): global box-diagonal envelope (`b/1000`); spatially varying edge length is supported, per-component envelopes are not.
- **Cazals et al. 2005 / 2006** (*Conformal Alpha Shapes*) & **Dai, Wang & Yan 2024** (*Feature-preserving Shrink Wrapping with Adaptive Alpha*, CAGD 111:102321): address local scale variation via a spatially varying local `alpha` sizing field inside a single triangulation (which `MeshAlphaWrap.AlphaField` already supports), not per-cluster wrapping.
- **Malyshev, Zhidkov & Turlapov 2018** (*Adaptive mesh generation using shrink wrapping approach*): single 2:1-balanced adaptive octree.
- Per-cluster decomposition with an exact union check is already implemented in `geometry3Sharp` as `#1930` (`MeshRobustRepair.apply_clusters` / `MeshRobustRepairClusters.Split`).

### 2.2 Measured Procedural Incidence of `WrapTooCoarse` / `WrapPartNotKept`

Commands (on `origin/master` `1623f0ab`, testing both with `NoClusterRepair = true` and default `#1930` cluster repair):
```bash
dotnet run -c Release --project <scratch>/AlphaWrapProbes/AlphaWrapProbes.csproj -- 5
dotnet run -c Release --project <scratch>/AlphaWrapProbes/AlphaWrapProbes.csproj -- 5c
```

| Procedural Suite | Settings | Reached wrap (no `#1930`) | Raw `WrapTooCoarse` | Raw `WrapPartNotKept` | Rescued by `#1930` | Still failed (`WrapTooCoarse` / `WrapPartNotKept`) | `#1930` stop reason |
|---|---|---:|---:|---:|---:|---:|---|
| Suite A: 54 scenes ([ROBUST_REPAIR_SCALE_FREE_STUDY.md §3.1](../design/ROBUST_REPAIR_SCALE_FREE_STUDY.md)) | Default (`ExactResolve = true`) | 0 / 54 (0%) | 0 | 0 | 0 | **0 / 54 (0%)** | Never reaches wrap (`ExactResolve` / `ScaleDisparity` earlier) |
| Suite A: same 54 scenes | `ExactResolve = false` | 30 / 54 (55.6%) | 30 | 0 | 0 | **30 / 54 (55.6%)** | All 30 hit `DegenerateInScene` (`NotCleanReason` global `1e-12 * diag^2`, D3) |
| Suite B: 27 open-box / mixed-scale / `n=70` scenes | Default & `noER_s16` | 0 / 27 (0%) | 0 | 0 | 0 | **0 / 27 (0%)** | Closed directly in `MeshAutoRepair` |
| Suite C: 25 unrepairable dirty open multi-part & soup scenes | Default (`ExactResolve = true`) | 4 / 25 (16.0%) | 4 | 0 | 0 | **4 / 25 (16.0%)** | All 4 (`n4_d150`, `n8_d50`, `n8_d150`, `DirtySoup_n4_d120`) hit `WorkCap` (`MaxClusterWork = 262144` / `MaxClusterCountedWork = 600000`) |

### 2.3 Why No-Go
- `MeshRobustRepair` already runs `#1930` per-cluster repair automatically on `WrapTooCoarse` / `WrapPartNotKept` for 2–64 padded-box clusters.
- On extreme scale disparity (Suite A, `30/54` with `ExactResolve = false`), per-cluster wrapping cannot make `Apply()` return `true` because `NotCleanReason(union)` rejects triangles below `1e-12 * scene_diag^2` (`DegenerateInScene`, owner decision D3 in [ROBUST_REPAIR_SCALE_FREE.md](../design/ROBUST_REPAIR_SCALE_FREE.md)).
- The only residual gap under defaults (`4/25` in Suite C) is governed by `#1930`'s intentional 20 s work cap (`MaxClusterWork` / `MaxClusterCountedWork`, PR `#2007`), not a missing wrapper.
