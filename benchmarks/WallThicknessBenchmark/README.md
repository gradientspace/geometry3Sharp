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
