# PointCloudSurfaceBenchmark

`PointCloudSurface` on a Fibonacci sphere of radius 1 with default options (`Parallel = true`, `CubeSize = Spacing / 2.5`). It reports, for the best of `--runs` runs:
- total and grid-phase time;
- grid nodes and winding-number evaluations;
- triangles;
- a hash of the mesh, so a change of the cost only can be shown to keep the output bit for bit.

The sphere is made with `Math.Sin` / `Math.Cos`, so the hashes hold for one platform and runtime only, and are not the pins of the tests (those use correctly rounded sine and cosine). The best total and the best grid time may come from different runs; the counts are those of the last run.

```bash
dotnet run --project benchmarks/PointCloudSurfaceBenchmark -c Release -- [--runs 3] [--serial] 1000 2000 4000 8000
```

## #1842: every grid node remembered (2026-11-29)

Marching cubes asks for each grid node up to four times. Before the change only the nodes in the winding-number band were remembered, so each node the wrap decides cost four nearest-point, `FindNearestTriangle` and `IsInside` queries. At n = 8000 that was 8.53M wrap evaluations, about 70 % of the time. The diagnosis, with counts, is in #1842. Now every node is remembered in a dense array. A node value is a pure function of the node, so the mesh is the same bit for bit.

Measured on the cloud reference machine (4 cores, Release, net10.0), best of 3, one job on the machine, both runs in the same session:

| n | before total / grid s | after total / grid s | grid nodes | triangles | mesh hash (before = after) |
|---|---|---|---|---|---|
| 1000 | 1.46 / 1.27 | 1.01 / 0.87 | 157k | 22.9k | `5BA74B5205123E50` |
| 2000 | 2.59 / 2.47 | 1.81 / 1.70 | 389k | 43.2k | `AF79A50D7ED707F8` |
| 4000 | 6.92 / 6.57 | 3.89 / 3.63 | 913k | 79.4k | `6B475CAA856D1C7F` |
| 8000 | **21.41** / 20.95 | **10.97** / 10.55 | 2.74M | 170.8k | `0CDE98A55BF6DF35` |

After the review fixes (`Volatile` instead of `Interlocked` reads, the fallback): 1.00, 1.72, 3.88 and 11.03 s, with the same hashes.

The winding-number evaluations differ by 1-2 % between runs, because two threads can evaluate the same node. The meshes do not differ.

**Memory.** The cache is 8 bytes per node of the run's grid, with a margin of one layer on each axis: 23 MB at n = 8000 (143^3 nodes). At the default `MaxGridNodes` of 20M it is about 162 MB for a cubic grid and up to 1.5 times that for a flat one. Above 2^27 nodes (a raised limit), or if the array cannot be allocated, only the band is remembered, as before. The old memo held the band nodes only, at about 50 bytes per `ConcurrentDictionary` entry: an estimate of 32 MB at n = 8000 (644k band nodes). For a grid with less than about 16 % of its nodes in the band, the new peak is higher.

**Not done:** the remaining time is mostly the 1.7M winding numbers of the root finder (`LerpSteps`, 5 steps per crossing edge, not remembered). `RootMode = SingleLerp` would remove them but changes the mesh, so it was not done.
