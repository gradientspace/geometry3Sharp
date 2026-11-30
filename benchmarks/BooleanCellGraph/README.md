# BooleanCellGraph (`4A-1` Patch-Level Cell-Graph DFS)

Committed benchmark and large-scale differential verifier for Stage 3A (`4A-1`, [EXACT_MESH_PARTITION.md](../../docs/design/EXACT_MESH_PARTITION.md) §2): patch-level cell-graph DFS with connected-chain curve deduplication and filtered degree-4 `Orient3d` fast path inside `ExactMeshBoolean`.

## Command

```bash
dotnet build benchmarks/BooleanCellGraph/BooleanCellGraph.csproj -c Release -m:1
dotnet run --project benchmarks/BooleanCellGraph/BooleanCellGraph.csproj -c Release --no-build -- 12,24,48,96,192 3
```

Each case runs 1 warm-up followed by `reps` paired rounds (`reps = 3` for `12..48`, `1` for `96..192`) of `4A-1` OFF (`CellGraphMinMeshes = int.MaxValue`) vs `4A-1` ON (default thresholds `CellGraphMinMeshes = 3`, `CellGraphMinPatches = 64`), and asserts bit-identical FNV-1a 64-bit hashes over all output vertex coordinates (`DoubleToInt64Bits`) and triangle tuples.

## Measured Results (`2026-11-30`, `.NET 10.0`, Release, shared cloud VM)

| case | pieces | patches | cells | anchors | winding OFF | winding ON | winding speedup | total OFF | total ON | total speedup | chain / fast1 / fast2 / fallback | hash (bit-exact) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---|
| `dense104_12` | 8,588 | 185 | 78 | 1 | 13.3 ms | 5.0 ms | 2.65× | 208.0 ms | 195.4 ms | 1.06× | 1,490 / 159 / 0 / 0 | `610c694678039935` |
| `dense104_24` | 23,424 | 729 | 275 | 1 | 70.3 ms | 13.1 ms | 5.36× | 432.1 ms | 333.6 ms | 1.30× | 4,363 / 680 / 0 / 0 | `6ed4f304d5580a76` |
| `dense104_48` | 82,268 | 4,904 | 1,701 | 1 | 364.8 ms | 36.9 ms | 9.90× | 1,077.5 ms | 759.1 ms | 1.42× | 15,859 / 4,801 / 0 / 0 | `261d03a18e190f1a` |
| `dense104_96` | 272,892 | 27,322 | 9,238 | 1 | 2,766.7 ms | 157.1 ms | 17.61× | 5,087.9 ms | 2,554.5 ms | 1.99× | 50,050 / 27,119 / 0 / 0 | `eb2a11ab504d33e5` |
| `dense104_192` | 861,508 | 119,598 | 40,125 | 1 | 15,233.9 ms | 641.1 ms | 23.76× | 22,300.1 ms | 8,062.3 ms | 2.77× | 146,553 / 119,203 / 0 / 0 | `8418c2e5f56d3892` |

## Reading

- **Exactness:** Every size from 12 to 192 balls (up to 861,508 arrangement pieces and 40,125 cells) matches per-patch exact ray casting **bit-for-bit** (`0` mismatches).
- **Winding speedup:** Exact anchor rays drop from `119,598` to `1` on `dense104_192`; connected-chain curve deduplication reuses `146,553` degree-4 edges and Fast Case 1 (`1` filtered `Orient3d`) resolves all `119,203` chain heads with `0` `BigInteger` `radial_order` fallbacks, cutting `classification.winding` from `15,233.9 ms` to `641.1 ms` (**`23.76×`**) and total boolean wall time from `22,300.1 ms` to `8,062.3 ms` (**`2.77×`**).
- **Binary booleans (`nm == 2`):** Default `CellGraphMinMeshes = 3` short-circuits on the first integer check (`0%` overhead on binary booleans).
- **Unit-test timing (`24`-ball differential test):** `ExactBooleanCellGraphSlowTests.Dense104_24Balls_CellGraphMatchesPerPatchBitForBit` (tagged `[Trait("Category", "Slow")]`) runs both ON and OFF in `~2 s` total on Release (`net10.0`).
