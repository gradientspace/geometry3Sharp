# WallThicknessBenchmark

Time and allocated bytes of `MeshWallThickness` (`Ray` and `InscribedSphere`, vertices and triangles) on procedural
meshes, and of a bare `DMeshAABBTree3.DoTraversal` over a 4k-triangle ball through `NextBoxF` (float boxes) and through
`NextBoxDF` (exact double boxes). Inputs: balls of 4332 and 17328 triangles, a slab, a bar, and the 4k ball at
UTM-like coordinates. The allocation is `GC.GetTotalAllocatedBytes(true)` over the run; the time is the median of
`<runs>` runs (default 7) after one warm-up, with min and max. The checksum hashes the bits of every thickness value
(it must be the same for two builds that give the same result).

    dotnet run --project benchmarks/WallThicknessBenchmark -c Release [-- <runs>]

For an A/B, build once on the base commit, copy the output folder, build again on the change, and alternate the two
executables.

## Float box conversion without allocation (before/after)

`DMeshAABBTree3` converts its double boxes to float boxes for the public `NextBoxF` traversal (`get_box`: `round_down`,
`round_up`, `next_float`). `next_float` read and wrote the bits with `BitConverter.GetBytes`, two byte arrays per
rounded coordinate, up to about 200 B per box visit. `MeshWallThickness` (`Ray`, `InscribedSphere`) walks the tree through
`NextBoxF`. It now reads the bits in place (`*(int*)&f`, the library allows `unsafe`; the same code on net10.0 and
netstandard2.0), so the allocation is gone and every result is bit for bit the same (the checksum column of both
builds is identical in every row).

Base: master de27acb0f. Net10.0, 12 logical cores, a shared and loaded machine, so the times scatter (the same build
differs by up to 2x between two sessions). Protocol: before and after executables built once and run alternately
(before, after, before, after), 5 runs each after one warm-up; ms are the median of the runs, the second number of a
cell is the second session; allocation is `GC.GetTotalAllocatedBytes(true)` over one run (the same in
both sessions, except for the before value of the 4k Ray row, which scattered between 62 and 120 MB).

| case | method | ms before (1 / 2) | ms after (1 / 2) | MB allocated before | MB allocated after |
|---|---|---|---|---|---|
| ball 4332 tris | Ray | 86 / 97 | 40 / 66 | 70 to 120 | 4.2 |
| ball 4332 tris | InscribedSphere | 7240 / 2143 | 1566 / 2652 | 6852 | 10.1 |
| ball 17328 tris | Ray | 122 / 71 | 48 / 79 | 199 | 16.9 |
| ball 17328 tris | InscribedSphere | 34682 / 61297 | 28317 / 31237 | 107809 | 39.9 |
| slab 5x5x0.25 | Ray | 13 / 19 | 38 / 10 | 60.0 | 4.2 |
| slab 5x5x0.25 | InscribedSphere | 77 / 113 | 75 / 37 | 361 | 11.8 |
| bar 5x0.5x0.5 | Ray | 12 / 39 | 9 / 17 | 59.1 | 4.2 |
| bar 5x0.5x0.5 | InscribedSphere | 108 / 162 | 176 / 50 | 493 | 11.9 |
| ball 4332 tris at UTM | Ray | 21 / 35 | 39 / 12 | 68.5 | 4.8 |
| ball 4332 tris at UTM | InscribedSphere | 2066 / 4731 | 1857 / 1476 | 6822 | 10.6 |
| 200 traversals, `NextBoxF` | | 67 / 151 | 110 / 55 | 64.2 | 0.01 |
| 200 traversals, `NextBoxDF` (unchanged) | | 20 / 71 | 39 / 17 | 0.01 | 0.01 |

Reading: the claim this table backs is the allocation. It falls by about 15x for Ray (60 to 200 MB to 4 to 17 MB) and
from 108 GB to 40 MB for InscribedSphere on the 17k ball; the 200 `NextBoxF` traversals fall from 64 MB to nothing.
No speedup is claimed: the times of the two sessions overlap (for example InscribedSphere on the 4k ball, 7240 and 2143 ms
before, 1566 and 2652 ms after), the shared machine scatters them by up to 2x, and the `NextBoxF` traversal after the change
(110 / 55 ms) is still about 3x slower than the `NextBoxDF` one (39 / 17 ms). A timing claim needs more interleaved
repeats on a quieter machine. The 17k ball's InscribedSphere takes 28 to 31 s after the change (34 to 61 s before), so
what is left of it is not the conversion.

Other copies of the `BitConverter.GetBytes` pattern, not in a hot path and not changed (a possible follow-up):
`io/ShortestDecimal.cs` (two), `io/ExactDecimal.cs`, `io/MeshIOUtil.cs`.
