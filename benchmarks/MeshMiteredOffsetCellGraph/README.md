# MeshMiteredOffsetCellGraph (#2040)

The exact boolean of `MeshMiteredOffset` classifies its arrangement with the patch-level cell graph (`ExactMeshBoolean` Stage 3A, [BooleanCellGraph](../BooleanCellGraph/README.md)) from 2 meshes and 64 patches on (the boolean's own default is 3 meshes, chosen only so that binary booleans stay untouched at no cost, [EXACT_MESH_PARTITION.md](../../docs/design/EXACT_MESH_PARTITION.md) 2.2; the cell graph's winding numbers are the per-patch rays' bit for bit, 2.2 "bit-identity contract"). The offset's boolean always has two meshes (the input and the union of its polyhedra) and thousands of patches even for a box, so the per-patch rays were half of the time on a smooth non-convex solid.

## Command

```bash
dotnet build benchmarks/MeshMiteredOffsetCellGraph/MeshMiteredOffsetCellGraph.csproj -c Release
dotnet run --project benchmarks/MeshMiteredOffsetCellGraph -c Release --no-build -- 5
```

Per case: one warm-up, then paired rounds (reps given for the small cases, 1 for the large ones) of the general path (the convex fast path of #1806 off) with the cell graph off (`CellGraphMinMeshes = int.MaxValue`, the per-patch rays) and on (the default); the median of each, and a bit-identical FNV-1a hash over the result's vertex coordinates and triangles is asserted (the exit code is 1 otherwise).

## Measured (net10.0, Release, 4 CPUs, shared cloud VM)

| case | patches | result tris | off ms | on ms | speedup | identical |
|---|---:|---:|---:|---:|---:|---|
| box Inward d0.1 | 320 | 12 | 29.1 | 29.1 | 1.00x | yes |
| box Outward d0.1 | 1135 | 228 | 45.4 | 39.1 | 1.16x | yes |
| sphere ev3 Inward d0.1 | 7026 | 212 | 329.3 | 303.3 | 1.09x | yes |
| sphere ev4 Inward d0.1 | 7863 | 428 | 392.3 | 331.6 | 1.18x | yes |
| sphere ev8 Inward d0.1 | 65248 | 3390 | 4087.5 | 3079.9 | 1.33x | yes |
| sphere ev12 Inward d0.1 | 182824 | 9102 | 10518.4 | 8086.5 | 1.30x | yes |
| sphere ev16 Inward d0.1 | 363782 | 17436 | 23975.0 | 17272.1 | 1.39x | yes |

The sphere is `Sphere3Generator_NormalizedCube` with `EdgeVertices` ev, radius 1. The box is the smallest case above the 64-patch gate (320 patches, no change). The gain comes from the classification (ev16, d 0.1: 12.3 s to 5.0 s, the winding numbers 9.3 s to 2.3 s); the intersections, merge and triangulation, 2 / 3 of what remains, are unchanged. The case that motivated it, the cube sphere at 16 edge vertices, stays at 17 s: the arrangement itself (1.4 million pieces, about 800 per input vertex) is the next cost, see #2040.
