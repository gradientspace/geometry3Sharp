# SolidBooleanBatchUnion

Committed benchmark for `SolidBooleanPipeline.BatchUnion` (`Off` vs. `Auto` vs. `ForceBatched`), replacing the scratch `Spike 4A-2-0` probe from `docs/plans/boolean-scaling-hygiene-and-batch-union.md`.

All 24 cases across 8 families are generated procedurally (no committed mesh files):

- **Dense packings (should route to `batched` when `N >= 24` and `meanDegree >= 11.0`):** `dense104_{48,96,144,192}`, `dense103_{48,96}`, `dense_boxes_{24,48,96,144}`, `dense_cyls_{24,48,96}`.
- **Small / sparse / adversarial cases (should stay `single-pass`):** `dense104_12` (`N < 24`), `dense104_24` (`deg = 8.33 < 11.0`), `helix_{96,192}`, `lattice_{64,125,216}`, `chain_boxes_{96,192}`, and `diag_rods_{64,144}` (thin diagonal rods whose axis-aligned boxes overlap heavily while their tight spheres + PCA-OBBs do not).

## How to reproduce

```bash
dotnet run --project benchmarks/SolidBooleanBatchUnion/SolidBooleanBatchUnion.csproj -c Release -m:1
```

Optional flags:

- `--filter=<substring>` — run only matching case names (e.g., `--filter=diag_rods`)
- `--no-force` — skip the `ForceBatched` column (only compare `Off` vs. `Auto`)
- `--verify` — compare `BatchUnion = Auto` with `Verification = None` vs. `ExactQuantities | TopologyPreservation` vs. `Strict` (`Standard | InputIntentGuard`) on dense batched cases (`_48` and `_96`)

## Measured results (2026-11-29, .NET 10.0.15, Linux x64, 2 logical cores)

Command:

```bash
dotnet run --project benchmarks/SolidBooleanBatchUnion/SolidBooleanBatchUnion.csproj -c Release -m:1
```

| Case | N | Off ms | Auto ms | Auto/Off | Force ms | Force/Off | Auto route | Off tris | Auto tris | Vol rel err | Clean |
|---|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---|
| dense104_12 | 12 | 359 | 332 | 0.93x | 320 | 0.89x | single (N<24) | 2562 | 2562 | 0.0E+000 | OK |
| dense104_24 | 24 | 708 | 648 | 0.91x | 522 | 0.74x | single (deg=8.33) | 3904 | 3904 | 0.0E+000 | OK |
| dense104_48 | 48 | 1647 | 780 | 0.47x | 755 | 0.46x | batched (deg=14.25) | 6452 | 6820 | 1.1E-015 | OK |
| dense104_96 | 96 | 4568 | 1621 | 0.35x | 1498 | 0.33x | batched (deg=23.31) | 10212 | 10974 | 1.9E-016 | OK |
| dense104_144 | 144 | 11283 | 2410 | 0.21x | 2483 | 0.22x | batched (deg=30.10) | 12722 | 14128 | 1.8E-015 | OK |
| dense104_192 | 192 | 20282 | 3310 | 0.16x | 3241 | 0.16x | batched (deg=33.95) | 15564 | 17722 | 2.2E-016 | OK |
| dense103_48 | 48 | 785 | 587 | 0.75x | 642 | 0.82x | batched (deg=12.42) | 6956 | 7466 | 0.0E+000 | OK |
| dense103_96 | 96 | 3079 | 1284 | 0.42x | 1229 | 0.40x | batched (deg=19.33) | 10708 | 11790 | 5.0E-016 | OK |
| helix_96 | 96 | 521 | 496 | 0.95x | 827 | 1.59x | single (deg=2.75) | 23998 | 23998 | 0.0E+000 | OK |
| helix_192 | 192 | 1064 | 989 | 0.93x | 1767 | 1.66x | single (deg=2.77) | 48084 | 48084 | 0.0E+000 | OK |
| lattice_64 | 64 | 391 | 423 | 1.08x | 554 | 1.42x | single (deg=4.50) | 16896 | 16896 | 0.0E+000 | OK |
| lattice_125 | 125 | 863 | 815 | 0.94x | 1230 | 1.42x | single (deg=4.80) | 33600 | 33600 | 0.0E+000 | OK |
| lattice_216 | 216 | 1576 | 1451 | 0.92x | 2486 | 1.58x | single (deg=5.00) | 58752 | 58752 | 0.0E+000 | OK |
| dense_boxes_24 | 24 | 776 | 377 | 0.49x | 392 | 0.51x | batched (deg=17.00) | 1652 | 1928 | 7.9E-016 | OK |
| dense_boxes_48 | 48 | 3678 | 808 | 0.22x | 803 | 0.22x | batched (deg=27.21) | 2612 | 3296 | 8.5E-016 | OK |
| dense_boxes_96 | 96 | 13502 | 1938 | 0.14x | 1908 | 0.14x | batched (deg=36.27) | 4376 | 5984 | 1.2E-015 | OK |
| dense_boxes_144 | 144 | 39808 | 2941 | 0.07x | 2996 | 0.08x | batched (deg=48.62) | 5286 | 7656 | 7.7E-010 | OK |
| chain_boxes_96 | 96 | 280 | 299 | 1.07x | 374 | 1.33x | single (deg=2.12) | 9340 | 9340 | 0.0E+000 | OK |
| chain_boxes_192 | 192 | 639 | 617 | 0.97x | 929 | 1.45x | single (deg=2.06) | 18750 | 18750 | 0.0E+000 | OK |
| dense_cyls_24 | 24 | 494 | 303 | 0.61x | 335 | 0.68x | batched (deg=14.83) | 2424 | 2956 | 3.1E-016 | OK |
| dense_cyls_48 | 48 | 1909 | 750 | 0.39x | 773 | 0.40x | batched (deg=23.17) | 4230 | 5178 | 6.5E-016 | OK |
| dense_cyls_96 | 96 | 7514 | 1599 | 0.21x | 1554 | 0.21x | batched (deg=33.27) | 6996 | 9380 | 1.3E-015 | OK |
| diag_rods_64 | 64 | 1649 | 1488 | 0.90x | 2466 | 1.49x | single (deg=5.53) | 7812 | 7812 | 0.0E+000 | OK |
| diag_rods_144 | 144 | 3793 | 3803 | 1.00x | 6836 | 1.80x | single (deg=5.08) | 15890 | 15890 | 0.0E+000 | OK |

Summary:

- **24 / 24 clean (`Failures: 0`)**, all volumes match single-pass to `< 1e-9` relative (`<= 7.7e-10`; `<= 1.8e-15` on 23/24 cases).
- **Dense packings:** `BatchUnion = Auto` speeds up `dense104_192` by **6.1×** (`20,282 → 3,310 ms`), `dense_cyls_96` by **4.7×** (`7,514 → 1,599 ms`), `dense_boxes_96` by **7.0×** (`13,502 → 1,938 ms`), and `dense_boxes_144` by **13.5×** (`39,808 → 2,941 ms`).
- **Adversarial sparse protection:** `ForceBatched` regresses `helix_192` (`1.66×`), `lattice_216` (`1.58×`), `chain_boxes_192` (`1.45×`), and `diag_rods_144` (`1.80×`), while `BatchUnion = Auto` keeps all 9 sparse/adversarial cases single-pass (`0.90×–1.08×`, identical meshes).
- **Margin to threshold `11.0`:**
  - Closest routed (`batched`) case: `dense103_48` at `12.4167` (**`+1.42`** above `11.0`), followed by `dense104_48` (`14.2500`, `+3.25`), `dense_cyls_24` (`14.8333`, `+3.83`), and `dense_boxes_24` (`17.0000`, `+6.00`).
  - Closest non-routed (`single`, `N >= 24`) case: `dense104_24` at `8.3333` (**`-2.67`** below `11.0`); closest adversarial sparse case: `diag_rods_64` at `5.5312` (**`-5.47`** below `11.0`), `diag_rods_144` at `5.0833` (**`-5.92`**), `lattice_216` at `5.0000` (**`-6.00`**).
- **Cross-TFM parity (`net10.0` vs. `netstandard2.0` vs. `net48`):**
  - `net10.0` (`.NETCoreApp,Version=v10.0` on `.NET 10.0.15`) vs. `netstandard2.0` (`.NETStandard,Version=v2.0` loaded on `.NET 8.0.34`): all 24 / 24 cases produced **bit-identical** `ComputeBatchUnionMeanDegree` IEEE-754 bit patterns, **identical** Morton order hashes, and **identical** `Auto` routes.
  - `net48` (`.NET Framework 4.8`): `tests/geometry3Sharp.Tests` builds for `net48` (`-p:TestNet48=true`) and runs `SolidBooleanPipelineTests.BatchUnion_Predictor_CrossTfmExactDegreesAndRoutes` on `windows-latest` in CI, verifying the exact route and degree margins on `.NET Framework 4.8` as well.

## Per-leaf and per-merge Verification overhead (`--verify`, median of 5 interleaved runs, 2026-11-29)

Under `BatchUnion`, `Verification = ExactQuantities` and `TopologyPreservation` check every leaf and every binary merge op (failing closed with `VerificationFailed` on any drift or topology mismatch at any level). Measured as the median of 5 interleaved runs (alternating mode order across rounds) on the 8 dense batched `_48` and `_96` cases with:

```bash
dotnet run --project benchmarks/SolidBooleanBatchUnion/SolidBooleanBatchUnion.csproj -c Release -m:1 -- --verify --filter=_48
dotnet run --project benchmarks/SolidBooleanBatchUnion/SolidBooleanBatchUnion.csproj -c Release -m:1 -- --verify --filter=_96
```

| Case | N | Auto None ms | Auto EQ+Topo ms | EQ+Topo overhead | Auto Strict ms | Strict overhead | Clean |
|---|---:|---:|---:|---:|---:|---:|---|
| dense104_48 | 48 | 747 | 815 | +9.1% | 1103 | +47.7% | OK |
| dense103_48 | 48 | 575 | 662 | +15.1% | 942 | +63.7% | OK |
| dense_boxes_48 | 48 | 817 | 856 | +4.7% | 994 | +21.7% | OK |
| dense_cyls_48 | 48 | 721 | 817 | +13.4% | 1008 | +39.9% | OK |
| dense104_96 | 96 | 1414 | 1593 | +12.7% | 2484 | +75.7% | OK |
| dense103_96 | 96 | 1256 | 1476 | +17.5% | 2315 | +84.3% | OK |
| dense_boxes_96 | 96 | 1991 | 2154 | +8.2% | 2547 | +28.0% | OK |
| dense_cyls_96 | 96 | 1586 | 1768 | +11.5% | 2382 | +50.2% | OK |
| **Sum of medians (8 dense cases)** | | **9,107** | **10,141** | **+11.4%** | **13,775** | **+51.3%** | **8/8 OK** |

Per-row `ExactQuantities | TopologyPreservation` median overhead ranges from `+4.7 %` (`dense_boxes_48`) to `+17.5 %` (`dense103_96`), with `+11.4 %` across the sum of medians; five of the eight dense rows exceed `+10 %` (`dense103_48` `+15.1 %`, `dense_cyls_48` `+13.4 %`, `dense104_96` `+12.7 %`, `dense103_96` `+17.5 %`, `dense_cyls_96` `+11.5 %`). All 8 cases stay batched with identical triangle counts across all three verification modes (`0` failures, `8/8` clean); per-leaf and per-merge checking stays on as decided so `Verification` checks every level of a batched tree.


