# BooleanCellGraph (`4A-1` Patch-Level Cell-Graph DFS)

Committed benchmark and large-scale differential verifier for Stage 3A (`4A-1`, [EXACT_MESH_PARTITION.md](../../docs/design/EXACT_MESH_PARTITION.md) §2): patch-level cell-graph DFS with connected-chain curve deduplication and filtered degree-4 `Orient3d` fast path inside `ExactMeshBoolean`.

## Command

```bash
dotnet build benchmarks/BooleanCellGraph/BooleanCellGraph.csproj -c Release -m:1
dotnet run --project benchmarks/BooleanCellGraph/BooleanCellGraph.csproj -c Release --no-build -- 12,24,48,96,192 3
```

Each case runs 1 warm-up followed by `reps` paired rounds (`reps = 3` for `12..48`, `1` for `96..192`, at least `5` for the two adverse rows) of `4A-1` OFF (`CellGraphMinMeshes = int.MaxValue`) vs `4A-1` ON (default thresholds `CellGraphMinMeshes = 3`, `CellGraphMinPatches = 64`), and asserts bit-identical FNV-1a 64-bit hashes over all output vertex coordinates (`DoubleToInt64Bits`) and triangle tuples.

## Measured Results (`2026-11-30`, `.NET 10.0`, Release, shared cloud VM)

| case | pieces | patches | cells | anchors | winding OFF | winding ON | winding speedup | total OFF | total ON | total speedup | chain / fast1 / fast2 / fallback | hash (bit-exact) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---|
| `dense104_12` | 8,588 | 185 | 78 | 1 | 13.3 ms | 5.0 ms | 2.65× | 208.0 ms | 195.4 ms | 1.06× | 1,490 / 159 / 0 / 0 | `610c694678039935` |
| `dense104_24` | 23,424 | 729 | 275 | 1 | 70.3 ms | 13.1 ms | 5.36× | 432.1 ms | 333.6 ms | 1.30× | 4,363 / 680 / 0 / 0 | `6ed4f304d5580a76` |
| `dense104_48` | 82,268 | 4,904 | 1,701 | 1 | 364.8 ms | 36.9 ms | 9.90× | 1,077.5 ms | 759.1 ms | 1.42× | 15,859 / 4,801 / 0 / 0 | `261d03a18e190f1a` |
| `dense104_96` | 272,892 | 27,322 | 9,238 | 1 | 2,766.7 ms | 157.1 ms | 17.61× | 5,087.9 ms | 2,554.5 ms | 1.99× | 50,050 / 27,119 / 0 / 0 | `eb2a11ab504d33e5` |
| `dense104_192` | 861,508 | 119,598 | 40,125 | 1 | 15,233.9 ms | 641.1 ms | 23.76× | 22,300.1 ms | 8,062.3 ms | 2.77× | 146,553 / 119,203 / 0 / 0 | `8418c2e5f56d3892` |

## Adverse inputs (review of PR #1964)

Two rows follow the dense rows: `disjoint_3x60` (3 meshes of 60 disjoint spheres each, 180 components, so 180 anchor rays: the cell graph saves no ray and only adds its own build) and `boxgrid_4x4` (16 face-sharing unit boxes, coplanar opposite stacks on every inner face). The first version cast the anchor rays one after another, while the per-patch path casts one ray per patch in parallel; the anchors are now cast in parallel too, one independent exact ray per component into its own slot (`cg_anchor_rays`), and the DFS that combines them stays serial.

Before (`13751e56`, serial anchors) and after (parallel anchors), the same job on the same 4-core cloud VM, `-- 12,24,48 11` (medians of 11 paired rounds), two rounds each:

| case | winding OFF | winding ON before | winding ON after | total ON / OFF before | total ON / OFF after |
|---|---:|---:|---:|---:|---:|
| `disjoint_3x60` | 2.0 / 2.1 ms | 7.7 / 6.8 ms | 3.3 / 3.8 ms | 1.18 / 1.14 | 1.07 / 1.08 |
| `boxgrid_4x4` | 0.8 / 1.1 ms | 0.3 / 0.4 ms | 0.4 / 0.4 ms | 0.99 / 0.89 | 0.92 / 1.02 |
| `dense104_48` | 161.4 / 158.2 ms | 19.9 / 19.2 ms | 18.8 / 19.1 ms | 0.71 / 0.66 | 0.66 / 0.70 |

On `disjoint_3x60` the cell graph still costs about 1.5 ms more than the per-patch path (its build: stack deltas, boundary edges, cells; about 2 % of the boolean); the rays themselves now cost what they cost before. The totals vary by about 5 ms between rounds on this VM.

## Reading

- **Exactness:** Every size from 12 to 192 balls (up to 861,508 arrangement pieces and 40,125 cells) matches per-patch exact ray casting **bit-for-bit** (`0` mismatches).
- **Winding speedup:** Exact anchor rays drop from `119,598` to `1` on `dense104_192`; connected-chain curve deduplication reuses `146,553` degree-4 edges and Fast Case 1 (`1` filtered `Orient3d`) resolves all `119,203` chain heads with `0` `BigInteger` `radial_order` fallbacks, cutting `classification.winding` from `15,233.9 ms` to `641.1 ms` (**`23.76×`**) and total boolean wall time from `22,300.1 ms` to `8,062.3 ms` (**`2.77×`**).
- **Binary booleans (`nm == 2`):** Default `CellGraphMinMeshes = 3` short-circuits on the first integer check (`0%` overhead on binary booleans).
- **Unit-test timing (`24`-ball differential test):** `ExactBooleanCellGraphSlowTests.Dense104_24Balls_CellGraphMatchesPerPatchBitForBit` runs both ON and OFF in about `1.2 s` on Release (`net10.0`), so it carries no `Slow` trait; it stays in its own class for the narrowed Stryker filters.
